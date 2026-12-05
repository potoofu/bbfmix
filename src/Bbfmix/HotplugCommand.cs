using System.CommandLine;
using Bbfmix.Core.Hotplug;

namespace Bbfmix;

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
            var setup = new HotplugSetup(Cli.Paths);
            var execCommand = HotplugSetup.CommandLine();
            if (HotplugSetup.IsDevelopmentBuild(execCommand))
            {
                Console.WriteLine($"Note: the service will run this development build: {execCommand}");
                Console.WriteLine("      Rerun install-hotplug from an installed bbfmix later.");
                Console.WriteLine();
            }

            var usesPackage = setup.HasPackagedUnit && execCommand == HotplugFiles.PackagedCommand;
            if (result.GetValue(dryRun))
            {
                if (usesPackage)
                {
                    Console.WriteLine($"Would use the package's {HotplugFiles.ServiceName}.");
                }
                else
                {
                    Console.WriteLine($"Would write {setup.UnitPath}:");
                    Console.WriteLine(HotplugFiles.Service(execCommand));
                }

                if (!setup.HasPackagedRule)
                {
                    Console.WriteLine($"Would write {setup.RulePath}:");
                    Console.WriteLine(HotplugFiles.UdevRule);
                }

                Console.WriteLine("Would run: systemctl --user daemon-reload && systemctl --user enable " + HotplugFiles.ServiceName);
                PrintRootSteps(setup);
                return;
            }

            var done = setup.Install(execCommand);
            if (done.RemovedOldUnit)
            {
                Console.WriteLine($"Removed {setup.UnitPath}, an older bbfmix copy that hid the package's service.");
            }

            if (done.UnitPath is { } unit)
            {
                Console.WriteLine($"Wrote {unit}");
            }

            if (done.RuleCopyPath is { } rule)
            {
                Console.WriteLine($"Wrote {rule}");
            }

            Console.WriteLine($"Enabled {(done.UnitPath is null ? "the package's " : "")}{HotplugFiles.ServiceName}: it applies the active preset at login.");
            PrintRootSteps(setup);
        }));
        return command;
    }

    private static void PrintRootSteps(HotplugSetup setup)
    {
        Console.WriteLine();
        if (setup.RootSteps() is { Count: > 0 } steps)
        {
            Console.WriteLine("To also apply it whenever the Babyface is plugged in, install the udev rule as root:");
            foreach (var step in steps)
            {
                Console.WriteLine("  " + step);
            }
        }
        else
        {
            Console.WriteLine(setup.HasPackagedRule
                ? "The package's udev rule applies it whenever the Babyface is plugged in."
                : $"The udev rule in {setup.SystemRulePath} applies it whenever the Babyface is plugged in.");
        }

        Console.WriteLine();
        Console.WriteLine("To undo everything:");
        foreach (var step in setup.UndoSteps())
        {
            Console.WriteLine("  " + step);
        }
    }
}
