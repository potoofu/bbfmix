using Bbfmix.Core.Babyface;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Presets;

/// <summary>One control a preset would change.</summary>
/// <param name="IsAudible">False for changes nobody can hear: volume differences under 0.05 dB,
/// or between two values that are both below <see cref="Levels.SilentBelowDb"/>.</param>
/// <param name="IsBroken">The kernel has this route's address wrong until the Babyface is replugged,
/// so applying skips it (see <see cref="BabyfaceModel.IsBroken"/>).</param>
public sealed record ControlChange(string Control, long Current, long Target, bool IsAudible, bool IsBroken = false);

/// <summary>Result of <see cref="PresetApplier.Apply"/>.</summary>
/// <param name="Skipped">Routes that need a change but were left alone because the kernel has their address wrong.</param>
public sealed record ApplyResult(int Written, IReadOnlyList<string> Skipped);

/// <summary>Compares a preset with the mixer and writes it.</summary>
public static class PresetApplier
{
    public static IReadOnlyList<ControlChange> Diff(BabyfaceModel model, Preset preset)
    {
        var changes = new List<ControlChange>();
        foreach (var (control, target) in preset.TargetValues().OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var current = model.Backend.Read(control);
            var broken = model.IsBroken(control);
            if (ControlNames.KindOf(control) == ValueKind.Volume)
            {
                current = Levels.Even(current); // bit 0 is the kernel's, see Levels.Even
            }

            if (current != target)
            {
                changes.Add(new ControlChange(control, current, target, IsAudible(control, current, target), broken));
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
    /// wrong are skipped (see <see cref="BabyfaceModel.IsBroken"/>).
    /// </summary>
    public static ApplyResult Apply(BabyfaceModel model, Preset preset, bool resync)
    {
        var backend = model.Backend;
        var written = 0;
        var skipped = new List<string>();
        using var batch = Log.Batch(); // the writes are details; the summary below is the news
        foreach (var (control, target) in preset.TargetValues())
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
