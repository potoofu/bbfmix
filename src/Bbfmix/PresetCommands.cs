using System.CommandLine;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Config;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Logging;

namespace Bbfmix;

/// <summary><c>bbfmix preset …</c></summary>
internal static class PresetCommands
{
    internal static PresetStore Store => new(Cli.Paths.PresetsDir);

    public static Command Build()
    {
        var command = new Command("preset", "Save, compare and apply complete mixer settings.");
        command.Subcommands.Add(BuildList());
        command.Subcommands.Add(BuildSave());
        command.Subcommands.Add(BuildShow());
        command.Subcommands.Add(BuildDiff());
        command.Subcommands.Add(BuildApply());
        return command;
    }

    private static Argument<string> NameArgument() => new("name") { Description = "Preset name: lower-case letters, digits, - and _." };

    private static Command BuildList()
    {
        var command = new Command("list", "List saved presets with the USB mode they were saved in (CC: class-compliant, PC: PC mode). * marks the active one of each mode (applied on plug-in).");
        command.SetAction(_ => Cli.Run(() =>
        {
            var names = Store.List();
            if (names.Count == 0)
            {
                Console.WriteLine($"No presets yet. \"bbfmix preset save <name>\" saves the current mixer. Folder: {Store.Directory}");
                return;
            }

            var config = Cli.LoadConfig();
            foreach (var name in names)
            {
                string description, mode = "", mark = " ";
                try
                {
                    var preset = Store.Load(name);
                    description = preset.Description ?? "";
                    mode = preset.Mode == DeviceMode.Pro ? "PC" : "CC";
                    mark = config.ActivePresetFor(preset.Mode) == name ? "*" : " ";
                }
                catch (ConfigException ex)
                {
                    description = "(broken: " + ex.Message + ")";
                }

                Console.WriteLine($"{mark} {name,-20} {mode,-3} {description}");
            }
        }));
        return command;
    }

    private static Command BuildSave()
    {
        var name = NameArgument();
        var description = new Option<string?>("--description") { Description = "A short note about the preset." };
        var force = new Option<bool>("--force") { Description = "Overwrite an existing preset." };
        var command = new Command("save", "Save the current mixer as a preset. Output levels, and gains the kernel reports as 0, are not captured: the front panel controls them. Saving over a preset keeps its output levels and gains.")
        {
            name, description, force,
        };
        command.SetAction(result => Cli.Run(result, model =>
        {
            var presetName = result.GetRequiredValue(name);
            var store = Store;
            Preset? previous = null;
            if (store.Exists(presetName))
            {
                if (!result.GetValue(force))
                {
                    throw new UsageException($"Preset \"{presetName}\" exists already. Add --force to overwrite it.");
                }

                previous = TryLoad(store, presetName);
            }

            var status = Cli.SyncStatusOf(model.Backend);
            var preset = Preset.Capture(model, Cli.PanLawOf(result), result.GetValue(description), previous);
            var path = store.Save(presetName, preset);
            Console.WriteLine($"Saved preset \"{presetName}\" to {path}.");
            if (status.State == SyncState.Unknown)
            {
                Console.WriteLine($"Note: {status.Explanation}. The preset records what the kernel reports.");
            }
        }));
        return command;
    }

    private static Command BuildShow()
    {
        var name = NameArgument();
        var command = new Command("show", "Print a preset file.") { name };
        command.SetAction(result => Cli.Run(() =>
        {
            var store = Store;
            var presetName = result.GetRequiredValue(name);
            store.Load(presetName); // validates, with a helpful error if it is missing or broken
            var path = store.PathOf(presetName);
            Console.WriteLine($"# {path}");
            Console.Write(File.ReadAllText(path));
        }));
        return command;
    }

    private static Command BuildDiff()
    {
        var name = NameArgument();
        var command = new Command("diff", "Show what applying a preset would change.") { name };
        command.SetAction(result => Cli.Run(result, model =>
        {
            var presetName = result.GetRequiredValue(name);
            var fit = PresetModes.For(Store.Load(presetName), model);
            PrintFit(fit, model.Mode);
            PrintChanges(model, model.Diff(fit.Preset), $"preset \"{presetName}\"");
        }));
        return command;
    }

    private static Command BuildApply()
    {
        var name = new Argument<string?>("name") { Description = "Preset to apply.", Arity = ArgumentArity.ZeroOrOne };
        var active = new Option<bool>("--active") { Description = "Apply the active preset from config.toml (what the hotplug service does)." };
        var resync = new Option<bool>("--resync") { Description = "Also rewrite levels and gains that already match, so the device surely has them (use after plug-in)." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Only show what would change." };
        var ifPresent = new Option<bool>("--if-present") { Description = "Exit quietly when no Babyface is connected (after waiting up to 10 s for one) or no preset is active." };
        var boost = new Option<bool>("--allow-boost") { Description = "Allow presets with levels above 0 dB." };
        var otherMode = new Option<bool>("--other-mode")
        {
            Description = "Apply a preset saved in the other USB mode even though parts of it can't be used in this one (those are left out).",
        };
        var command = new Command("apply", "Write a preset to the mixer and make it the active preset.")
        {
            name, active, resync, dryRun, ifPresent, boost, otherMode,
        };
        command.SetAction(result =>
        {
            var quiet = result.GetValue(ifPresent);
            if (result.GetValue(active) && result.GetValue(name) is not null)
            {
                Console.Error.WriteLine("bbfmix: give either a preset name or --active, not both.");
                return 2;
            }

            if (!result.GetValue(active) && string.IsNullOrEmpty(result.GetValue(name)))
            {
                Console.Error.WriteLine("bbfmix: name a preset, or use --active.");
                return 2;
            }

            using var backend = Cli.TryOpen(result, out var exitCode, quietIfMissing: quiet);
            if (backend is null)
            {
                return exitCode;
            }

            var model = MixerDevices.For(backend);
            string presetName;
            if (result.GetValue(active))
            {
                BbfmixConfig config;
                try
                {
                    config = Cli.LoadConfig();
                }
                catch (ConfigException ex)
                {
                    Console.Error.WriteLine($"bbfmix: {ex.Message}");
                    return 1;
                }

                // Each USB mode has its own active preset.
                if (config.ActivePresetFor(model.Mode) is not { } activeName)
                {
                    Console.WriteLine($"No active preset set for {SettingNames.Label(model.Mode)}; nothing to do. \"bbfmix preset apply <name>\" sets one.");
                    return quiet ? 0 : 1;
                }

                presetName = activeName;
            }
            else
            {
                presetName = result.GetValue(name)!;
            }

            return Cli.Run(() =>
            {
                var fit = PresetModes.For(Store.Load(presetName), model);
                var preset = fit.Preset;
                PrintFit(fit, model.Mode);
                if (!fit.IsExact && !result.GetValue(otherMode) && !result.GetValue(dryRun))
                {
                    if (quiet)
                    {
                        // The hotplug service: leave the mixer alone rather than apply half a preset.
                        Log.Warning($"Not applying preset \"{presetName}\" in {SettingNames.Label(model.Mode)}: {fit.Summary(model.Mode)}");
                        Console.WriteLine($"Not applied. Save a preset in {SettingNames.Label(model.Mode)}, or apply this one with --other-mode.");
                        return;
                    }

                    throw new UsageException($"Not applied. Save a preset in {SettingNames.Label(model.Mode)}, " +
                        "or add --other-mode to apply the rest of this one anyway (what is listed above is left out, and those routes are turned off).");
                }

                if (preset.LoudestDb > 0 && !result.GetValue(boost))
                {
                    throw new UsageException(
                        $"Preset \"{presetName}\" has levels up to {Levels.FormatDb(preset.LoudestDb)}. Add --allow-boost to apply levels above 0 dB.");
                }

                if (result.GetValue(dryRun))
                {
                    PrintChanges(model, model.Diff(preset), $"preset \"{presetName}\"");
                    return;
                }

                Log.Info($"Applying preset \"{presetName}\" to {backend.CardId}");
                var applied = model.Apply(preset, result.GetValue(resync));
                var written = applied.Written;
                new SyncMarker(backend.CardId, backend.Instance, presetName, DateTimeOffset.Now).Save(Cli.SyncFileFor(backend));

                // The active preset is what the hotplug service applies to the real device; a
                // simulated apply must not change it.
                if (!Cli.IsFake(result))
                {
                    var config = Cli.LoadConfig();
                    if (config.ActivePresetFor(model.Mode) != presetName)
                    {
                        config.WithActivePreset(model.Mode, presetName).Save(Cli.Paths.ConfigFile);
                    }
                }

                Console.WriteLine($"Applied preset \"{presetName}\" to {backend.CardName}: {written} control{(written == 1 ? "" : "s")} written.");
                if (applied.Skipped.Count > 0)
                {
                    Console.WriteLine($"Skipped {applied.Skipped.Count} route{(applied.Skipped.Count == 1 ? "" : "s")} the kernel would send to the wrong place " +
                        "(an odd value was written to them since plug-in; kernel bug, see docs/hardware.md). Unplug and replug the Babyface, then apply again:");
                    foreach (var control in applied.Skipped)
                    {
                        Console.WriteLine($"  {control}");
                    }
                }
            });
        });
        return command;
    }

    /// <summary>For a preset from the other mode: what the translation changes and leaves out.</summary>
    private static void PrintFit(PresetFit fit, DeviceMode mode)
    {
        if (!fit.FromOtherMode)
        {
            return;
        }

        Console.WriteLine(fit.Summary(mode));
        foreach (var change in fit.Changed)
        {
            Console.WriteLine($"  changed: {change}");
        }

        foreach (var skip in fit.Skipped)
        {
            Console.WriteLine($"  left out: {skip}");
        }

        Console.WriteLine();
    }

    private static void PrintChanges(IMixerDevice model, IReadOnlyList<ControlChange> changes, string what)
    {
        var audible = changes.Where(c => c.IsAudible).ToList();
        var tiny = changes.Count - audible.Count;
        if (changes.Count == 0)
        {
            Console.WriteLine($"The mixer already matches {what}.");
            return;
        }

        foreach (var change in audible)
        {
            var note = change.IsBroken ? "   (can't be changed until replug)" : "";
            Console.WriteLine($"  {change.Control}: {change.CurrentText} → {change.TargetText}{note}");
        }

        Console.WriteLine(audible.Count == 0
            ? $"{tiny} tiny change{(tiny == 1 ? "" : "s")} (under 0.05 dB or below {Levels.SilentBelowDb} dB), nothing audible."
            : $"{audible.Count} change{(audible.Count == 1 ? "" : "s")}" + (tiny > 0 ? $", plus {tiny} too small to hear." : "."));
    }

    private static Preset? TryLoad(PresetStore store, string name)
    {
        try
        {
            return store.Load(name);
        }
        catch (ConfigException)
        {
            return null;
        }
    }
}
