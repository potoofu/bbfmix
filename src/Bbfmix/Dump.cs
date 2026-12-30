using Bbfmix.Core.Devices;
using Bbfmix.Core.Presets;

namespace Bbfmix;

/// <summary>Text output for <c>bbfmix dump</c>.</summary>
internal static class Dump
{
    public static void Raw(IMixerDevice model)
    {
        foreach (var control in model.Backend.Controls)
        {
            Console.WriteLine($"{control.Id} = {model.Backend.Read(control.Id)}");
        }
    }

    public static void Summary(IMixerDevice model, PanLaw law, bool all, SyncStatus sync)
    {
        var backend = model.Backend;
        Console.WriteLine($"{backend.CardName} [{backend.CardId}]");
        Console.WriteLine($"State: {(sync.State == SyncState.Known ? "known" : "unknown")}, {sync.Explanation}.");
        var broken = model.BrokenRoutes().Count;
        if (broken > 0)
        {
            Console.WriteLine($"Warning: {broken} route{(broken == 1 ? "" : "s")} can't be changed until the Babyface is replugged " +
                "(an odd value was written to them; kernel bug, see docs/hardware.md).");
        }
        Console.WriteLine();

        Console.WriteLine("Inputs");
        foreach (var input in Channels.AllInputs.Where(Channels.HasGain))
        {
            var line = $"  {Channels.Name(input),-4} {Channels.Label(input),-8} gain {FormatGain(model.GetGainDb(input), Channels.IsMic(input)),-9}";
            line += Channels.IsMic(input)
                ? $"48V {OnOff(model.GetPhantom(input)),-4} PAD {OnOff(model.GetPad(input))}"
                : SettingNames.Label(model.GetSensitivity(input));
            Console.WriteLine(line);
        }

        Console.WriteLine();
        Console.WriteLine("Device");
        var spdif = Enum.GetValues<DeviceSwitch>().Where(model.Has) // all S/PDIF settings: "S/PDIF optical off, pro off"
            .Select(s => $"{SettingNames.Label(s)["S/PDIF ".Length..]} {OnOff(model.GetSwitch(s))}")
            .ToList();
        Console.WriteLine($"  Clock {SettingNames.Label(model.GetClockSource())}" + (spdif.Count > 0 ? $"   S/PDIF {string.Join(", ", spdif)}" : ""));

        if (model.Settings.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"Settings of {SettingNames.Label(model.Mode)} (not at the driver's default; \"bbfmix settings\" lists all)");
            Settings(model, all: false);
        }

        Console.WriteLine();
        Console.WriteLine("Output levels");
        foreach (var pair in Channels.AllPairs)
        {
            var (left, right) = Channels.Outputs(pair);
            Console.WriteLine($"  {Channels.Label(pair),-14} {OutputLevel(model, left),9} / {OutputLevel(model, right)}");
        }

        if (Channels.AllOutputs.Any(model.IsOutputLevelUnknown))
        {
            Console.WriteLine("  (unknown = not set since the Babyface was plugged in; the device keeps its own level)");
        }

        Console.WriteLine();
        var lawName = law == PanLaw.ConstantPower ? "constant power" : "balance";
        Console.WriteLine(all
            ? $"Mixes (pan law: {lawName})"
            : $"Mixes (pan law: {lawName}; routes below {Levels.SilentBelowDb} dB hidden, --all shows them)");
        var width = Math.Max(10, model.Sources.Max(s => s.Label.Length) + 1);
        foreach (var pair in Channels.AllPairs)
        {
            var rows = model.Sources
                .Select(source => (source, mix: model.GetMix(source, pair, law)))
                .Where(r => all || r.mix.LevelDb > Levels.SilentBelowDb)
                .ToList();

            Console.WriteLine($"  {Channels.Label(pair)}");
            if (rows.Count == 0)
            {
                Console.WriteLine("    (nothing routed)");
            }

            foreach (var (source, mix) in rows)
            {
                var pan = double.IsNegativeInfinity(mix.LevelDb) ? "" : Levels.FormatPan(mix.Pan);
                Console.WriteLine($"    {source.Label.PadRight(width)} {source.Key,-10} {Levels.FormatDb(mix.LevelDb),9}  {pan}");
            }
        }
    }

    /// <summary>The mode's own settings by group: all of them, or those away from the driver's default.</summary>
    public static void Settings(IMixerDevice model, bool all)
    {
        var rows = model.Settings
            .Select(setting => (setting, raw: model.GetSetting(setting)))
            .Where(x => all || x.raw != x.setting.Default)
            .ToList();
        if (rows.Count == 0)
        {
            Console.WriteLine("  (all at the driver's defaults)");
            return;
        }

        var keyWidth = rows.Max(r => r.setting.Key.Length) + 1;
        var labelWidth = rows.Max(r => r.setting.Label.Length) + 2;
        foreach (var group in rows.GroupBy(r => r.setting.Group))
        {
            Console.WriteLine($"  {group.Key}");
            foreach (var (setting, raw) in group)
            {
                var line = $"    {setting.Key.PadRight(keyWidth)} {(setting.Label + (setting.Unverified ? " *" : "")).PadRight(labelWidth)} {setting.Format(raw),-12}";
                Console.WriteLine(all ? $"{line} {setting.Range}" : line.TrimEnd());
                if (all && setting.Hint.Length > 0)
                {
                    Console.WriteLine($"      {setting.Hint}");
                }
            }
        }
    }

    private static string OutputLevel(IMixerDevice model, Output output) =>
        model.IsOutputLevelUnknown(output) ? "unknown" : Levels.FormatDb(model.GetOutputLevelDb(output));

    private static string FormatGain(double db, bool mic) => mic ? $"+{db:0} dB" : $"+{db:0.0} dB";

    private static string OnOff(bool on) => on ? "on" : "off";
}
