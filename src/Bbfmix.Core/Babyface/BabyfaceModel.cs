using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Babyface;

public enum LineSensitivity
{
    Minus10dBV = 0,
    Plus4dBu = 1,
}

public enum ClockSource
{
    AutoSync = 0,
    Internal = 1,
}

/// <summary>
/// Typed access to the Babyface Pro mixer on top of an <see cref="IMixerBackend"/>.
/// Values come from the kernel's cache; see docs/hardware.md for why they can differ
/// from the device until they have been written once.
/// </summary>
public sealed class BabyfaceModel(IMixerBackend backend)
{
    public IMixerBackend Backend { get; } = backend;

    /// <summary>Controls the model expects but the card doesn't have (empty for a real Babyface Pro).</summary>
    public IReadOnlyList<string> MissingControls() =>
        [.. ControlNames.AllDefinitions.Select(d => d.Name).Where(n => !Backend.HasControl(n))];

    // Routes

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
        Backend.Write(ControlNames.Sensitivity(input) ?? throw NoSetting(input, "sensitivity"), (long)value);

    // Device settings

    public ClockSource GetClockSource() => (ClockSource)Backend.Read(ControlNames.ClockSource);

    public void SetClockSource(ClockSource value) => Backend.Write(ControlNames.ClockSource, (long)value);

    public bool GetSwitch(string controlName) => Backend.Read(controlName) != 0;

    public void SetSwitch(string controlName, bool on) => Backend.Write(controlName, on ? 1 : 0);

    /// <summary>A control's value in words: "-12.0 dB (raw 8231)", "on", "+4dBu".</summary>
    public string Describe(string controlName, long raw)
    {
        var info = Backend.Controls.FirstOrDefault(c => c.Name == controlName);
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

    private static MixerException NoSetting(Input input, string setting) =>
        new($"Input {Channels.Name(input)} ({Channels.Label(input)}) has no {setting} setting");
}
