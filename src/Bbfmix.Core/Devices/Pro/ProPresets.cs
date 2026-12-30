using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Devices.Pro;

/// <summary>How a preset becomes PC mode's controls, and how it is applied.</summary>
public static class ProPresets
{
    /// <summary>
    /// The values this preset decides, per control and value (null: left as it is). The whole
    /// matrix, 48V, PAD, sensitivity, clock and optical format, PC mode's own settings (those not
    /// listed get the driver's default), and the listed gains and output levels. Sources PC mode doesn't have (single playback channels,
    /// S/PDIF L alone) are ignored, and so are settings this driver version has no control for.
    /// </summary>
    public static IReadOnlyDictionary<ControlId, long?[]> TargetValues(ProDevice device, Preset preset)
    {
        var values = new Dictionary<ControlId, long?[]>();
        foreach (var pair in Channels.AllPairs)
        {
            preset.Mixes.TryGetValue(pair, out var mix);
            foreach (var source in ProControls.Sources)
            {
                var route = mix is not null && mix.TryGetValue(source, out var m)
                    ? ProDevice.RouteValues(source, m, preset.PanLaw)
                    : [0, 0];
                values[ProControls.Route(source, pair)] = [route[0], route[1]];
            }
        }

        var refLevel = new long?[2];
        foreach (var input in Preset.ConfigurableInputs)
        {
            var settings = preset.Inputs.TryGetValue(input, out var s) ? s : Preset.DefaultSettings(input);
            if (settings.GainDb is { } gain)
            {
                values[ProControls.Gain(input)] = [Levels.ProGainRaw(gain, Channels.IsMic(input))];
            }

            if (Channels.IsMic(input))
            {
                values[ProControls.Phantom(input)] = [settings.Phantom == true ? 1 : 0];
                values[ProControls.Pad(input)] = [settings.Pad == true ? 1 : 0];
            }
            else
            {
                refLevel[ProControls.RefLevelItem(input)] = ProDevice.RefLevelOf(settings.Sensitivity ?? LineSensitivity.Minus10dBV);
            }
        }

        values[ProControls.InstrumentRefLevel] = refLevel;
        values[ProControls.ClockSource] = [preset.Device.Clock == ClockSource.Internal ? 0 : 1];
        values[ProControls.OpticalOutFormat] = [preset.Device.SpdifOptical ? 1 : 0];

        foreach (var key in preset.Settings.Keys.Where(k => !ProSettings.All.Any(s => s.InPresets && s.Key == k)))
        {
            throw new MixerException($"The preset has a setting \"{key}\" that PC mode doesn't have");
        }

        foreach (var setting in device.Settings.Where(s => s.InPresets))
        {
            var raw = setting.Default;
            if (preset.Settings.TryGetValue(setting.Key, out var text) && !setting.TryParse(text, out raw))
            {
                throw new MixerException($"The preset's {setting.Key} = \"{text}\" is not a value it can have ({setting.Range})");
            }

            values[setting.Control] = [raw];
        }

        foreach (var (output, db) in preset.OutputLevels)
        {
            var id = ProControls.Master(Channels.PairOf(output));
            var master = values.TryGetValue(id, out var v) ? v : values[id] = new long?[2];
            master[(int)output % 2] = Levels.ProMasterRaw(db);
        }

        return values;
    }

    public static IReadOnlyList<ControlChange> Diff(ProDevice device, Preset preset)
    {
        var changes = new List<ControlChange>();
        foreach (var (id, targets) in TargetValues(device, preset).OrderBy(kv => kv.Key.Name, StringComparer.Ordinal).ThenBy(kv => kv.Key.Index))
        {
            var current = device.Backend.ReadValues(id);
            for (var i = 0; i < targets.Length; i++)
            {
                if (targets[i] is { } target && current[i] != target)
                {
                    var name = targets.Length == 1 ? id.ToString() : $"{id} {(i == 0 ? "L" : "R")}";
                    changes.Add(new ControlChange(name, current[i], target, IsAudible(id, current[i], target))
                    {
                        CurrentText = device.Describe(id, current[i], brief: true),
                        TargetText = device.Describe(id, target, brief: true),
                    });
                }
            }
        }

        return changes;
    }

    /// <summary>
    /// Writes every control whose values differ from the preset. The driver keeps what it writes
    /// and the device's values with it, so there is nothing to resync.
    /// </summary>
    public static ApplyResult Apply(ProDevice device, Preset preset)
    {
        var written = 0;
        using var batch = Log.Batch();
        var values = TargetValues(device, preset);
        foreach (var key in preset.Settings.Keys.Where(k => !device.Settings.Any(s => s.Key == k)))
        {
            Log.Warning($"The preset's setting \"{key}\" is left out: this driver version has no control for it");
        }

        foreach (var (id, targets) in values)
        {
            var current = device.Backend.ReadValues(id);
            var next = current.Select((value, i) => targets[i] ?? value).ToArray();
            if (!next.SequenceEqual(current))
            {
                device.Backend.WriteValues(id, next);
                written++;
            }
        }

        Log.Info($"Preset applied (PC mode): {written} controls written");
        return new ApplyResult(written, []);
    }

    private static bool IsAudible(ControlId id, long current, long target)
    {
        double a, b;
        switch (ProControls.KindOf(id))
        {
            case ProValueKind.MonoRoute:
                (a, b) = (Levels.RawToDb(current, Levels.ProMonoUnityRaw), Levels.RawToDb(target, Levels.ProMonoUnityRaw));
                break;
            case ProValueKind.StereoRoute:
                (a, b) = (Levels.RawToDb(current, Levels.ProStereoUnityRaw), Levels.RawToDb(target, Levels.ProStereoUnityRaw));
                break;
            case ProValueKind.Master:
                (a, b) = (Levels.ProMasterDb(current), Levels.ProMasterDb(target));
                break;
            default:
                return true;
        }

        if (a <= Levels.SilentBelowDb && b <= Levels.SilentBelowDb)
        {
            return false;
        }

        return double.IsInfinity(a) || double.IsInfinity(b) || Math.Abs(a - b) >= 0.05;
    }
}
