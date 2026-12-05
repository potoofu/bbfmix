using System.CommandLine;
using Bbfmix.Core.Config;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Text;

namespace Bbfmix;

/// <summary><c>bbfmix pw ...</c>: the PipeWire config generated from config.toml's [pipewire] profile.</summary>
internal static class PipeWireCommands
{
    public const string RestartCommand = "systemctl --user restart pipewire pipewire-pulse wireplumber";

    public static Command Build()
    {
        var command = new Command("pw", "Virtual PipeWire devices from config.toml's [pipewire] profile.");
        command.Subcommands.Add(BuildGenerate());
        command.Subcommands.Add(BuildRemove());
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
            Console.WriteLine($"PipeWire loads it when restarted, which briefly interrupts all audio:\n  {RestartCommand}");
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
            Console.WriteLine($"Deleted {path}. Restart PipeWire to drop its devices:\n  {RestartCommand}");
        }));
        return command;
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
