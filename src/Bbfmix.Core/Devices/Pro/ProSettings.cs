using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Devices.Pro;

/// <summary>
/// The settings PC mode has beyond routes, levels and the input basics: per analog input trim,
/// phase, EQ and low cut; width of the stereo sources; loopback of the output pairs; DIM, mono,
/// Main Out and cue. The controls, ranges and defaults are those of driver 0.2.13
/// (<c>pc-mode-controls.txt</c>, checked by ProSettingsTests).
/// <para>
/// The driver is young and its controls still change between versions, so a card may lack some of
/// these: <see cref="ProDevice.Settings"/> has only those it has.
/// </para>
/// <para>
/// Left out: the FX bus (sends and returns have no reverb or echo controls in the driver),
/// Stereo Split (it would break mixing playback as pairs), Varispeed (it changes the sample rate),
/// and the front panel. The driver has no meter controls.
/// </para>
/// </summary>
public static class ProSettings
{
    private static readonly string[] BandTypes = ["Off", "Bell", "Low Shelf", "High Shelf"];
    private static readonly string[] Slopes = ["6 dB/oct", "12 dB/oct", "18 dB/oct", "24 dB/oct"];
    private static readonly string[] Pairs = ["AN1/2", "PH3/4", "AS1/2", "ADAT3/4", "ADAT5/6", "ADAT7/8"];

    // The order of the driver's "Front Panel Selection".
    private static readonly string[] Selections = ["Left", "Right", "Both", "None", "Unknown"];

    private static readonly Input[] Analog = [Input.AN1, Input.AN2, Input.IN3, Input.IN4];

    public const string Monitor = "Monitor";
    public const string FrontPanel = "Front panel";
    public const string Width = "Width";
    public const string Loopback = "Loopback";
    public const string AnalogInputs = "Analog inputs";

    public static IReadOnlyList<DeviceSetting> All { get; } = Build();

    private static List<DeviceSetting> Build()
    {
        var all = new List<DeviceSetting>
        {
            Switch("dim", Monitor, "DIM", "Dim Switch"),
            Number("dim-level", Monitor, "DIM amount", "Dim Level", 0, 65, 20, unit: "dB") with { Unverified = true },
            Switch("mono", Monitor, "Main out in mono", "Main Mono Switch"),
            Choice("main-out", Monitor, "Main Out (front-panel knob)", "Main Out", Pairs, 1),
            Choice("cue", Monitor, "Cue (listen to a pair on Main Out)", "Cue", ["Off", .. Pairs], 0),
            GainWheel("an12-wheel", "AN1/2", 0, "gain wheel and SET (48V) act on", " SET = its 48V."),
            GainWheel("in34-wheel", "IN3/4", 1, "gain wheel acts on"),
        };

        foreach (var input in Analog)
        {
            var i = (int)input;
            var name = $"AN{i + 1}";
            var key = Channels.Key(input);
            var group = $"{Channels.Name(input)} {Channels.Label(input)}";
            all.Add(Number($"{key}-trim", group, "Trim", new ControlId($"{name} Trim Volume", i), -65, 6, 0, unit: "dB", signed: true));
            all.Add(Switch($"{key}-phase", group, "Phase invert", new ControlId($"{name} Phase Switch", i)));
            all.Add(Switch($"{key}-eq", group, "EQ", $"{name} EQ Enable"));
            all.Add(Number($"{key}-lowcut", group, "Low cut", $"{name} EQ Low Cut Freq", 0, 20000, 0, unit: "Hz") with { Octaves = true });
            all.Add(Choice($"{key}-lowcut-slope", group, "Low cut slope", $"{name} EQ Low Cut Slope", Slopes, 0));
            for (var band = 1; band <= 3; band++)
            {
                var control = $"{name} EQ Band {band}";
                all.Add(Choice($"{key}-eq{band}-type", group, $"Band {band} type", $"{control} Type", BandTypes, 0));
                all.Add(Number($"{key}-eq{band}-freq", group, $"Band {band} frequency", $"{control} Freq", 0, 20000, 0, unit: "Hz") with { Octaves = true });
                all.Add(Number($"{key}-eq{band}-gain", group, $"Band {band} gain", $"{control} Gain", -240, 240, 0, unit: "dB", signed: true, scale: 0.1) with { Step = 5, BigStep = 30 });
                all.Add(Number($"{key}-eq{band}-q", group, $"Band {band} Q", $"{control} Q", 5, 1000, 100, scale: 0.01) with { Step = 10, BigStep = 50 });
            }
        }

        all.Add(Switch("an12-link", AnalogInputs, "AN1/2 linked as a stereo pair", "AN1/2 Link Switch"));
        // Since driver 0.2.13. The global "MS Processor Switch" before it only muted AN2 in two mixes,
        // so it is not used as a stand-in on older drivers.
        all.Add(Switch("ms", AnalogInputs, "AN1/2 decoded as mid and side (M/S)", "AN1/2 MS Processor Switch"));
        all.Add(Switch("an1-to-an2", AnalogInputs, "AN1 also on AN2 (AN 1>2)", "AN 1>2 Switch"));
        all.Add(Switch("eq-for-record", AnalogInputs, "EQ also on the recorded signal", "EQ for Record Switch", 1));

        foreach (var source in ProControls.Sources.Where(s => s.IsStereo))
        {
            all.Add(Number($"{source.Key}-width", Width, source.Label, $"{ProControls.SourceName(source)} Width", -100, 100, 100, unit: "%")
                with { Step = 5, BigStep = 25 });
        }

        foreach (var pair in Channels.AllPairs)
        {
            all.Add(Switch($"{Channels.Key(pair)}-loopback", Loopback, $"{Channels.Label(pair)} back to the recording channels",
                new ControlId("Loopback Switch", (int)pair)));
        }

        return all;
    }

    /// <summary>
    /// Which input of a pair the unit's SELECT button is on. The unit doesn't say, and while the
    /// driver doesn't know (after a replug), the gain wheel changes nothing. The driver follows
    /// later SELECT presses by itself. Not in presets: a preset would overwrite what is true now.
    /// </summary>
    private static DeviceSetting GainWheel(string key, string pair, int index, string label, string note = "") =>
        Choice(key, FrontPanel, $"{pair} {label}", new ControlId("Front Panel Selection", index), Selections, 4) with
        {
            InPresets = false,
            Hint = $"Press IN until {pair} lights, then SELECT once: pick what is lit.{note}",
        };

    private static DeviceSetting Switch(string key, string group, string label, ControlId control, long @default = 0) =>
        new(key, group, label, SettingKind.Switch, control, @default);

    private static DeviceSetting Choice(string key, string group, string label, ControlId control, IReadOnlyList<string> items, long @default) =>
        new(key, group, label, SettingKind.Choice, control, @default) { Max = items.Count - 1, Items = items };

    private static DeviceSetting Number(string key, string group, string label, ControlId control, long min, long max, long @default,
        string unit = "", bool signed = false, double scale = 1) =>
        new(key, group, label, SettingKind.Number, control, @default)
        {
            Min = min,
            Max = max,
            Unit = unit,
            Signed = signed,
            Scale = scale,
        };
}
