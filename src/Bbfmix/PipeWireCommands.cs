using System.CommandLine;
using Bbfmix.Core.Config;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Text;
using Bbfmix.Core.Logging;

namespace Bbfmix;

/// <summary><c>bbfmix pw ...</c>: the PipeWire config generated from config.toml's [pipewire] profile.</summary>
internal static class PipeWireCommands
{
    public const string RestartCommand = "bbfmix pw restart";

    public static Command Build()
    {
        var command = new Command("pw", "Virtual PipeWire devices from config.toml's [pipewire] profile.");
        command.Subcommands.Add(BuildGenerate());
        command.Subcommands.Add(BuildRemove());
        command.Subcommands.Add(BuildRestart());
        command.Subcommands.Add(BuildDefaults());
        command.Subcommands.Add(BuildStatus());
        command.Subcommands.Add(BuildFollow());
        return command;
    }

    private static Command BuildFollow()
    {
        var ifPresent = new Option<bool>("--if-present") { Description = "Exit quietly when the Babyface isn't in PipeWire." };
        var command = new Command("follow",
            $"When {PipeWireConfig.FileName} targets the Babyface's nodes in the other USB mode, change it to the current ones and " +
            "restart PipeWire. Nothing else in the file changes. The hotplug service runs this after a mode switch.")
        {
            ifPresent,
        };
        command.SetAction(result => Cli.Run(() =>
        {
            var follow = PipeWireFollow.Run(new SystemPipeWireHost(), Cli.LoadConfig().PipeWire);
            if (follow.Outcome == FollowOutcome.NoBabyface && !result.GetValue(ifPresent))
            {
                throw new UsageException(follow.Message);
            }

            Console.WriteLine(follow.Message);
        }));
        return command;
    }

    private static Command BuildGenerate()
    {
        var dryRun = new Option<bool>("--dry-run") { Description = "Show the file and what changes, without writing it." };
        var output = new Option<string?>("--output") { Description = $"Write somewhere else than {PipeWireSystem.ConfigFile}." };
        var force = new Option<bool>("--force") { Description = "Write even when another PipeWire file creates the same node names." };
        var command = new Command("generate", $"Write {PipeWireConfig.FileName} for PipeWire. PipeWire loads it when restarted.")
        {
            dryRun, output, force,
        };
        command.SetAction(result => Cli.Run(() =>
        {
            var profile = Cli.LoadConfig().PipeWire;
            if (profile.IsEmpty)
            {
                throw new UsageException($"{Cli.Paths.ConfigFile} has no [pipewire] profile yet. The file explains how to add one.");
            }

            var nodes = Find();
            var text = PipeWireConfig.Generate(profile, nodes);
            var path = result.GetValue(output) ?? PipeWireSystem.ConfigFile;
            var old = File.Exists(path) ? File.ReadAllText(path) : null;

            if (old is not null && !old.StartsWith(PipeWireConfig.Header, StringComparison.Ordinal))
            {
                throw new UsageException($"{path} exists and was not written by bbfmix. Move it away first, or use --output.");
            }

            var conflicts = result.GetValue(output) is null
                ? PipeWireSystem.Conflicts(PipeWireSystem.ConfigDir, PipeWireSystem.NodeNames(profile))
                : [];

            if (result.GetValue(dryRun))
            {
                if (old is null)
                {
                    Console.WriteLine($"Would write {path}:");
                    Console.WriteLine();
                    Console.Write(text);
                }
                else if (old == text)
                {
                    Console.WriteLine($"{path} is up to date.");
                }
                else
                {
                    Console.WriteLine($"Would change {path}:");
                    foreach (var line in LineDiff.Format(LineDiff.Compare(old, text)))
                    {
                        Console.WriteLine(line);
                    }
                }

                PrintConflicts(conflicts, warnOnly: true);
                return;
            }

            if (conflicts.Count > 0 && !result.GetValue(force))
            {
                PrintConflicts(conflicts, warnOnly: false);
                throw new UsageException("Nothing written. Move those files out of the way first (or add --force).");
            }

            if (old == text)
            {
                Console.WriteLine($"{path} is up to date.");
                return;
            }

            BbfmixPaths.WriteAtomically(path, text);
            Console.WriteLine($"Wrote {path}.");
            Console.WriteLine(RestartHint("loads it"));
        }));
        return command;
    }

    private static Command BuildRemove()
    {
        var command = new Command("remove", $"Delete {PipeWireConfig.FileName} again. PipeWire forgets it when restarted.");
        command.SetAction(_ => Cli.Run(() =>
        {
            var path = PipeWireSystem.ConfigFile;
            if (!File.Exists(path))
            {
                Console.WriteLine($"{path} doesn't exist; nothing to do.");
                return;
            }

            if (!File.ReadAllText(path).StartsWith(PipeWireConfig.Header, StringComparison.Ordinal))
            {
                throw new UsageException($"{path} was not written by bbfmix; leaving it alone.");
            }

            File.Delete(path);
            Log.Info($"Deleted {path}");
            Console.WriteLine($"Deleted {path}.");
            Console.WriteLine(RestartHint("drops its devices"));
        }));
        return command;
    }

    private static Command BuildRestart()
    {
        var command = new Command("restart",
            "Restart PipeWire's systemd user services that run (pipewire, wireplumber, pipewire-pulse) so it loads the " +
            "generated file, then make the profile's default devices the defaults. Briefly interrupts all audio.");
        command.SetAction(_ => Cli.Run(() =>
        {
            var host = new SystemPipeWireHost();
            var setup = PipeWireSetup.Detect(host);
            if (setup.RestartProblem is { } problem)
            {
                throw new UsageException(problem);
            }

            host.Restart(setup.Services);
            Console.WriteLine($"Restarted {string.Join(", ", setup.Services.Select(s => s.Replace(".service", "")))}.");
            if (File.Exists(PipeWireSystem.ConfigFile) && setup.CanSetDefaults)
            {
                SetDefaults(host);
            }
            else if (setup.DevicesProblem is { } devices)
            {
                Console.Error.WriteLine("Warning: " + devices);
            }
        }));
        return command;
    }

    private static Command BuildDefaults()
    {
        var command = new Command("defaults",
            "Make the profile's default output and input the defaults now, for example after restarting PipeWire " +
            "some other way than \"bbfmix pw restart\".");
        command.SetAction(_ => Cli.Run(() =>
        {
            var host = new SystemPipeWireHost();
            if (PipeWireSetup.Detect(host).DevicesProblem is { } problem)
            {
                throw new UsageException(problem);
            }

            SetDefaults(host);
        }));
        return command;
    }

    private static void SetDefaults(IPipeWireHost host)
    {
        try
        {
            var said = PipeWireDefaults.Apply(host, Cli.LoadConfig().PipeWire);
            Console.WriteLine(said.Length > 0 ? said : "The profile has no default output or input.");
        }
        catch (IOException ex)
        {
            throw new IOException("The default devices were not set: " + ex.Message, ex);
        }
    }

    private static Command BuildStatus()
    {
        var command = new Command("status", "Show which parts of PipeWire are there, and so what bbfmix can do with them.");
        command.SetAction(_ => Cli.Run(() =>
        {
            foreach (var line in PipeWireStatus.Lines(PipeWireSetup.Detect(new SystemPipeWireHost())))
            {
                Console.WriteLine(line.Text);
            }
        }));
        return command;
    }

    /// <summary>What to tell the user after writing or deleting the file.</summary>
    private static string RestartHint(string what)
    {
        var setup = PipeWireSetup.Detect(new SystemPipeWireHost());
        return setup.CanRestart
            ? $"PipeWire {what} when restarted, which briefly interrupts all audio:\n  {RestartCommand}"
            : $"PipeWire {what} when restarted. It doesn't run as a systemd user service here, so restart it the way your system does" +
              (what == "loads it" ? ", then set the defaults:\n  bbfmix pw defaults" : ".");
    }

    private static BabyfaceNodes Find()
    {
        try
        {
            return PipeWireSystem.FindBabyface();
        }
        catch (PipeWireException ex)
        {
            throw new UsageException(ex.Message);
        }
    }

    private static void PrintConflicts(IReadOnlyList<(string File, string NodeName)> conflicts, bool warnOnly)
    {
        if (conflicts.Count == 0)
        {
            return;
        }

        Console.WriteLine();
        Console.WriteLine($"{(warnOnly ? "Note" : "Stop")}: these files in {PipeWireSystem.ConfigDir} already create the same nodes; PipeWire would make them twice:");
        foreach (var (file, node) in conflicts)
        {
            Console.WriteLine($"  {file}: {node}");
        }
    }
}
