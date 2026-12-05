using System.CommandLine;
using System.Diagnostics;
using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;

namespace Bbfmix.Cli;

/// <summary><c>bbfmix install-hotplug</c>: sets up applying the active preset on plug-in and at login.</summary>
internal static class HotplugCommand
{
    public static Command Build()
    {
        var dryRun = new Option<bool>("--dry-run") { Description = "Only print the files and commands." };
        var command = new Command("install-hotplug",
            "Apply the active preset automatically when the Babyface is plugged in and at login. " +
            "Installs a systemd user service; prints the udev rule and the root commands to install it.")
        {
            dryRun,
        };

        command.SetAction(result => Cli.Run(() =>
        {
            var execCommand = BbfmixCommandLine();
            var service = HotplugFiles.Service(execCommand);
            var unitDir = Path.Combine(XdgConfigHome(), "systemd", "user");
            var unitPath = Path.Combine(unitDir, HotplugFiles.ServiceName);
            var rulePath = Path.Combine(Cli.Paths.ConfigDir, HotplugFiles.UdevRuleName);

            if (execCommand.Contains("/bin/Debug/", StringComparison.Ordinal) || execCommand.Contains("/bin/Release/", StringComparison.Ordinal))
            {
                Console.WriteLine($"Note: the service will run this development build: {execCommand}");
                Console.WriteLine("      Rerun install-hotplug from an installed bbfmix later.");
                Console.WriteLine();
            }

            if (result.GetValue(dryRun))
            {
                Console.WriteLine($"Would write {unitPath}:");
                Console.WriteLine(service);
                Console.WriteLine($"Would write {rulePath}:");
                Console.WriteLine(HotplugFiles.UdevRule);
                Console.WriteLine("Would run: systemctl --user daemon-reload && systemctl --user enable " + HotplugFiles.ServiceName);
                PrintRootSteps(rulePath);
                return;
            }

            BbfmixPaths.WriteAtomically(unitPath, service);
            BbfmixPaths.WriteAtomically(rulePath, HotplugFiles.UdevRule);
            Console.WriteLine($"Wrote {unitPath}");
            Console.WriteLine($"Wrote {rulePath}");

            RunSystemctl("daemon-reload");
            RunSystemctl("enable", HotplugFiles.ServiceName);
            Console.WriteLine($"Enabled {HotplugFiles.ServiceName}: it applies the active preset at login.");
            PrintRootSteps(rulePath);
        }));
        return command;
    }

    private static void PrintRootSteps(string rulePath)
    {
        Console.WriteLine();
        Console.WriteLine("To also apply it whenever the Babyface is plugged in, install the udev rule as root:");
        Console.WriteLine($"  sudo install -m 644 {rulePath} /etc/udev/rules.d/{HotplugFiles.UdevRuleName}");
        Console.WriteLine("  sudo udevadm control --reload");
        Console.WriteLine();
        Console.WriteLine("To undo everything:");
        Console.WriteLine($"  systemctl --user disable {HotplugFiles.ServiceName}");
        Console.WriteLine($"  rm ~/.config/systemd/user/{HotplugFiles.ServiceName}");
        Console.WriteLine($"  sudo rm /etc/udev/rules.d/{HotplugFiles.UdevRuleName} && sudo udevadm control --reload");
    }

    /// <summary>How to start this bbfmix from a systemd unit: the native binary, or <c>dotnet bbfmix.dll</c>.</summary>
    private static string BbfmixCommandLine()
    {
        var process = Environment.ProcessPath ?? throw new IOException("Can't tell where bbfmix is installed.");
        if (Path.GetFileNameWithoutExtension(process) == "dotnet")
        {
            var dll = typeof(HotplugCommand).Assembly.Location;
            return HotplugFiles.QuoteForSystemd(process) + " " + HotplugFiles.QuoteForSystemd(dll);
        }

        return HotplugFiles.QuoteForSystemd(process);
    }

    private static string XdgConfigHome()
    {
        var value = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return string.IsNullOrEmpty(value)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
            : value;
    }

    private static void RunSystemctl(params string[] args)
    {
        var info = new ProcessStartInfo("systemctl") { RedirectStandardError = true };
        info.ArgumentList.Add("--user");
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info) ?? throw new IOException("Could not run systemctl.");
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new IOException($"systemctl --user {string.Join(' ', args)} failed: {error.Trim()}");
        }
    }
}
