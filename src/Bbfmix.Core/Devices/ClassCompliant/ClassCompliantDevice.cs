using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Devices.ClassCompliant;

/// <summary>
/// The Babyface Pro in class-compliant mode, through the kernel's snd-usb-audio controls.
/// Values come from the kernel's cache; see docs/hardware.md for why they can differ
/// from the device until they have been written once.
/// </summary>
public sealed class ClassCompliantDevice(IMixerBackend backend) : IMixerDevice
{
    public DeviceMode Mode => DeviceMode.ClassCompliant;

    public IMixerBackend Backend { get; } = backend;

    public int ExpectedControlCount => ControlNames.AllDefinitions.Count;

    public IReadOnlyList<Source> Sources => Channels.AllSources;

    // Only mono sources: class-compliant mode routes every channel on its own.
    public bool TryParseSource(string text, out Source source) => Channels.TryParseSource(text, out source) && !source.IsStereo;

    /// <summary>Controls the model expects but the card doesn't have (empty for a real Babyface Pro).</summary>
    public IReadOnlyList<string> MissingControls() =>
        [.. ControlNames.AllDefinitions.Select(d => d.Name).Where(n => !Backend.HasControl(n))];

    // Routes. Reads clear bit 0 and writes are always even: see Levels.Even and docs/hardware.md.

    public long GetRouteRaw(Source source, Output output) => Levels.Even(Backend.Read(ControlNames.Route(source, output)));

    /// <summary>
    /// True when the kernel has this route's device address wrong, because an odd value was
    /// written to it since the Babyface was plugged in. Writes would go elsewhere in the device,
    /// so bbfmix refuses them until the Babyface is replugged.
    /// </summary>
    public bool IsRouteBroken(Source source, Output output) => IsBroken(ControlNames.Route(source, output));

    /// <summary>Same as <see cref="IsRouteBroken"/> by control name; always false for non-route controls.</summary>
    public bool IsBroken(string controlName) =>
        ControlNames.KindOf(controlName) == ValueKind.Volume
        && !ControlNames.IsOutputLevel(controlName) // their address has bit 9 set on purpose
        && (Backend.Read(controlName) & 1) != 0;

    /// <summary>All routes the kernel would currently send to the wrong address.</summary>
    public IReadOnlyList<string> BrokenRoutes() =>
        [.. ControlNames.AllDefinitions.Select(d => d.Name).Where(n => Backend.HasControl(n) && IsBroken(n))];

    public void SetRouteRaw(Source source, Output output, long raw)
    {
        ThrowIfBroken(source, output);
        Backend.Write(ControlNames.Route(source, output), Levels.Even(raw));
    }

    private void ThrowIfBroken(Source source, Output output)
    {
        if (IsRouteBroken(source, output))
        {
            throw new MixerException(
                $"{source.Label} → {Channels.Name(output)} can't be changed until the Babyface is unplugged and plugged back in: " +
                "an odd value was written to it, and the kernel now sends its writes to the wrong place (kernel bug, see docs/hardware.md).");
        }
    }

    public double GetRouteDb(Source source, Output output) => Levels.RawToDb(GetRouteRaw(source, output));

    public void SetRouteDb(Source source, Output output, double db) => SetRouteRaw(source, output, Levels.DbToRaw(db));

    /// <summary>Level and pan of a source on a stereo output pair, worked out from its two route controls.</summary>
    public Mix GetMix(Source source, OutputPair pair, PanLaw law)
    {
        var (left, right) = Channels.Outputs(pair);
        return Levels.Combine(GetRouteRaw(source, left), GetRouteRaw(source, right), law);
    }

    public bool Holds(Source source, OutputPair pair, Mix mix, PanLaw law)
    {
        var (left, right) = Channels.Outputs(pair);
        var (rawLeft, rawRight) = Levels.Split(mix, law);
        return Levels.Even(rawLeft) == GetRouteRaw(source, left) && Levels.Even(rawRight) == GetRouteRaw(source, right);
    }

    public void SetMix(Source source, OutputPair pair, Mix mix, PanLaw law)
    {
        var (left, right) = Channels.Outputs(pair);
        var (rawLeft, rawRight) = Levels.Split(mix, law);
        ThrowIfBroken(source, left);
        ThrowIfBroken(source, right);
        SetRouteRaw(source, left, rawLeft);
        SetRouteRaw(source, right, rawRight);
    }

    // Output levels. The kernel reads Main-Out back with bit 0 always set and treats
    // writing v right after v−1 as "no change" (see docs/hardware.md). So bbfmix only
    // writes even values and clears bit 0 when reading; the 1/65536 difference is inaudible.

    public long GetOutputLevelRaw(Output output) => Backend.Read(ControlNames.OutputLevel(output)) & ~1L;

    public double GetOutputLevelDb(Output output) => Levels.RawToDb(GetOutputLevelRaw(output));

    /// <summary>
    /// True when the kernel has no real value for this output level: it reads 1 until the
    /// control is first written after plug-in (it also reads 1 after writing 0). The device
    /// then keeps its own level, which can't be read.
    /// </summary>
    public bool IsOutputLevelUnknown(Output output) => Backend.Read(ControlNames.OutputLevel(output)) == 1;

    public void SetOutputLevelDb(Output output, double db) =>
        Backend.Write(ControlNames.OutputLevel(output), Levels.DbToRaw(db) & ~1L);

    // Input settings

    public double GetGainDb(Input input)
    {
        var raw = Backend.Read(ControlNames.Gain(input) ?? throw NoSetting(input, "gain"));
        return Channels.IsMic(input) ? Levels.MicGainDb(raw) : Levels.LineGainDb(raw);
    }

    public void SetGainDb(Input input, double db)
    {
        var name = ControlNames.Gain(input) ?? throw NoSetting(input, "gain");
        Backend.Write(name, Channels.IsMic(input) ? Levels.MicGainRaw(db) : Levels.LineGainRaw(db));
    }

    public bool GetPhantom(Input input) => Backend.Read(ControlNames.Phantom(input) ?? throw NoSetting(input, "48V")) != 0;

    public void SetPhantom(Input input, bool on) => Backend.Write(ControlNames.Phantom(input) ?? throw NoSetting(input, "48V"), on ? 1 : 0);

    public bool GetPad(Input input) => Backend.Read(ControlNames.Pad(input) ?? throw NoSetting(input, "PAD")) != 0;

    public void SetPad(Input input, bool on) => Backend.Write(ControlNames.Pad(input) ?? throw NoSetting(input, "PAD"), on ? 1 : 0);

    public LineSensitivity GetSensitivity(Input input) =>
        (LineSensitivity)Backend.Read(ControlNames.Sensitivity(input) ?? throw NoSetting(input, "sensitivity"));

    public void SetSensitivity(Input input, LineSensitivity value) =>
        Backend.Write(ControlNames.Sensitivity(input) ?? throw NoSetting(input, "sensitivity"), value switch
        {
            LineSensitivity.Boost => throw new MixerException("Boost exists only in PC mode"),
            _ => (long)value,
        });

    // Device settings

    public ClockSource GetClockSource() => (ClockSource)Backend.Read(ControlNames.ClockSource);

    public void SetClockSource(ClockSource value) => Backend.Write(ControlNames.ClockSource, (long)value);

    public bool Has(DeviceSwitch setting) => true;

    public bool GetSwitch(DeviceSwitch setting) => Backend.Read(ControlNames.Switch(setting)) != 0;

    public void SetSwitch(DeviceSwitch setting, bool on) => Backend.Write(ControlNames.Switch(setting), on ? 1 : 0);

    /// <summary>Class-compliant mode has no EQ, width, DIM and the like: snd-usb-audio doesn't expose them.</summary>
    public IReadOnlyList<DeviceSetting> Settings => [];

    public long GetSetting(DeviceSetting setting) => throw NoSetting(setting);

    public void SetSetting(DeviceSetting setting, long raw) => throw NoSetting(setting);

    private static MixerException NoSetting(DeviceSetting setting) =>
        new($"{setting.Key} doesn't exist in class-compliant mode");

    public string Describe(ControlId id, long raw, bool brief = false)
    {
        var controlName = id.Name;
        if (brief)
        {
            return ControlNames.KindOf(controlName) == ValueKind.Volume
                ? Levels.FormatDb(Levels.RawToDb(raw))
                : Describe(id, raw).Split(" (raw", 2)[0];
        }

        var info = Backend.Controls.FirstOrDefault(c => c.Id == id);
        return ControlNames.KindOf(controlName) switch
        {
            ValueKind.Volume when ControlNames.IsOutputLevel(controlName) && raw == 1 =>
                "unknown: not set since plug-in, the device uses its own level (raw 1)",
            ValueKind.Volume when ControlNames.IsOutputLevel(controlName) =>
                $"{Levels.FormatDb(Levels.RawToDb(raw & ~1L))} (raw {raw}; the front-panel knob may have changed it since)",
            ValueKind.Volume => $"{Levels.FormatDb(Levels.RawToDb(raw))} (raw {raw})",
            ValueKind.MicGain => $"+{Levels.MicGainDb(raw):0} dB (raw {raw})",
            ValueKind.LineGain => $"+{Levels.LineGainDb(raw):0.0} dB (raw {raw})",
            _ when info?.Type == ControlType.Boolean => raw != 0 ? "on" : "off",
            _ when info?.Type == ControlType.Enumerated && raw >= 0 && raw < info.Items.Count => info.Items[(int)raw],
            _ => raw.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    public IReadOnlyList<ControlChange> Diff(Preset preset) => ClassCompliantPresets.Diff(this, preset);

    public ApplyResult Apply(Preset preset, bool resync) => ClassCompliantPresets.Apply(this, preset, resync);

    private static MixerException NoSetting(Input input, string setting) =>
        new($"Input {Channels.Name(input)} ({Channels.Label(input)}) has no {setting} setting");
}
