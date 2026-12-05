using Bbfmix.Core.Babyface;

namespace Bbfmix.Core.Presets;

/// <summary>
/// Settings of one input. A null gain means "leave the gain alone": it can be set on the front
/// panel, which the kernel can't see. Phantom and pad are null for line inputs, sensitivity for mics.
/// </summary>
public sealed record InputSettings(double? GainDb, bool? Phantom = null, bool? Pad = null, LineSensitivity? Sensitivity = null);

public sealed record DeviceSettings(
    ClockSource Clock = ClockSource.AutoSync,
    bool SpdifOptical = false,
    bool SpdifPro = false,
    bool SpdifEmphasis = false);

/// <summary>
/// A complete description of the Babyface mixer. Everything a preset doesn't list is off:
/// routes not in <see cref="Mixes"/> are silent, and inputs not in <see cref="Inputs"/> get 48V and
/// PAD off and -10 dBV. Two things can also be changed on the front panel, so a preset only sets
/// them when it lists them: input gains (<see cref="InputSettings.GainDb"/>) and output levels
/// (<see cref="OutputLevels"/>).
/// </summary>
public sealed record Preset
{
    public string? Description { get; init; }

    /// <summary>The pan law the mix levels and pans in this preset were written with.</summary>
    public PanLaw PanLaw { get; init; } = PanLaw.ConstantPower;

    public DeviceSettings Device { get; init; } = new();

    public IReadOnlyDictionary<Input, InputSettings> Inputs { get; init; } = new Dictionary<Input, InputSettings>();

    public IReadOnlyDictionary<OutputPair, IReadOnlyDictionary<Source, Mix>> Mixes { get; init; } =
        new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>();

    public IReadOnlyDictionary<Output, double> OutputLevels { get; init; } = new Dictionary<Output, double>();

    /// <summary>Inputs that have settings: AN1, AN2 (mic), IN3, IN4 (line).</summary>
    public static IReadOnlyList<Input> ConfigurableInputs { get; } =
        [.. Channels.AllInputs.Where(i => ControlNames.Gain(i) is not null)];

    public static InputSettings DefaultSettings(Input input) => Channels.IsMic(input)
        ? new InputSettings(null, Phantom: false, Pad: false)
        : new InputSettings(null, Sensitivity: LineSensitivity.Minus10dBV);

    /// <summary>The highest route or output level in the preset, for the boost check.</summary>
    public double LoudestDb => Mixes.Values.SelectMany(m => m.Values).Select(m => m.LevelDb)
        .Concat(OutputLevels.Values)
        .DefaultIfEmpty(double.NegativeInfinity)
        .Max();

    /// <summary>
    /// The raw value of every control this preset decides: all 288 routes, 48V, PAD,
    /// sensitivity and device settings, and the listed gains and output levels.
    /// </summary>
    public IReadOnlyDictionary<string, long> TargetValues()
    {
        var values = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var pair in Channels.AllPairs)
        {
            var (left, right) = Channels.Outputs(pair);
            Mixes.TryGetValue(pair, out var mix);
            foreach (var source in Channels.AllSources)
            {
                var (rawLeft, rawRight) = mix is not null && mix.TryGetValue(source, out var m)
                    ? Levels.Split(m, PanLaw)
                    : (0, 0);
                values[ControlNames.Route(source, left)] = Levels.Even(rawLeft);
                values[ControlNames.Route(source, right)] = Levels.Even(rawRight);
            }
        }

        foreach (var input in ConfigurableInputs)
        {
            var settings = Inputs.TryGetValue(input, out var s) ? s : DefaultSettings(input);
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

        values[ControlNames.ClockSource] = (long)Device.Clock;
        values[ControlNames.SpdifOptical] = Device.SpdifOptical ? 1 : 0;
        values[ControlNames.SpdifPro] = Device.SpdifPro ? 1 : 0;
        values[ControlNames.SpdifEmphasis] = Device.SpdifEmphasis ? 1 : 0;

        foreach (var (output, db) in OutputLevels)
        {
            values[ControlNames.OutputLevel(output)] = Levels.DbToRaw(db) & ~1L; // even values only, see BabyfaceModel
        }

        return values;
    }

    /// <summary>
    /// Reads the mixer into a preset. Routes quieter than <see cref="Levels.SilentBelowDb"/> are
    /// left out (bbfpromix leaves many routes at raw 1, −90 dB). Output levels are not captured.
    /// A gain is only captured when the kernel holds a non-zero value: 0 almost always means
    /// "never written since plug-in", while the real gain was set on the front panel.
    /// <para>
    /// When saving over a <paramref name="previous"/> preset, what it decided and the mixer can't
    /// tell is kept: its description (unless a new one is given), its gains where the kernel
    /// reports 0, and its output levels, updated where the kernel knows the level.
    /// </para>
    /// </summary>
    public static Preset Capture(BabyfaceModel model, PanLaw law, string? description = null, Preset? previous = null)
    {
        var preset = Capture(model, law, description ?? previous?.Description);
        if (previous is null)
        {
            return preset;
        }

        var inputs = preset.Inputs.ToDictionary(kv => kv.Key, kv =>
            kv.Value.GainDb is null && previous.Inputs.TryGetValue(kv.Key, out var old) && old.GainDb is not null
                ? kv.Value with { GainDb = old.GainDb }
                : kv.Value);
        var outputLevels = previous.OutputLevels.ToDictionary(kv => kv.Key, kv =>
            model.IsOutputLevelUnknown(kv.Key) ? kv.Value : Math.Round(model.GetOutputLevelDb(kv.Key), 2));
        return preset with { Inputs = inputs, OutputLevels = outputLevels };
    }

    private static Preset Capture(BabyfaceModel model, PanLaw law, string? description)
    {
        var mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>();
        foreach (var pair in Channels.AllPairs)
        {
            var mix = new Dictionary<Source, Mix>();
            foreach (var source in Channels.AllSources)
            {
                var m = model.GetMix(source, pair, law);
                if (m.LevelDb > Levels.SilentBelowDb)
                {
                    mix[source] = new Mix(Math.Round(m.LevelDb, 2), Math.Round(m.Pan, 1));
                }
            }

            if (mix.Count > 0)
            {
                mixes[pair] = mix;
            }
        }

        var inputs = new Dictionary<Input, InputSettings>();
        foreach (var input in ConfigurableInputs)
        {
            var gainDb = model.GetGainDb(input);
            double? gain = gainDb > 0 ? gainDb : null;
            inputs[input] = Channels.IsMic(input)
                ? new InputSettings(gain, Phantom: model.GetPhantom(input), Pad: model.GetPad(input))
                : new InputSettings(gain, Sensitivity: model.GetSensitivity(input));
        }

        return new Preset
        {
            Description = description,
            PanLaw = law,
            Device = new DeviceSettings(
                model.GetClockSource(),
                model.GetSwitch(ControlNames.SpdifOptical),
                model.GetSwitch(ControlNames.SpdifPro),
                model.GetSwitch(ControlNames.SpdifEmphasis)),
            Inputs = inputs,
            Mixes = mixes,
        };
    }
}
