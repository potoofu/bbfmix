using Bbfmix.Core.Babyface;
using Bbfmix.Core.Presets;

namespace Bbfmix.Cli;

/// <summary>Text output for <c>bbfmix dump</c>.</summary>
internal static class Dump
{
    public static void Raw(BabyfaceModel model)
    {
        foreach (var control in model.Backend.Controls)
        {
            Console.WriteLine($"{control.Name} = {model.Backend.Read(control.Name)}");
        }
    }

    public static void Summary(BabyfaceModel model, PanLaw law, bool all, SyncStatus sync)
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
        foreach (var input in Channels.AllInputs.Where(i => ControlNames.Gain(i) is not null))
        {
            var line = $"  {Channels.Name(input),-4} {Channels.Label(input),-8} gain {FormatGain(model.GetGainDb(input), Channels.IsMic(input)),-9}";
            line += Channels.IsMic(input)
                ? $"48V {OnOff(model.GetPhantom(input)),-4} PAD {OnOff(model.GetPad(input))}"
                : ControlNames.SensitivityItems[(int)model.GetSensitivity(input)];
            Console.WriteLine(line);
        }

        Console.WriteLine();
        Console.WriteLine("Device");
        Console.WriteLine($"  Clock {ControlNames.ClockSourceItems[(int)model.GetClockSource()]}   " +
            $"S/PDIF optical {OnOff(model.GetSwitch(ControlNames.SpdifOptical))}, " +
            $"pro {OnOff(model.GetSwitch(ControlNames.SpdifPro))}, " +
            $"emphasis {OnOff(model.GetSwitch(ControlNames.SpdifEmphasis))}");

        Console.WriteLine();
        Console.WriteLine("Output levels");
        foreach (var pair in Channels.AllPairs)
        {
            var (left, right) = Channels.Outputs(pair);
            Console.WriteLine($"  {Channels.Label(pair),-14} {OutputLevel(model, left),9} / {OutputLevel(model, right)}");
        }

        Console.WriteLine("  (unknown = not set since the Babyface was plugged in; the device keeps its own level)");

        Console.WriteLine();
        var lawName = law == PanLaw.ConstantPower ? "constant power" : "balance";
        Console.WriteLine(all
            ? $"Mixes (pan law: {lawName})"
            : $"Mixes (pan law: {lawName}; routes below {Levels.SilentBelowDb} dB hidden, --all shows them)");
        foreach (var pair in Channels.AllPairs)
        {
            var rows = Channels.AllSources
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
                Console.WriteLine($"    {source.Label,-10} {source.Key,-10} {Levels.FormatDb(mix.LevelDb),9}  {pan}");
            }
        }
    }

    private static string OutputLevel(BabyfaceModel model, Output output) =>
        model.IsOutputLevelUnknown(output) ? "unknown" : Levels.FormatDb(model.GetOutputLevelDb(output));

    private static string FormatGain(double db, bool mic) => mic ? $"+{db:0} dB" : $"+{db:0.0} dB";

    private static string OnOff(bool on) => on ? "on" : "off";
}
