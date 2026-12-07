namespace Bbfmix.Core.Devices;

/// <summary>Hardware inputs, in the kernel's order (= capture AUX0..AUX11).</summary>
public enum Input
{
    AN1, AN2, IN3, IN4, AS1, AS2, ADAT3, ADAT4, ADAT5, ADAT6, ADAT7, ADAT8,
}

/// <summary>
/// Hardware outputs, in the kernel's order (= playback AUX0..AUX11). Playback channels
/// from the computer use the same names: playback channel PH3 is <c>playback_AUX2</c>.
/// </summary>
public enum Output
{
    AN1, AN2, PH3, PH4, AS1, AS2, ADAT3, ADAT4, ADAT5, ADAT6, ADAT7, ADAT8,
}

/// <summary>Stereo output pairs, as TotalMix groups them.</summary>
public enum OutputPair
{
    Main, Phones, Spdif, Adat34, Adat56, Adat78,
}

public enum SourceKind
{
    /// <summary>A hardware input (zero-latency monitoring).</summary>
    Input,

    /// <summary>A playback channel from the computer.</summary>
    Playback,
}

/// <summary>Something that can be mixed into an output: a hardware input or a playback channel.</summary>
public readonly record struct Source(SourceKind Kind, int Index)
{
    public static Source FromInput(Input input) => new(SourceKind.Input, (int)input);

    public static Source FromPlayback(Output playback) => new(SourceKind.Playback, (int)playback);

    public Input AsInput => Kind == SourceKind.Input ? (Input)Index : throw new InvalidOperationException("Not an input");

    public Output AsPlayback => Kind == SourceKind.Playback ? (Output)Index : throw new InvalidOperationException("Not a playback channel");

    /// <summary>Short name as used on the command line: <c>in4</c>, <c>pcm-ph3</c>.</summary>
    public string Key => Kind == SourceKind.Input
        ? Channels.Key((Input)Index)
        : "pcm-" + Channels.Key((Output)Index);

    public string Label => Kind == SourceKind.Input
        ? Channels.Label((Input)Index)
        : "PCM " + Channels.Name((Output)Index);

    public override string ToString() => Key;
}

/// <summary>One output or a stereo pair of outputs.</summary>
public readonly record struct OutputTarget(Output Left, Output? Right)
{
    public bool IsPair => Right is not null;

    public static OutputTarget Single(Output output) => new(output, null);

    public static OutputTarget Pair(OutputPair pair)
    {
        var (left, right) = Channels.Outputs(pair);
        return new OutputTarget(left, right);
    }

    public IEnumerable<Output> All => IsPair ? [Left, Right!.Value] : [Left];

    public override string ToString() => IsPair
        ? Channels.Label(Channels.PairOf(Left))
        : Channels.Name(Left);
}

/// <summary>
/// Channel names, labels and parsing. The kernel's channel arrays are the source of
/// truth for names and order (see docs/hardware.md).
/// </summary>
public static class Channels
{
    public const int Count = 12;

    public static IReadOnlyList<Input> AllInputs { get; } = Enum.GetValues<Input>();

    public static IReadOnlyList<Output> AllOutputs { get; } = Enum.GetValues<Output>();

    public static IReadOnlyList<OutputPair> AllPairs { get; } = Enum.GetValues<OutputPair>();

    public static IReadOnlyList<Source> AllSources { get; } =
        [.. AllInputs.Select(Source.FromInput), .. AllOutputs.Select(Source.FromPlayback)];

    /// <summary>Kernel name: AN1, IN3, ADAT5 …</summary>
    public static string Name(Input input) => input.ToString();

    /// <summary>Kernel name: AN1, PH3, ADAT5 …</summary>
    public static string Name(Output output) => output.ToString();

    public static string Key(Input input) => Name(input).ToLowerInvariant();

    public static string Key(Output output) => Name(output).ToLowerInvariant();

    public static string Key(OutputPair pair) => pair.ToString().ToLowerInvariant();

    public static string Label(Input input) => input switch
    {
        Input.AN1 => "Mic 1",
        Input.AN2 => "Mic 2",
        Input.IN3 => "Line 3",
        Input.IN4 => "Line 4",
        Input.AS1 => "S/PDIF L",
        Input.AS2 => "S/PDIF R",
        _ => "ADAT " + Name(input)[4..],
    };

    public static string Label(OutputPair pair) => pair switch
    {
        OutputPair.Main => "Main AN1/2",
        OutputPair.Phones => "Phones PH3/4",
        OutputPair.Spdif => "S/PDIF AS1/2",
        OutputPair.Adat34 => "ADAT 3/4",
        OutputPair.Adat56 => "ADAT 5/6",
        OutputPair.Adat78 => "ADAT 7/8",
        _ => pair.ToString(),
    };

    public static (Output Left, Output Right) Outputs(OutputPair pair) =>
        ((Output)((int)pair * 2), (Output)((int)pair * 2 + 1));

    public static OutputPair PairOf(Output output) => (OutputPair)((int)output / 2);

    public static bool IsMic(Input input) => input is Input.AN1 or Input.AN2;

    public static bool IsLine(Input input) => input is Input.IN3 or Input.IN4;

    /// <summary>True for the analog inputs, which have a gain: AN1, AN2 (mic), IN3, IN4 (line).</summary>
    public static bool HasGain(Input input) => IsMic(input) || IsLine(input);

    private static readonly Dictionary<string, Input> _inputAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mic1"] = Input.AN1,
        ["xlr1"] = Input.AN1,
        ["mic2"] = Input.AN2,
        ["xlr2"] = Input.AN2,
        ["line3"] = Input.IN3,
        ["line4"] = Input.IN4,
    };

    private static readonly Dictionary<string, OutputPair> _pairAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["main"] = OutputPair.Main,
        ["an12"] = OutputPair.Main,
        ["an1/2"] = OutputPair.Main,
        ["phones"] = OutputPair.Phones,
        ["ph34"] = OutputPair.Phones,
        ["ph3/4"] = OutputPair.Phones,
        ["spdif"] = OutputPair.Spdif,
        ["as12"] = OutputPair.Spdif,
        ["as1/2"] = OutputPair.Spdif,
        ["adat34"] = OutputPair.Adat34,
        ["adat3/4"] = OutputPair.Adat34,
        ["adat56"] = OutputPair.Adat56,
        ["adat5/6"] = OutputPair.Adat56,
        ["adat78"] = OutputPair.Adat78,
        ["adat7/8"] = OutputPair.Adat78,
    };

    /// <summary>Parses an input: <c>an1</c>, <c>mic1</c>, <c>xlr1</c>, <c>in4</c>, <c>line4</c>, <c>as1</c>, <c>adat3</c>.</summary>
    public static bool TryParseInput(string text, out Input input)
    {
        if (_inputAliases.TryGetValue(text, out input))
        {
            return true;
        }

        return Enum.TryParse(text, ignoreCase: true, out input) && Enum.IsDefined(input) && !IsNumeric(text);
    }

    /// <summary>Parses a single output: <c>an1</c>, <c>ph3</c>, <c>as2</c>, <c>adat8</c>.</summary>
    public static bool TryParseOutput(string text, out Output output) =>
        Enum.TryParse(text, ignoreCase: true, out output) && Enum.IsDefined(output) && !IsNumeric(text);

    /// <summary>Parses an output pair (<c>phones</c>, <c>ph34</c>, <c>main</c>…) or a single output (<c>ph3</c>).</summary>
    public static bool TryParseOutputTarget(string text, out OutputTarget target)
    {
        if (_pairAliases.TryGetValue(text, out var pair))
        {
            target = OutputTarget.Pair(pair);
            return true;
        }

        if (TryParseOutput(text, out var output))
        {
            target = OutputTarget.Single(output);
            return true;
        }

        target = default;
        return false;
    }

    /// <summary>Parses a source: an input (<c>in4</c>, <c>mic1</c>) or a playback channel (<c>pcm-ph3</c>, <c>pcm:an1</c>).</summary>
    public static bool TryParseSource(string text, out Source source)
    {
        foreach (var prefix in new[] { "pcm-", "pcm:" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseOutput(text[prefix.Length..], out var playback))
                {
                    source = Source.FromPlayback(playback);
                    return true;
                }

                source = default;
                return false;
            }
        }

        if (TryParseInput(text, out var input))
        {
            source = Source.FromInput(input);
            return true;
        }

        source = default;
        return false;
    }

    // Enum.TryParse accepts "3" as a valid value; channel names are never plain numbers.
    private static bool IsNumeric(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);
}
