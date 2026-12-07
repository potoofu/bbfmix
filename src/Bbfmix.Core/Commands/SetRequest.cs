using Bbfmix.Core.Devices;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Commands;

/// <summary>
/// One change requested with <c>bbfmix set</c>. Parsed from the command's words by
/// <see cref="SetRequest.Parse"/>, applied to the mixer with <see cref="Apply"/>.
/// </summary>
public abstract record SetRequest
{
    /// <summary>True when the change would raise a level above 0 dB, which needs <c>--allow-boost</c>.</summary>
    public virtual bool IsBoost => false;

    public abstract void Apply(IMixerDevice model, PanLaw law);

    /// <summary>
    /// The request as this device understands it: in PC mode a playback channel is mixed as its
    /// pair (pcm-ph3 sets PCM PH3/4). Throws when the device has no such source.
    /// </summary>
    public virtual SetRequest For(IMixerDevice device) => this;

    /// <summary>What will be changed, in words, for the confirmation line.</summary>
    public abstract string Describe(PanLaw law);

    public const string Usage = """
        bbfmix set <output> <source> <level> [--pan <pan>]   route a source into an output or pair
        bbfmix set <output> level <level>                    output level (Main-Out)
        bbfmix set <input> gain <dB>                         mic 0..65 dB, line 0..9 dB
        bbfmix set <input> 48v|pad on|off                    mic inputs
        bbfmix set <input> sens -10dbv|+4dbu|boost           line inputs IN3/IN4 (boost: PC mode)
        bbfmix set clock autosync|internal
        bbfmix set spdif-optical|spdif-pro|spdif-emphasis on|off
        bbfmix set <setting> <value>                         PC mode: EQ, width, DIM … ("bbfmix settings" lists them)

        outputs: main, phones, spdif, adat34, adat56, adat78 (pairs) or an1, ph3, as1, adat3 … (single)
        sources: inputs an1/mic1, an2/mic2, in3/line3, in4/line4, as1, as2, adat3 …
                 playback channels pcm-an1, pcm-ph3, pcm-as1 …
                 PC mode: an1 … in4, and the pairs as12, adat34 …, pcm-an12, pcm-ph34 …
        levels:  -12, -12db, +3, 0, off
        pan:     -100..100, c, l50, r100 (pairs only; default centre)
        """;

    /// <summary>Parses the words after <c>set</c>. Returns null and an error message when they don't make sense.</summary>
    public static SetRequest? Parse(IReadOnlyList<string> args, string? panText, out string? error)
    {
        error = null;
        if (args.Count < 2 || args.Count > 3)
        {
            error = "Expected 2 or 3 words after \"set\".";
            return null;
        }

        var first = args[0].ToLowerInvariant();
        var second = args[1].ToLowerInvariant();

        if (panText is not null && (args.Count == 2 || !IsRouteForm(second)))
        {
            error = "--pan only applies to routes (set <output> <source> <level>).";
            return null;
        }

        if (args.Count == 2)
        {
            return ParseDeviceSetting(first, second, out error);
        }

        var third = args[2];
        switch (second)
        {
            case "level":
                if (!Channels.TryParseOutputTarget(first, out var levelTarget))
                {
                    error = $"Unknown output \"{args[0]}\".";
                    return null;
                }

                return Levels.TryParseDb(third, out var levelDb)
                    ? new OutputLevelSet(levelTarget, levelDb)
                    : Fail($"Invalid level \"{third}\".", out error);

            case "gain":
            case "48v":
            case "phantom":
            case "pad":
            case "sens":
                return ParseInputSetting(args[0], second, third, out error);
        }

        if (!Channels.TryParseOutputTarget(first, out var target))
        {
            error = $"Unknown output \"{args[0]}\".";
            return null;
        }

        if (!Channels.TryParseSource(second, out var source))
        {
            error = $"Unknown source \"{args[1]}\". Inputs are an1 … adat8 (or mic1, line4); playback channels are pcm-an1 … pcm-adat8.";
            return null;
        }

        if (!Levels.TryParseDb(third, out var db))
        {
            error = $"Invalid level \"{third}\".";
            return null;
        }

        double? pan = null;
        if (panText is not null)
        {
            if (!target.IsPair)
            {
                error = $"--pan needs an output pair (for example \"phones\"), not the single output {target}.";
                return null;
            }

            if (!Levels.TryParsePan(panText, out var p))
            {
                error = $"Invalid pan \"{panText}\". Use -100..100, c, l50 or r100.";
                return null;
            }

            pan = p;
        }

        return new RouteSet(source, target, db, pan);
    }

    private static bool IsRouteForm(string second) =>
        second is not ("level" or "gain" or "48v" or "phantom" or "pad" or "sens");

    private static SetRequest? ParseDeviceSetting(string first, string second, out string? error)
    {
        error = null;
        switch (first)
        {
            case "clock":
                return second switch
                {
                    "autosync" => new ClockSet(ClockSource.AutoSync),
                    "internal" => new ClockSet(ClockSource.Internal),
                    _ => Fail($"Clock must be autosync or internal, not \"{second}\".", out error),
                };
            case "spdif-optical":
            case "spdif-pro":
            case "spdif-emphasis":
                if (!TryParseOnOff(second, out var on))
                {
                    return Fail($"Expected on or off, not \"{second}\".", out error);
                }

                var control = first switch
                {
                    "spdif-optical" => DeviceSwitch.SpdifOptical,
                    "spdif-pro" => DeviceSwitch.SpdifPro,
                    _ => DeviceSwitch.SpdifEmphasis,
                };
                return new SwitchSet(first, control, on);
            default:
                // One of the device's own settings (PC mode's EQ, width, DIM …): checked against the device.
                return new ModeSettingSet(first, second);
        }
    }

    private static SetRequest? ParseInputSetting(string inputText, string setting, string value, out string? error)
    {
        error = null;
        if (!Channels.TryParseInput(inputText, out var input))
        {
            return Fail($"Unknown input \"{inputText}\".", out error);
        }

        switch (setting)
        {
            case "gain":
                if (!Channels.HasGain(input))
                {
                    return Fail($"{Channels.Label(input)} has no gain; only mic (AN1/AN2) and line (IN3/IN4) inputs do.", out error);
                }

                return Levels.TryParseDb(value, out var db) && db >= 0
                    ? new GainSet(input, db)
                    : Fail($"Invalid gain \"{value}\".", out error);

            case "48v":
            case "phantom":
            case "pad":
                if (!Channels.IsMic(input))
                {
                    return Fail($"{Channels.Label(input)} has no {setting.ToUpperInvariant()}; only mic inputs AN1/AN2 do.", out error);
                }

                if (!TryParseOnOff(value, out var on))
                {
                    return Fail($"Expected on or off, not \"{value}\".", out error);
                }

                return setting == "pad" ? new PadSet(input, on) : new PhantomSet(input, on);

            default: // sens
                if (!Channels.IsLine(input))
                {
                    return Fail($"{Channels.Label(input)} has no sensitivity setting; only line inputs IN3/IN4 do.", out error);
                }

                return value.ToLowerInvariant() switch
                {
                    "-10dbv" or "-10" => new SensitivitySet(input, LineSensitivity.Minus10dBV),
                    "+4dbu" or "4dbu" or "+4" or "4" => new SensitivitySet(input, LineSensitivity.Plus4dBu),
                    "boost" => new SensitivitySet(input, LineSensitivity.Boost),
                    _ => Fail($"Sensitivity must be -10dbv, +4dbu or (PC mode) boost, not \"{value}\".", out error),
                };
        }
    }

    private static bool TryParseOnOff(string text, out bool on)
    {
        switch (text.ToLowerInvariant())
        {
            case "on" or "1" or "true" or "yes":
                on = true;
                return true;
            case "off" or "0" or "false" or "no":
                on = false;
                return true;
            default:
                on = false;
                return false;
        }
    }

    private static SetRequest? Fail(string message, out string? error)
    {
        error = message;
        return null;
    }
}

public sealed record RouteSet(Source Source, OutputTarget Target, double LevelDb, double? Pan) : SetRequest
{
    public override bool IsBoost => LevelDb > 0;

    public override SetRequest For(IMixerDevice device) => device.TryParseSource(Source.Key, out var source)
        ? this with { Source = source }
        : throw new MixerException($"In {SettingNames.Label(device.Mode)} there is no source {Source.Key} ({Source.Label}). " +
            $"Sources: {string.Join(", ", device.Sources.Select(s => s.Key))}.");

    public override void Apply(IMixerDevice model, PanLaw law)
    {
        if (Target.IsPair)
        {
            model.SetMix(Source, Channels.PairOf(Target.Left), new Mix(LevelDb, Pan ?? 0), law);
        }
        else
        {
            model.SetRouteDb(Source, Target.Left, LevelDb);
        }
    }

    public override string Describe(PanLaw law) => Target.IsPair
        ? $"{Source.Label} → {Target}: {Levels.FormatDb(LevelDb)}, pan {Levels.FormatPan(Pan ?? 0)}"
        : $"{Source.Label} → {Target}: {Levels.FormatDb(LevelDb)}";
}

public sealed record OutputLevelSet(OutputTarget Target, double LevelDb) : SetRequest
{
    public override bool IsBoost => LevelDb > 0;

    public override void Apply(IMixerDevice model, PanLaw law)
    {
        foreach (var output in Target.All)
        {
            model.SetOutputLevelDb(output, LevelDb);
        }
    }

    public override string Describe(PanLaw law) => $"Output level {Target}: {Levels.FormatDb(LevelDb)}";
}

public sealed record GainSet(Input Input, double Db) : SetRequest
{
    public override void Apply(IMixerDevice model, PanLaw law) => model.SetGainDb(Input, Db);

    public override string Describe(PanLaw law) => $"Gain {Channels.Label(Input)}: +{Db:0.#} dB";
}

public sealed record PhantomSet(Input Input, bool On) : SetRequest
{
    public override void Apply(IMixerDevice model, PanLaw law) => model.SetPhantom(Input, On);

    public override string Describe(PanLaw law) => $"48V {Channels.Label(Input)}: {(On ? "on" : "off")}";
}

public sealed record PadSet(Input Input, bool On) : SetRequest
{
    public override void Apply(IMixerDevice model, PanLaw law) => model.SetPad(Input, On);

    public override string Describe(PanLaw law) => $"PAD {Channels.Label(Input)}: {(On ? "on" : "off")}";
}

public sealed record SensitivitySet(Input Input, LineSensitivity Value) : SetRequest
{
    public override void Apply(IMixerDevice model, PanLaw law) => model.SetSensitivity(Input, Value);

    public override string Describe(PanLaw law) =>
        $"Sensitivity {Channels.Label(Input)}: {SettingNames.Label(Value)}";
}

public sealed record ClockSet(ClockSource Value) : SetRequest
{
    public override void Apply(IMixerDevice model, PanLaw law) => model.SetClockSource(Value);

    public override string Describe(PanLaw law) => $"Clock source: {SettingNames.Label(Value)}";
}

public sealed record SwitchSet(string Setting, DeviceSwitch Switch, bool On) : SetRequest
{
    public override void Apply(IMixerDevice model, PanLaw law)
    {
        if (!model.Has(Switch))
        {
            throw new MixerException($"{Setting} doesn't exist in {SettingNames.Label(model.Mode)}.");
        }

        model.SetSwitch(Switch, On);
    }

    public override string Describe(PanLaw law) => $"{Setting}: {(On ? "on" : "off")}";
}

/// <summary>
/// One of the device's own settings (<see cref="IMixerDevice.Settings"/>), such as
/// <c>set an1-eq1-gain +3</c> or <c>set dim on</c>. <see cref="For"/> finds it and reads the value.
/// </summary>
public sealed record ModeSettingSet(string Key, string Value) : SetRequest
{
    public DeviceSetting? Setting { get; init; }

    public long Raw { get; init; }

    public override SetRequest For(IMixerDevice device)
    {
        var setting = device.Settings.FirstOrDefault(s => s.Key == Key)
            ?? throw new MixerException(device.Settings.Count == 0
                ? $"Unknown setting \"{Key}\". See \"bbfmix set --help\"" +
                    (device.Mode == DeviceMode.ClassCompliant ? " (EQ, width, DIM and the like are only in PC mode)." : ".")
                : $"Unknown setting \"{Key}\". \"bbfmix settings\" lists the settings of {SettingNames.Label(device.Mode)}.");
        return setting.TryParse(Value, out var raw)
            ? this with { Setting = setting, Raw = raw }
            : throw new MixerException($"{Key} can't be \"{Value}\": it is {setting.Range}.");
    }

    public override void Apply(IMixerDevice model, PanLaw law) =>
        model.SetSetting(Setting ?? throw new InvalidOperationException("Call For(device) first."), Raw);

    public override string Describe(PanLaw law) => Setting is { } setting
        ? $"{setting.Group}, {setting.Label}: {setting.Format(Raw)}"
        : $"{Key}: {Value}";
}
