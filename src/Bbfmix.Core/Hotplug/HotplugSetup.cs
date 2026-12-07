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
    /// <summary>Runs a command that should succeed: a non-zero exit is logged as a warning.</summary>
    public static CommandResult Run(string program, params string[] args) => Execute(program, args, query: false);

    /// <summary>Runs a status query, such as <c>systemctl is-enabled</c>, for which a non-zero exit is an answer, not a problem.</summary>
    public static CommandResult Query(string program, params string[] args) => Execute(program, args, query: true);

    private static CommandResult Execute(string program, string[] args, bool query)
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
                var message = $"{commandLine} exited with {result.ExitCode}: {(result.Error + result.Output).Trim()}";
                if (query)
                {
                    Log.Debug(message);
                }
                else
                {
                    Log.Warning(message);
                }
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
/// <param name="ServicePackaged">The service is the one the package installed (no user copy overrides it).</param>
/// <param name="RulePackaged">The udev rule is the one the package installed (none in /etc overrides it).</param>
public sealed record HotplugStatus(
    bool ServiceInstalled,
    bool ServiceEnabled,
    bool ServiceCurrent,
    string? ServiceProgramMissing,
    bool RuleInstalled,
    bool RuleCurrent,
    IReadOnlyList<string> LastRun,
    bool ServicePackaged = false,
    bool RulePackaged = false);

/// <summary>Where the system keeps hotplug files. Replaced in tests.</summary>
public sealed record HotplugLocations(string EtcRule, string PackagedRule, string PackagedUnit, string? ConfigHome = null)
{
    public static HotplugLocations System { get; } = new(
        "/etc/udev/rules.d/" + HotplugFiles.UdevRuleName,
        "/usr/lib/udev/rules.d/" + HotplugFiles.UdevRuleName,
        "/usr/lib/systemd/user/" + HotplugFiles.ServiceName);
}

/// <summary>What <see cref="HotplugSetup.Install"/> did.</summary>
/// <param name="UnitPath">The user unit written, or null when the package's unit is used.</param>
/// <param name="RuleCopyPath">bbfmix's copy of the rule for the user to install, or null when the package has one.</param>
public sealed record HotplugInstall(string? UnitPath, string? RuleCopyPath, bool RemovedOldUnit);

/// <summary>
/// Installing and checking the hotplug service and udev rule (see <see cref="HotplugFiles"/>).
/// A package installs both under /usr/lib; then installing only enables the service. Otherwise
/// bbfmix writes a user unit, and the rule is for the user to install as root: bbfmix never runs sudo.
/// </summary>
public sealed class HotplugSetup(BbfmixPaths paths, HotplugLocations? locations = null, Func<string, string[], CommandResult>? run = null)
{
    private readonly HotplugLocations _at = locations ?? HotplugLocations.System;
    private readonly Func<string, string[], CommandResult> _run = run ?? SystemCommands.Run;
    private readonly Func<string, string[], CommandResult> _query = run ?? SystemCommands.Query;

    public string SystemRulePath => _at.EtcRule;

    public string UnitPath => Path.Combine(_at.ConfigHome ?? XdgConfigHome(), "systemd", "user", HotplugFiles.ServiceName);

    /// <summary>bbfmix's copy of the udev rule, for the user to install as root.</summary>
    public string RulePath => Path.Combine(paths.ConfigDir, HotplugFiles.UdevRuleName);

    public bool HasPackagedUnit => File.Exists(_at.PackagedUnit);

    public bool HasPackagedRule => File.Exists(_at.PackagedRule);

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

    /// <summary>
    /// Sets up the service for <paramref name="commandLine"/> and enables it. When it is the
    /// packaged bbfmix and the package has the unit, that unit is used (and an old generated user
    /// copy, which would hide it, removed). Otherwise a user unit is written. bbfmix's copy of the
    /// rule is written only when the package has none.
    /// </summary>
    public HotplugInstall Install(string commandLine)
    {
        Log.Info($"Installing the hotplug service for: {commandLine}");
        string? unitPath = null;
        var removed = false;
        if (HasPackagedUnit && commandLine == HotplugFiles.PackagedCommand)
        {
            if (File.Exists(UnitPath) && HotplugFiles.IsGenerated(File.ReadAllText(UnitPath)))
            {
                File.Delete(UnitPath);
                Log.Info($"Deleted {UnitPath}: the package's unit replaces it");
                removed = true;
            }
        }
        else
        {
            BbfmixPaths.WriteAtomically(UnitPath, HotplugFiles.Service(commandLine));
            unitPath = UnitPath;
        }

        string? rulePath = null;
        if (!HasPackagedRule)
        {
            BbfmixPaths.WriteAtomically(RulePath, HotplugFiles.UdevRule);
            rulePath = RulePath;
        }

        Systemctl("daemon-reload");
        Systemctl("enable", HotplugFiles.ServiceName);
        return new HotplugInstall(unitPath, rulePath, removed);
    }

    /// <summary>The root commands that install the udev rule; none when the package's or an up-to-date one is in use.</summary>
    public IReadOnlyList<string> RootSteps() =>
        File.Exists(_at.EtcRule) ? (File.ReadAllText(_at.EtcRule) == HotplugFiles.UdevRule ? [] : InstallRule())
        : HasPackagedRule ? []
        : InstallRule();

    private IReadOnlyList<string> InstallRule() =>
        [
            $"sudo install -m 644 {RulePath} {_at.EtcRule}",
            "sudo udevadm control --reload",
        ];

    /// <summary>How to undo it all. What the package installed goes away with the package.</summary>
    public IReadOnlyList<string> UndoSteps()
    {
        var steps = new List<string> { $"systemctl --user disable {HotplugFiles.ServiceName}" };
        if (File.Exists(UnitPath) || !HasPackagedUnit)
        {
            steps.Add($"rm {UnitPath}");
        }

        if (File.Exists(_at.EtcRule) || !HasPackagedRule)
        {
            steps.Add($"sudo rm {_at.EtcRule} && sudo udevadm control --reload");
        }

        if (HasPackagedUnit || HasPackagedRule)
        {
            steps.Add("(the package's unit and rule go away when you uninstall the package)");
        }

        return steps;
    }

    public HotplugStatus Status()
    {
        var userUnit = File.Exists(UnitPath) ? File.ReadAllText(UnitPath) : null;
        var packagedUnit = HasPackagedUnit ? File.ReadAllText(_at.PackagedUnit) : null;
        var unit = userUnit ?? packagedUnit; // a user unit hides the package's
        string? command = null;
        try
        {
            command = CommandLine();
        }
        catch (IOException)
        {
        }

        var current = unit is not null && command is not null
            && (unit == HotplugFiles.Service(command) || (userUnit is null && command == HotplugFiles.PackagedCommand));

        var enabled = unit is not null && TryRun("systemctl", "--user", "is-enabled", HotplugFiles.ServiceName)?.Output.Trim() == "enabled";
        var etcRule = File.Exists(_at.EtcRule) ? File.ReadAllText(_at.EtcRule) : null;
        var ruleCurrent = etcRule is not null
            ? etcRule == HotplugFiles.UdevRule || etcRule == HotplugFiles.PackagedUdevRule
            : HasPackagedRule;
        var lastRun = TryRun("journalctl", "--user", "-u", HotplugFiles.ServiceName, "-n", "3", "-o", "short-iso", "--no-pager", "-q") is { Ok: true } journal
            ? journal.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];

        return new HotplugStatus(
            unit is not null,
            enabled,
            current,
            unit is null ? null : MissingProgram(unit),
            etcRule is not null || HasPackagedRule,
            ruleCurrent,
            lastRun,
            ServicePackaged: userUnit is null && packagedUnit is not null,
            RulePackaged: etcRule is null && HasPackagedRule);
    }

    /// <summary>The program an installed unit runs, if it no longer exists (for example a moved development build).</summary>
    internal static string? MissingProgram(string unit)
    {
        var exec = unit.Split('\n').FirstOrDefault(l => l.StartsWith("ExecStart=", StringComparison.Ordinal));
        if (exec is null)
        {
            return null;
        }

        // systemd's prefixes ("-" ignores a failure) come before the program.
        var words = exec["ExecStart=".Length..].TrimStart('-', '@', ':', '+', '!').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words.Take(2).Select(w => w.Trim('"')))
        {
            if (word.StartsWith('/') && !File.Exists(word))
            {
                return word;
            }
        }

        return null;
    }

    private CommandResult? TryRun(string program, params string[] args)
    {
        try
        {
            return _query(program, args);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void Systemctl(params string[] args)
    {
        var result = _run("systemctl", ["--user", .. args]);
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
