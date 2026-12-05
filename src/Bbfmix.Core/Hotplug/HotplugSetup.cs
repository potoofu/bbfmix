using System.Diagnostics;
using System.Reflection;
using Bbfmix.Core.Config;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Hotplug;

/// <summary>The result of running a program: exit code and output.</summary>
public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Runs the system tools bbfmix uses (systemctl, journalctl). Never through a shell.</summary>
public static class SystemCommands
{
    public static CommandResult Run(string program, params string[] args)
    {
        var info = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        var commandLine = string.Join(' ', [program, .. args]);
        Log.Debug($"run: {commandLine}");

        try
        {
            using var process = Process.Start(info) ?? throw new IOException($"Could not run {program}.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000))
            {
                process.Kill();
                throw new IOException($"{program} {string.Join(' ', args)} did not finish within 30 seconds.");
            }

            var result = new CommandResult(process.ExitCode, output.Result, error.Result);
            if (!result.Ok)
            {
                Log.Warning($"{commandLine} exited with {result.ExitCode}: {(result.Error + result.Output).Trim()}");
            }

            return result;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Log.Debug($"{program} was not found");
            throw new IOException($"{program} was not found.");
        }
    }
}

/// <summary>What is installed for hotplug, for the Setup screen.</summary>
public sealed record HotplugStatus(
    bool ServiceInstalled,
    bool ServiceEnabled,
    bool ServiceCurrent,
    string? ServiceProgramMissing,
    bool RuleInstalled,
    bool RuleCurrent,
    IReadOnlyList<string> LastRun);

/// <summary>Installing and checking the hotplug service and udev rule (see <see cref="HotplugFiles"/>).</summary>
public sealed class HotplugSetup(BbfmixPaths paths)
{
    public const string SystemRulePath = "/etc/udev/rules.d/" + HotplugFiles.UdevRuleName;

    public string UnitPath => Path.Combine(XdgConfigHome(), "systemd", "user", HotplugFiles.ServiceName);

    /// <summary>bbfmix's copy of the udev rule, for the user to install as root.</summary>
    public string RulePath => Path.Combine(paths.ConfigDir, HotplugFiles.UdevRuleName);

    /// <summary>How to start the running bbfmix from a systemd unit: the native binary, or <c>dotnet bbfmix.dll</c>.</summary>
    public static string CommandLine()
    {
        var process = Environment.ProcessPath ?? throw new IOException("Can't tell where bbfmix is installed.");
        if (Path.GetFileNameWithoutExtension(process) == "dotnet")
        {
            var dll = Assembly.GetEntryAssembly()?.Location ?? throw new IOException("Can't tell where bbfmix is installed.");

            // Started as "dotnet bbfmix.dll": prefer the native launcher next to it, so the same build
            // gives the same command line however it was started.
            var launcher = Path.ChangeExtension(dll, null);
            return File.Exists(launcher)
                ? HotplugFiles.QuoteForSystemd(launcher)
                : HotplugFiles.QuoteForSystemd(process) + " " + HotplugFiles.QuoteForSystemd(dll);
        }

        return HotplugFiles.QuoteForSystemd(process);
    }

    public static bool IsDevelopmentBuild(string commandLine) =>
        commandLine.Contains("/bin/Debug/", StringComparison.Ordinal) || commandLine.Contains("/bin/Release/", StringComparison.Ordinal);

    /// <summary>Writes the user service and bbfmix's copy of the rule, reloads systemd and enables the service.</summary>
    public void Install(string commandLine)
    {
        Log.Info($"Installing the hotplug service for: {commandLine}");
        BbfmixPaths.WriteAtomically(UnitPath, HotplugFiles.Service(commandLine));
        BbfmixPaths.WriteAtomically(RulePath, HotplugFiles.UdevRule);
        Systemctl("daemon-reload");
        Systemctl("enable", HotplugFiles.ServiceName);
    }

    /// <summary>The root commands that install the udev rule.</summary>
    public IReadOnlyList<string> RootSteps() =>
    [
        $"sudo install -m 644 {RulePath} {SystemRulePath}",
        "sudo udevadm control --reload",
    ];

    public IReadOnlyList<string> UndoSteps() =>
    [
        $"systemctl --user disable {HotplugFiles.ServiceName}",
        $"rm ~/.config/systemd/user/{HotplugFiles.ServiceName}",
        $"sudo rm {SystemRulePath} && sudo udevadm control --reload",
    ];

    public HotplugStatus Status()
    {
        var unit = File.Exists(UnitPath) ? File.ReadAllText(UnitPath) : null;
        string? current = null;
        try
        {
            current = HotplugFiles.Service(CommandLine());
        }
        catch (IOException)
        {
        }

        var enabled = unit is not null && TryRun("systemctl", "--user", "is-enabled", HotplugFiles.ServiceName)?.Output.Trim() == "enabled";
        var rule = File.Exists(SystemRulePath) ? File.ReadAllText(SystemRulePath) : null;
        var lastRun = TryRun("journalctl", "--user", "-u", HotplugFiles.ServiceName, "-n", "3", "-o", "short-iso", "--no-pager", "-q") is { Ok: true } journal
            ? journal.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

        return new HotplugStatus(
            unit is not null,
            enabled,
            unit is not null && unit == current,
            unit is null ? null : MissingProgram(unit),
            rule is not null,
            rule == HotplugFiles.UdevRule,
            lastRun);
    }

    /// <summary>The program an installed unit runs, if it no longer exists (for example a moved development build).</summary>
    internal static string? MissingProgram(string unit)
    {
        var exec = unit.Split('\n').FirstOrDefault(l => l.StartsWith("ExecStart=", StringComparison.Ordinal));
        if (exec is null)
        {
            return null;
        }

        var words = exec["ExecStart=".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words.Take(2).Select(w => w.Trim('"')))
        {
            if (word.StartsWith('/') && !File.Exists(word))
            {
                return word;
            }
        }

        return null;
    }

    private static CommandResult? TryRun(string program, params string[] args)
    {
        try
        {
            return SystemCommands.Run(program, args);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void Systemctl(params string[] args)
    {
        var result = SystemCommands.Run("systemctl", ["--user", .. args]);
        if (!result.Ok)
        {
            throw new IOException($"systemctl --user {string.Join(' ', args)} failed: {result.Error.Trim()}");
        }
    }

    private static string XdgConfigHome()
    {
        var value = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return string.IsNullOrEmpty(value)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
            : value;
    }
}
