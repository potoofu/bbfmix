using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Devices.ClassCompliant;

/// <summary>
/// The kernel's ALSA control names for the Babyface Pro, built the same way as in
/// <c>sound/usb/mixer_quirks.c</c>. Nothing outside this class should build control names.
/// </summary>
public static class ControlNames
{
    public const string ClockSource = "Sample Clock Source";
    public const string SpdifOptical = "IEC958 Switch";
    public const string SpdifPro = "IEC958 Pro Mask";
    public const string SpdifEmphasis = "IEC958 Emphasis";

    public static string Switch(DeviceSwitch setting) => setting switch
    {
        DeviceSwitch.SpdifOptical => SpdifOptical,
        DeviceSwitch.SpdifPro => SpdifPro,
        _ => SpdifEmphasis,
    };

    public static IReadOnlyList<string> ClockSourceItems { get; } = ["AutoSync", "Internal"];

    public static IReadOnlyList<string> SensitivityItems { get; } = ["-10dBV", "+4dBu"];

    /// <summary>Route from a source into one output: <c>Line-IN4-PH3 Playback Volume</c>, <c>PCM-AN2-PH3 Playback Volume</c>.</summary>
    public static string Route(Source source, Output output) => (source.IsStereo, source.Kind) switch
    {
        (true, _) => throw new MixerException($"{source.Label} is a stereo source, which only PC mode has"),
        (_, SourceKind.Input) => $"{InputPrefix(source.AsInput)}-{Channels.Name(source.AsInput)}-{Channels.Name(output)} Playback Volume",
        _ => $"PCM-{Channels.Name(source.AsPlayback)}-{Channels.Name(output)} Playback Volume",
    };

    public static string OutputLevel(Output output) => $"Main-Out {Channels.Name(output)}";

    /// <summary>
    /// True for the <c>Main-Out</c> controls. The kernel reads these back with the lowest
    /// bit always set (see docs/hardware.md), so only even values are meaningful.
    /// </summary>
    public static bool IsOutputLevel(string name) => name.StartsWith("Main-Out ", StringComparison.Ordinal);

    /// <summary>Gain control, or null for inputs without gain (S/PDIF, ADAT).</summary>
    public static string? Gain(Input input) =>
        Channels.IsMic(input) || Channels.IsLine(input) ? $"{InputPrefix(input)}-{Channels.Name(input)} Gain" : null;

    /// <summary>48V control (mic inputs only), or null.</summary>
    public static string? Phantom(Input input) => Channels.IsMic(input) ? $"Mic-{Channels.Name(input)} 48V" : null;

    /// <summary>PAD control (mic inputs only), or null.</summary>
    public static string? Pad(Input input) => Channels.IsMic(input) ? $"Mic-{Channels.Name(input)} PAD" : null;

    /// <summary>Sensitivity control (line inputs IN3/IN4 only), or null.</summary>
    public static string? Sensitivity(Input input) => Channels.IsLine(input) ? $"Line-{Channels.Name(input)} Sens." : null;

    private static string InputPrefix(Input input) => Channels.IsMic(input) ? "Mic" : "Line";

    /// <summary>All 314 mixer controls the kernel creates, with their types and ranges.</summary>
    public static IReadOnlyList<ControlInfo> AllDefinitions { get; } = BuildDefinitions();

    private static List<ControlInfo> BuildDefinitions()
    {
        var list = new List<ControlInfo>();
        foreach (var output in Channels.AllOutputs)
        {
            foreach (var source in Channels.AllSources)
            {
                list.Add(Volume(Route(source, output)));
            }

            list.Add(Volume(OutputLevel(output)));
        }

        foreach (var input in Channels.AllInputs)
        {
            if (Gain(input) is { } gain)
            {
                list.Add(new ControlInfo(gain, ControlType.Integer, 0, Channels.IsMic(input) ? Levels.MicGainMax : Levels.LineGainMax, []));
            }

            if (Phantom(input) is { } phantom)
            {
                list.Add(Switch(phantom));
            }

            if (Pad(input) is { } pad)
            {
                list.Add(Switch(pad));
            }

            if (Sensitivity(input) is { } sens)
            {
                list.Add(new ControlInfo(sens, ControlType.Enumerated, 0, 1, SensitivityItems));
            }
        }

        list.Add(new ControlInfo(ClockSource, ControlType.Enumerated, 0, 1, ClockSourceItems));
        list.Add(Switch(SpdifOptical));
        list.Add(Switch(SpdifPro));
        list.Add(Switch(SpdifEmphasis));
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;

        static ControlInfo Volume(string name) => new(name, ControlType.Integer, 0, Levels.MaxRaw, []);
        static ControlInfo Switch(string name) => new(name, ControlType.Boolean, 0, 1, []);
    }

    /// <summary>What kind of value a control holds, for display.</summary>
    public static ValueKind KindOf(string name)
    {
        if (name.EndsWith(" Playback Volume", StringComparison.Ordinal) || IsOutputLevel(name))
        {
            return ValueKind.Volume;
        }

        if (name.StartsWith("Mic-", StringComparison.Ordinal) && name.EndsWith(" Gain", StringComparison.Ordinal))
        {
            return ValueKind.MicGain;
        }

        if (name.StartsWith("Line-", StringComparison.Ordinal) && name.EndsWith(" Gain", StringComparison.Ordinal))
        {
            return ValueKind.LineGain;
        }

        return ValueKind.Other;
    }
}

public enum ValueKind
{
    Volume,
    MicGain,
    LineGain,
    Other,
}
