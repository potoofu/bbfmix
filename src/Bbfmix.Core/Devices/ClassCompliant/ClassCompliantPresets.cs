using Bbfmix.Core.Logging;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Devices.ClassCompliant;

/// <summary>How a preset becomes the kernel's class-compliant controls, and how it is applied.</summary>
public static class ClassCompliantPresets
{
    /// <summary>
    /// The raw value of every control this preset decides: all 288 routes, 48V, PAD,
    /// sensitivity and device settings, and the listed gains and output levels.
    /// </summary>
    public static IReadOnlyDictionary<string, long> TargetValues(Preset preset)
    {
        var values = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var pair in Channels.AllPairs)
        {
            var (left, right) = Channels.Outputs(pair);
            preset.Mixes.TryGetValue(pair, out var mix);
            foreach (var source in Channels.AllSources)
            {
                var (rawLeft, rawRight) = mix is not null && mix.TryGetValue(source, out var m)
                    ? Levels.Split(m, preset.PanLaw)
                    : (0, 0);
                values[ControlNames.Route(source, left)] = Levels.Even(rawLeft);
                values[ControlNames.Route(source, right)] = Levels.Even(rawRight);
            }
        }

        foreach (var input in Preset.ConfigurableInputs)
        {
            var settings = preset.Inputs.TryGetValue(input, out var s) ? s : Preset.DefaultSettings(input);
            if (settings.GainDb is { } gain)
            {
                values[ControlNames.Gain(input)!] = Channels.IsMic(input) ? Levels.MicGainRaw(gain) : Levels.LineGainRaw(gain);
            }

            if (Channels.IsMic(input))
            {
                values[ControlNames.Phantom(input)!] = settings.Phantom == true ? 1 : 0;
                values[ControlNames.Pad(input)!] = settings.Pad == true ? 1 : 0;
            }
            else
            {
                values[ControlNames.Sensitivity(input)!] = (long)(settings.Sensitivity ?? LineSensitivity.Minus10dBV);
            }
        }

        values[ControlNames.ClockSource] = (long)preset.Device.Clock;
        values[ControlNames.SpdifOptical] = preset.Device.SpdifOptical ? 1 : 0;
        values[ControlNames.SpdifPro] = preset.Device.SpdifPro ? 1 : 0;
        values[ControlNames.SpdifEmphasis] = preset.Device.SpdifEmphasis ? 1 : 0;

        foreach (var (output, db) in preset.OutputLevels)
        {
            values[ControlNames.OutputLevel(output)] = Levels.DbToRaw(db) & ~1L; // even values only, see ClassCompliantDevice
        }

        return values;
    }

    public static IReadOnlyList<ControlChange> Diff(ClassCompliantDevice model, Preset preset)
    {
        var changes = new List<ControlChange>();
        foreach (var (control, target) in TargetValues(preset).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var current = model.Backend.Read(control);
            var broken = model.IsBroken(control);
            if (ControlNames.KindOf(control) == ValueKind.Volume)
            {
                current = Levels.Even(current); // bit 0 is the kernel's, see Levels.Even
            }

            if (current != target)
            {
                changes.Add(new ControlChange(control, current, target, IsAudible(control, current, target), broken)
                {
                    CurrentText = model.Describe(control, current, brief: true),
                    TargetText = model.Describe(control, target, brief: true),
                });
            }
        }

        return changes;
    }

    private static bool IsAudible(string control, long current, long target)
    {
        if (ControlNames.KindOf(control) != ValueKind.Volume)
        {
            return true;
        }

        double a = Levels.RawToDb(current), b = Levels.RawToDb(target);
        if (a <= Levels.SilentBelowDb && b <= Levels.SilentBelowDb)
        {
            return false;
        }

        return double.IsInfinity(a) || double.IsInfinity(b) || Math.Abs(a - b) >= 0.05;
    }

    /// <summary>
    /// Writes every control the preset decides that differs from the kernel's value.
    /// With <paramref name="resync"/>, volume and gain controls that already hold the target are
    /// written too, through a neighbouring value: the kernel skips writes of an unchanged value,
    /// and after plug-in its cached value may not be what the device has (see docs/hardware.md).
    /// Switches and the clock are never toggled for this, because a 48V or clock pulse is not
    /// harmless. Volume controls only ever get even values, and routes whose address the kernel has
    /// wrong are skipped (see <see cref="ClassCompliantDevice.IsBroken"/>).
    /// </summary>
    public static ApplyResult Apply(ClassCompliantDevice model, Preset preset, bool resync)
    {
        var backend = model.Backend;
        var written = 0;
        var skipped = new List<string>();
        using var batch = Log.Batch(); // the writes are details; the summary below is the news
        foreach (var (control, target) in TargetValues(preset))
        {
            var isVolume = ControlNames.KindOf(control) == ValueKind.Volume;
            var raw = backend.Read(control);
            var current = isVolume ? Levels.Even(raw) : raw;
            var nudge = resync && IsNudgeable(control);
            if (current == target && !nudge)
            {
                continue;
            }

            if (model.IsBroken(control))
            {
                if (current != target)
                {
                    skipped.Add(control);
                }

                continue;
            }

            if (current == target)
            {
                var info = backend.Controls.First(c => c.Name == control);
                var step = isVolume ? 2 : 1; // volumes stay even
                backend.Write(control, target - step >= info.Min ? target - step : target + step);
            }

            backend.Write(control, target);
            written++;
        }

        Log.Info($"Preset applied{(resync ? " with resync" : "")}: {written} controls written" +
            (skipped.Count > 0 ? $", {skipped.Count} broken routes skipped ({string.Join(", ", skipped)})" : ""));
        return new ApplyResult(written, skipped);
    }

    private static bool IsNudgeable(string control) =>
        ControlNames.KindOf(control) is ValueKind.Volume or ValueKind.MicGain or ValueKind.LineGain;
}
