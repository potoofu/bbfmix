using System.Reflection;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Devices.Pro;

/// <summary>
/// The controls of the PC-mode driver snd-usb-babyface-pro (0.2.13), as seen on the device (see
/// docs/hardware.md and <c>pc-mode-controls.txt</c>). A control is its name and index: the matrix
/// and the output masters are all "… Playback Volume". Nothing outside this folder builds them.
/// </summary>
public static class ProControls
{
    /// <summary>Matrix sources in the driver's order: their index in the matrix is pair × 14 + this.</summary>
    public static IReadOnlyList<Source> Sources { get; } =
    [
        Source.FromInput(Input.AN1),
        Source.FromInput(Input.AN2),
        Source.FromInput(Input.IN3),
        Source.FromInput(Input.IN4),
        Source.StereoInput(Input.AS1),
        Source.StereoInput(Input.ADAT3),
        Source.StereoInput(Input.ADAT5),
        Source.StereoInput(Input.ADAT7),
        .. Channels.AllPairs.Select(pair => Source.StereoPlayback(Channels.Outputs(pair).Left)),
    ];

    public const int SourceCount = 14;

    public static readonly ControlId ClockSource = "Sample Clock Source";

    /// <summary>Items: ADAT, S/PDIF.</summary>
    public static readonly ControlId OpticalOutFormat = "Optical Out Format";

    /// <summary>Two values, IN3 and IN4. Items: +4dBu, −10dBV, Boost.</summary>
    public static readonly ControlId InstrumentRefLevel = "Instrument Ref Level";

    /// <summary>The driver's name for a matrix source: AN1 … AN4, AS1/2, ADAT3/4 …, PB1 … PB6.</summary>
    public static string SourceName(Source source) => SourceIndex(source) switch
    {
        < 4 and var i => $"AN{i + 1}",
        < 8 => PairName(Channels.PairOf((Output)source.Index)), // AS1/2, ADAT3/4: named like the output pair
        var i => $"PB{i - 7}",
    };

    /// <summary>Where a source is in the driver's order (see <see cref="Sources"/>).</summary>
    public static int SourceIndex(Source source)
    {
        for (var i = 0; i < Sources.Count; i++)
        {
            if (Sources[i] == source)
            {
                return i;
            }
        }

        throw new MixerException($"{source.Label} is not a source in PC mode");
    }

    /// <summary>The driver's name for an output pair: AN1/2, PH3/4, AS1/2, ADAT3/4 …</summary>
    public static string PairName(OutputPair pair)
    {
        var (left, right) = Channels.Outputs(pair);
        return $"{Channels.Name(left)}/{new string([.. Channels.Name(right).SkipWhile(char.IsAsciiLetter)])}";
    }

    /// <summary>The matrix control of a source on an output pair; values left, right.</summary>
    public static ControlId Route(Source source, OutputPair pair) =>
        new($"{SourceName(source)} Playback Volume", (int)pair * SourceCount + SourceIndex(source));

    /// <summary>The output master of a pair; values left, right.</summary>
    public static ControlId Master(OutputPair pair) => new($"{PairName(pair)} Playback Volume", (int)pair);

    /// <summary>Gain of AN1, AN2 (0 to 65 dB) and IN3, IN4 (0 to 9 dB).</summary>
    public static ControlId Gain(Input input) => new("Mic 1 Capture Volume", (int)input);

    public static ControlId Phantom(Input input) => new("Phantom Power Mic 1", (int)input);

    public static ControlId Pad(Input input) => new("Pad Mic 1", (int)input);

    /// <summary>The value of <see cref="InstrumentRefLevel"/> that is this line input's.</summary>
    public static int RefLevelItem(Input input) => input == Input.IN3 ? 0 : 1;

    /// <summary>The controls bbfmix uses, to tell whether a card is a Babyface in PC mode.</summary>
    public static IReadOnlyList<ControlId> Used { get; } =
    [
        .. Channels.AllPairs.SelectMany(pair => Sources.Select(source => Route(source, pair))),
        .. Channels.AllPairs.Select(Master),
        .. new[] { Input.AN1, Input.AN2, Input.IN3, Input.IN4 }.Select(Gain),
        .. new[] { Input.AN1, Input.AN2 }.SelectMany(i => new[] { Phantom(i), Pad(i) }),
        InstrumentRefLevel,
        ClockSource,
        OpticalOutFormat,
    ];

    /// <summary>What a control holds, for display and for deciding what is audible.</summary>
    public static ProValueKind KindOf(ControlId id)
    {
        if (id.Name.EndsWith(" Playback Volume", StringComparison.Ordinal))
        {
            if (id.Index < Channels.AllPairs.Count && Master((OutputPair)id.Index) == id)
            {
                return ProValueKind.Master;
            }

            var source = Sources[id.Index % SourceCount];
            return source.IsStereo ? ProValueKind.StereoRoute : ProValueKind.MonoRoute;
        }

        return id.Name == "Mic 1 Capture Volume" ? ProValueKind.Gain : ProValueKind.Other;
    }

    /// <summary>The control table recorded from the device, for the fake.</summary>
    public static string Table()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("pc-mode-controls.txt")
            ?? throw new InvalidOperationException("The PC-mode control table is missing from the build");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public enum ProValueKind
{
    MonoRoute,
    StereoRoute,
    Master,
    Gain,
    Other,
}
