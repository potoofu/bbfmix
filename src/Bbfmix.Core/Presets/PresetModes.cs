using Bbfmix.Core.Devices;

namespace Bbfmix.Core.Presets;

/// <summary>A preset as a device in some mode can use it.</summary>
/// <param name="Preset">The preset in the device's mode.</param>
/// <param name="FromOtherMode">The preset was saved in the other USB mode and has been translated.</param>
/// <param name="Changed">What the translation had to change, in words (the clock, for example).</param>
/// <param name="Skipped">What the device's mode can't do at all, in words. When this isn't empty,
/// applying the preset would leave out part of it: bbfmix asks before it does that.</param>
public sealed record PresetFit(Preset Preset, bool FromOtherMode, IReadOnlyList<string> Changed, IReadOnlyList<string> Skipped)
{
    /// <summary>True when the preset can be applied as it is meant: same mode, or translated without losses.</summary>
    public bool IsExact => Skipped.Count == 0;

    /// <summary>A one-line summary for messages, such as "saved in class-compliant mode; 2 routes can't be used here".</summary>
    public string Summary(DeviceMode deviceMode) => !FromOtherMode
        ? ""
        : $"It was saved in {SettingNames.Label(Preset.Mode == DeviceMode.Pro ? DeviceMode.ClassCompliant : DeviceMode.Pro)}" +
            (Skipped.Count == 0
                ? $" and translates to {SettingNames.Label(deviceMode)} without losses."
                : $"; {Skipped.Count} part{(Skipped.Count == 1 ? "" : "s")} of it can't be used in {SettingNames.Label(deviceMode)}.");
}

/// <summary>
/// Translates presets between the two USB modes. Both have the same inputs, outputs and settings,
/// but class-compliant mode routes every channel on its own, while PC mode mixes the digital inputs
/// and the playback channels as stereo pairs with a balance. A pair translates when its left channel
/// goes only left and its right channel only right; anything else can't be done in PC mode.
/// </summary>
public static class PresetModes
{
    public static PresetFit For(Preset preset, DeviceMode mode)
    {
        if (preset.Mode == mode)
        {
            return new PresetFit(preset, false, [], []);
        }

        var changed = new List<string>();
        var skipped = new List<string>();
        var translated = mode == DeviceMode.Pro ? ToPc(preset, changed, skipped) : ToClassCompliant(preset, changed);
        return new PresetFit(translated with { Mode = mode }, true, changed, skipped);
    }

    public static PresetFit For(Preset preset, IMixerDevice device) => For(preset, device.Mode);

    private static Preset ToPc(Preset preset, List<string> changed, List<string> skipped)
    {
        var mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>();
        foreach (var (pair, mix) in preset.Mixes)
        {
            var result = new Dictionary<Source, Mix>();
            var audible = mix.Where(kv => !double.IsNegativeInfinity(kv.Value.LevelDb)).ToDictionary();
            foreach (var (source, m) in audible.Where(kv => kv.Key.Kind == SourceKind.Input && Channels.HasGain(kv.Key.AsInput)))
            {
                result[source] = m; // AN1 to IN4 are mono in both modes
            }

            foreach (var stereo in Channels.AllStereoSources)
            {
                var (left, right) = (stereo.MonoChannels[0], stereo.MonoChannels[1]);
                var hasLeft = audible.TryGetValue(left, out var l);
                var hasRight = audible.TryGetValue(right, out var r);
                if (!hasLeft && !hasRight)
                {
                    continue;
                }

                if ((!hasLeft || l.Pan <= Levels.PanMin) && (!hasRight || r.Pan >= Levels.PanMax))
                {
                    result[stereo] = Levels.BalanceOf(hasLeft ? l.LevelDb : double.NegativeInfinity, hasRight ? r.LevelDb : double.NegativeInfinity);
                }
                else
                {
                    var parts = new[] { (hasLeft, left, l), (hasRight, right, r) }
                        .Where(p => p.Item1)
                        .Select(p => $"{p.Item2.Key} {Levels.FormatDb(p.Item3.LevelDb)} {Levels.FormatPan(p.Item3.Pan)}");
                    skipped.Add($"{Channels.Label(pair)}: {string.Join(", ", parts)} (PC mode mixes {stereo.Label} as a stereo pair, " +
                        "its left side only to the left and its right side only to the right)");
                }
            }

            if (result.Count > 0)
            {
                mixes[pair] = result;
            }
        }

        var device = preset.Device;
        if (device.Clock == ClockSource.AutoSync)
        {
            changed.Add("Clock AutoSync → Internal: PC mode has no automatic sync, and Optical In needs an optical signal.");
            device = device with { Clock = ClockSource.Internal };
        }

        if (device.SpdifPro || device.SpdifEmphasis)
        {
            skipped.Add("S/PDIF pro and emphasis: PC mode doesn't have them.");
        }

        return preset with { Mixes = mixes, Device = device with { SpdifPro = false, SpdifEmphasis = false } };
    }

    private static Preset ToClassCompliant(Preset preset, List<string> changed)
    {
        var mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>();
        foreach (var (pair, mix) in preset.Mixes)
        {
            var result = new Dictionary<Source, Mix>();
            foreach (var (source, m) in mix)
            {
                if (!source.IsStereo)
                {
                    result[source] = m;
                    continue;
                }

                // A stereo pair with a balance: its left channel goes fully left, its right fully right.
                var (left, right) = Levels.PanGains(m.Pan, PanLaw.Balance);
                foreach (var (channel, gain, pan) in new[] { (source.MonoChannels[0], left, Levels.PanMin), (source.MonoChannels[1], right, Levels.PanMax) })
                {
                    if (gain > 0 && !double.IsNegativeInfinity(m.LevelDb))
                    {
                        result[channel] = new Mix(Math.Round(m.LevelDb + 20 * Math.Log10(gain), 2), pan);
                    }
                }
            }

            if (result.Count > 0)
            {
                mixes[pair] = result;
            }
        }

        var inputs = preset.Inputs.ToDictionary(kv => kv.Key, kv =>
        {
            if (kv.Value.Sensitivity != LineSensitivity.Boost)
            {
                return kv.Value;
            }

            changed.Add($"{Channels.Label(kv.Key)} Boost → -10dBV: class-compliant mode has no Boost.");
            return kv.Value with { Sensitivity = LineSensitivity.Minus10dBV };
        });
        if (preset.Settings.Count > 0)
        {
            changed.Add($"Left out, class-compliant mode doesn't have them: {string.Join(", ", preset.Settings.Keys.Order(StringComparer.Ordinal))}.");
        }

        return preset with { Mixes = mixes, Inputs = inputs, Settings = new Dictionary<string, string>() };
    }
}
