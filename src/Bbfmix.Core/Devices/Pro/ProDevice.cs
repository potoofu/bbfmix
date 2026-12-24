using System.Globalization;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Devices.Pro;

/// <summary>
/// The Babyface Pro in RME's PC mode, through the controls of the out-of-tree driver
/// snd-usb-babyface-pro (see docs/hardware.md). Unlike class-compliant mode, the driver's values
/// are what the device has, and it has none of snd-usb-audio's quirks. Sources AN1 to AN4 are mono;
/// the digital inputs and the playback channels come in stereo pairs, mixed with a balance.
/// Not verified on hardware yet: that writes behave as the driver documents.
/// </summary>
public sealed class ProDevice(IMixerBackend backend) : IMixerDevice
{
    public DeviceMode Mode => DeviceMode.Pro;

    public IMixerBackend Backend { get; } = backend;

    public int ExpectedControlCount => ProControls.Used.Count;

    public IReadOnlyList<string> MissingControls() =>
        [.. ProControls.Used.Where(id => !Backend.HasControl(id)).Select(id => id.ToString())];

    /// <summary>A simulated Babyface in PC mode, with the controls and values recorded from one.</summary>
    public static TableMixerBackend CreateFake(string? stateFile = null) =>
        new(ProControls.Table(), "BabyfacePro", "Babyface Pro (fake, PC mode)", stateFile);

    // Routes

    public IReadOnlyList<Source> Sources => ProControls.Sources;

    // A single playback channel stands for its pair (pcm-ph3 is PCM PH3/4); a single input of a
    // stereo pair doesn't, because its other side would change too.
    public bool TryParseSource(string text, out Source source)
    {
        if (Channels.TryParseSource(text, out source)
            && (source.Kind == SourceKind.Playback || ProControls.Sources.Contains(source))
            && Resolve(source) is { } known)
        {
            source = known;
            return true;
        }

        source = default;
        return false;
    }

    /// <summary>
    /// The source a channel is mixed as: itself, or the stereo pair it is one side of (playback
    /// channel PH3 is part of PCM PH3/4). Null when PC mode has no such source.
    /// </summary>
    private static Source? Resolve(Source source)
    {
        foreach (var candidate in ProControls.Sources)
        {
            if (candidate == source || (!source.IsStereo && candidate.Contains(source)))
            {
                return candidate;
            }
        }

        return null;
    }

    private static Source Known(Source source) =>
        Resolve(source) ?? throw new MixerException($"{source.Label} is not a source in PC mode");

    private static (long Unity, long Max) Scale(Source source) => source.IsStereo
        ? (Levels.ProStereoUnityRaw, Levels.ProStereoMaxRaw)
        : (Levels.ProMonoUnityRaw, Levels.ProMonoMaxRaw);

    /// <summary>A stereo source's pan is a balance: its left side goes left, its right side right.</summary>
    private static PanLaw LawFor(Source source, PanLaw law) => source.IsStereo ? PanLaw.Balance : law;

    private static int Side(Output output) => (int)output % 2;

    public double GetRouteDb(Source source, Output output)
    {
        source = Known(source);
        var values = Backend.ReadValues(ProControls.Route(source, Channels.PairOf(output)));
        return Levels.RawToDb(values[Side(output)], Scale(source).Unity);
    }

    public void SetRouteDb(Source source, Output output, double db)
    {
        source = Known(source);
        var (unity, max) = Scale(source);
        var id = ProControls.Route(source, Channels.PairOf(output));
        var values = Backend.ReadValues(id).ToArray();
        values[Side(output)] = Levels.DbToRaw(db, unity, max);
        Backend.WriteValues(id, values);
    }

    public Mix GetMix(Source source, OutputPair pair, PanLaw law)
    {
        source = Known(source);
        var values = Backend.ReadValues(ProControls.Route(source, pair));
        return Levels.Combine(values[0], values[1], LawFor(source, law), Scale(source).Unity);
    }

    public void SetMix(Source source, OutputPair pair, Mix mix, PanLaw law) =>
        Backend.WriteValues(ProControls.Route(Known(source), pair), RouteValues(Known(source), mix, law));

    public bool Holds(Source source, OutputPair pair, Mix mix, PanLaw law) =>
        Backend.ReadValues(ProControls.Route(Known(source), pair)).SequenceEqual(RouteValues(Known(source), mix, law));

    /// <summary>The matrix values (left, right) for a source's mix.</summary>
    internal static long[] RouteValues(Source source, Mix mix, PanLaw law)
    {
        var (unity, max) = Scale(source);
        var (left, right) = Levels.Split(mix, LawFor(source, law), unity, max);
        return [left, right];
    }

    public bool IsRouteBroken(Source source, Output output) => false;

    public IReadOnlyList<string> BrokenRoutes() => [];

    // Output levels: one master per pair, values left and right.

    public double GetOutputLevelDb(Output output) =>
        Levels.ProMasterDb(Backend.ReadValues(ProControls.Master(Channels.PairOf(output)))[Side(output)]);

    public bool IsOutputLevelUnknown(Output output) => false;

    public void SetOutputLevelDb(Output output, double db)
    {
        var id = ProControls.Master(Channels.PairOf(output));
        var values = Backend.ReadValues(id).ToArray();
        values[Side(output)] = Levels.ProMasterRaw(db);
        Backend.WriteValues(id, values);
    }

    // Input settings

    public double GetGainDb(Input input) => Backend.Read(ProControls.Gain(RequireGain(input)));

    public void SetGainDb(Input input, double db) =>
        Backend.Write(ProControls.Gain(RequireGain(input)), Levels.ProGainRaw(db, Channels.IsMic(input)));

    public bool GetPhantom(Input input) => Backend.Read(ProControls.Phantom(RequireMic(input, "48V"))) != 0;

    public void SetPhantom(Input input, bool on) => Backend.Write(ProControls.Phantom(RequireMic(input, "48V")), on ? 1 : 0);

    public bool GetPad(Input input) => Backend.Read(ProControls.Pad(RequireMic(input, "PAD"))) != 0;

    public void SetPad(Input input, bool on) => Backend.Write(ProControls.Pad(RequireMic(input, "PAD")), on ? 1 : 0);

    public LineSensitivity GetSensitivity(Input input) =>
        SensitivityOf(Backend.ReadValues(ProControls.InstrumentRefLevel)[ProControls.RefLevelItem(RequireLine(input))]);

    public void SetSensitivity(Input input, LineSensitivity value)
    {
        var values = Backend.ReadValues(ProControls.InstrumentRefLevel).ToArray();
        values[ProControls.RefLevelItem(RequireLine(input))] = RefLevelOf(value);
        Backend.WriteValues(ProControls.InstrumentRefLevel, values);
    }

    // The driver's items: +4dBu, −10dBV, Boost.
    internal static LineSensitivity SensitivityOf(long item) => item switch
    {
        0 => LineSensitivity.Plus4dBu,
        2 => LineSensitivity.Boost,
        _ => LineSensitivity.Minus10dBV,
    };

    internal static long RefLevelOf(LineSensitivity value) => value switch
    {
        LineSensitivity.Plus4dBu => 0,
        LineSensitivity.Boost => 2,
        _ => 1,
    };

    // Device settings. The driver's clock items are Internal and Optical In; syncing to the
    // optical input is what class-compliant mode calls AutoSync.

    public ClockSource GetClockSource() =>
        Backend.Read(ProControls.ClockSource) == 0 ? ClockSource.Internal : ClockSource.AutoSync;

    public void SetClockSource(ClockSource value) =>
        Backend.Write(ProControls.ClockSource, value == ClockSource.Internal ? 0 : 1);

    public bool Has(DeviceSwitch setting) => setting == DeviceSwitch.SpdifOptical;

    public bool GetSwitch(DeviceSwitch setting) => Backend.Read(SwitchControl(setting)) != 0;

    public void SetSwitch(DeviceSwitch setting, bool on) => Backend.Write(SwitchControl(setting), on ? 1 : 0);

    private static ControlId SwitchControl(DeviceSwitch setting) => setting == DeviceSwitch.SpdifOptical
        ? ProControls.OpticalOutFormat
        : throw new MixerException($"{SettingNames.Label(setting)} doesn't exist in PC mode");

    /// <summary>The settings whose control this driver version has.</summary>
    public IReadOnlyList<DeviceSetting> Settings { get; } = [.. ProSettings.All.Where(s => backend.HasControl(s.Control))];

    public long GetSetting(DeviceSetting setting) => Backend.Read(setting.Control);

    public void SetSetting(DeviceSetting setting, long raw)
    {
        if (raw < setting.Min || raw > setting.Max)
        {
            throw new MixerException($"{setting.Key} must be {setting.Range}");
        }

        Backend.Write(setting.Control, raw);
    }

    private static readonly Dictionary<ControlId, DeviceSetting> SettingByControl = ProSettings.All.ToDictionary(s => s.Control);

    public string Describe(ControlId id, long raw, bool brief = false)
    {
        if (SettingByControl.TryGetValue(id, out var setting))
        {
            return setting.Format(raw);
        }

        var text = ProControls.KindOf(id) switch
        {
            ProValueKind.MonoRoute => Levels.FormatDb(Levels.RawToDb(raw, Levels.ProMonoUnityRaw)),
            ProValueKind.StereoRoute => Levels.FormatDb(Levels.RawToDb(raw, Levels.ProStereoUnityRaw)),
            ProValueKind.Master => Levels.FormatDb(Levels.ProMasterDb(raw)),
            ProValueKind.Gain => $"+{raw} dB",
            _ => null,
        };
        if (text is not null)
        {
            return brief ? text : $"{text} (raw {raw.ToString(CultureInfo.InvariantCulture)})";
        }

        var info = Backend.Controls.FirstOrDefault(c => c.Id == id);
        return info?.Type switch
        {
            ControlType.Boolean => raw != 0 ? "on" : "off",
            ControlType.Enumerated when raw >= 0 && raw < info.Items.Count => info.Items[(int)raw],
            _ => raw.ToString(CultureInfo.InvariantCulture),
        };
    }

    // Presets

    public IReadOnlyList<ControlChange> Diff(Preset preset) => ProPresets.Diff(this, preset);

    public ApplyResult Apply(Preset preset, bool resync) => ProPresets.Apply(this, preset);

    private static Input RequireGain(Input input) => Channels.HasGain(input) ? input : throw NoSetting(input, "gain");

    private static Input RequireMic(Input input, string setting) => Channels.IsMic(input) ? input : throw NoSetting(input, setting);

    private static Input RequireLine(Input input) => Channels.IsLine(input) ? input : throw NoSetting(input, "sensitivity");

    private static MixerException NoSetting(Input input, string setting) =>
        new($"Input {Channels.Name(input)} ({Channels.Label(input)}) has no {setting} setting");
}
