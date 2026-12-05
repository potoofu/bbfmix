using System.Text;
using System.Text.RegularExpressions;
using Bbfmix.Core.Babyface;
using Bbfmix.Core.Config;
using Tomlyn.Model;

namespace Bbfmix.Core.PipeWire;

/// <summary>
/// One Babyface input (or a stereo pair of inputs) fed into a virtual device in software.
/// Written as <c>in4</c> (mono, to both sides) or <c>as1/as2</c> (left/right).
/// </summary>
public readonly record struct InputFeed(Input Left, Input? Right = null)
{
    public bool IsStereo => Right is not null;

    public string Key => Right is { } right ? $"{Channels.Key(Left)}/{Channels.Key(right)}" : Channels.Key(Left);

    public string Label => Right is { } right ? $"{Channels.Label(Left)} + {Channels.Label(right)}" : Channels.Label(Left);

    public IEnumerable<Input> All => Right is { } right ? [Left, right] : [Left];

    public static bool TryParse(string text, out InputFeed feed)
    {
        feed = default;
        var parts = text.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2 || !Channels.TryParseInput(parts[0], out var left))
        {
            return false;
        }

        if (parts.Length == 1)
        {
            feed = new InputFeed(left);
            return true;
        }

        if (!Channels.TryParseInput(parts[1], out var right) || right == left)
        {
            return false;
        }

        feed = new InputFeed(left, right);
        return true;
    }
}

/// <summary>
/// A virtual output apps can play into ("Desktop"). Its sound goes to one or two Babyface playback
/// channels (<see cref="Playback"/>, left then right), where the hardware mixer routes it on.
/// <see cref="Inputs"/> are Babyface inputs mixed into it in software.
/// </summary>
public sealed record VirtualSink(
    string Name,
    string Description,
    IReadOnlyList<Output> Playback,
    IReadOnlyList<InputFeed> Inputs,
    bool IsDefault = false,
    string? CustomNodeName = null)
{
    public string NodeName => CustomNodeName ?? $"bbfmix.{Name}";
}

/// <summary>
/// A virtual input apps can record from ("Virtual Microphone"): a mix of Babyface inputs. It has
/// a mixer sink in front, which apps can also play into.
/// </summary>
public sealed record VirtualSource(
    string Name,
    string Description,
    IReadOnlyList<InputFeed> Inputs,
    bool IsDefault = false,
    string? CustomNodeName = null,
    string? CustomMixerNodeName = null)
{
    public string NodeName => CustomNodeName ?? $"bbfmix.{Name}";

    public string MixerNodeName => CustomMixerNodeName ?? $"{NodeName}.mixer";
}

/// <summary>
/// The <c>[pipewire]</c> part of config.toml: the virtual devices bbfmix creates. Turned into a
/// PipeWire config file by <see cref="PipeWireConfig"/>.
/// </summary>
public sealed partial record PipeWireProfile
{
    public IReadOnlyList<VirtualSink> Sinks { get; init; } = [];

    public IReadOnlyList<VirtualSource> Sources { get; init; } = [];

    public bool IsEmpty => Sinks.Count == 0 && Sources.Count == 0;

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,64}$")]
    private static partial Regex NodeNamePattern();

    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    public static bool IsValidNodeName(string name) => NodeNamePattern().IsMatch(name);

    /// <summary>Problems that make the profile unusable, or none.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var nodeNames = new HashSet<string>(StringComparer.Ordinal);

        void Name(string kind, string name)
        {
            if (!IsValidName(name))
            {
                problems.Add($"The {kind} name \"{name}\" is not valid: use a-z, 0-9, - and _ (up to 32).");
            }

            if (!names.Add(name))
            {
                problems.Add($"The name \"{name}\" is used twice.");
            }
        }

        void Node(string owner, string node)
        {
            if (!IsValidNodeName(node))
            {
                problems.Add($"\"{owner}\" has an invalid node name \"{node}\": use letters, digits, '.', '-' and '_'.");
            }

            if (!nodeNames.Add(node))
            {
                problems.Add($"The node name \"{node}\" is used twice.");
            }
        }

        void Feeds(string owner, IReadOnlyList<InputFeed> inputs)
        {
            foreach (var group in inputs.SelectMany(f => f.All).GroupBy(i => i).Where(g => g.Count() > 1))
            {
                problems.Add($"\"{owner}\" lists {Channels.Label(group.Key)} twice.");
            }
        }

        foreach (var sink in Sinks)
        {
            Name("sink", sink.Name);
            Node(sink.Name, sink.NodeName);
            if (sink.Playback.Count is < 1 or > 2)
            {
                problems.Add($"Sink \"{sink.Name}\" needs one or two playback channels (left, right).");
            }
            else if (sink.Playback.Count == 2 && sink.Playback[0] == sink.Playback[1])
            {
                problems.Add($"Sink \"{sink.Name}\" uses {Channels.Name(sink.Playback[0])} for both sides.");
            }

            Feeds(sink.Name, sink.Inputs);
        }

        foreach (var source in Sources)
        {
            Name("source", source.Name);
            Node(source.Name, source.NodeName);
            Node(source.Name, source.MixerNodeName);
            if (source.Inputs.Count == 0)
            {
                problems.Add($"Source \"{source.Name}\" has no inputs.");
            }

            Feeds(source.Name, source.Inputs);
        }

        if (Sinks.Count(s => s.IsDefault) > 1)
        {
            problems.Add("More than one sink is the default.");
        }

        if (Sources.Count(s => s.IsDefault) > 1)
        {
            problems.Add("More than one source is the default.");
        }

        return problems;
    }

    // TOML

    internal static PipeWireProfile Parse(TomlReader r, TomlTable? table)
    {
        if (table is null)
        {
            return new PipeWireProfile();
        }

        r.OnlyKeys(table, "[pipewire]", "sink", "source");
        var profile = new PipeWireProfile
        {
            Sinks = [.. r.TableArray(table, "sink", "[pipewire]").Select(t => ParseSink(r, t))],
            Sources = [.. r.TableArray(table, "source", "[pipewire]").Select(t => ParseSource(r, t))],
        };

        if (profile.Validate() is { Count: > 0 } problems)
        {
            throw r.Error($"has a problem in [pipewire]: {problems[0]}");
        }

        return profile;
    }

    private static VirtualSink ParseSink(TomlReader r, TomlTable t)
    {
        const string where = "a [[pipewire.sink]]";
        r.OnlyKeys(t, where, "name", "description", "playback", "inputs", "default", "node_name");
        var name = r.String(t, "name", where) ?? throw r.Error($"needs a name in {where}.");
        var at = $"[[pipewire.sink]] \"{name}\"";
        var playback = r.StringList(t, "playback", at).Select(key =>
            Channels.TryParseSource(key, out var source) && source.Kind == SourceKind.Playback
                ? source.AsPlayback
                : throw r.Error($"has \"{key}\" in playback of {at}: use playback channels such as pcm-an1 .. pcm-adat8."));
        return new VirtualSink(
            name,
            r.String(t, "description", at) ?? name,
            [.. playback],
            ParseFeeds(r, t, at),
            r.Bool(t, "default", at) ?? false,
            r.String(t, "node_name", at));
    }

    private static VirtualSource ParseSource(TomlReader r, TomlTable t)
    {
        const string where = "a [[pipewire.source]]";
        r.OnlyKeys(t, where, "name", "description", "inputs", "default", "node_name", "mixer_node_name");
        var name = r.String(t, "name", where) ?? throw r.Error($"needs a name in {where}.");
        var at = $"[[pipewire.source]] \"{name}\"";
        return new VirtualSource(
            name,
            r.String(t, "description", at) ?? name,
            ParseFeeds(r, t, at),
            r.Bool(t, "default", at) ?? false,
            r.String(t, "node_name", at),
            r.String(t, "mixer_node_name", at));
    }

    private static List<InputFeed> ParseFeeds(TomlReader r, TomlTable t, string at) =>
    [
        .. r.StringList(t, "inputs", at).Select(key => InputFeed.TryParse(key, out var feed)
            ? feed
            : throw r.Error($"has \"{key}\" in inputs of {at}: use inputs such as an1, in4 or a pair such as as1/as2.")),
    ];

    internal void AppendToml(StringBuilder text)
    {
        text.AppendLine("# Virtual devices for PipeWire. \"bbfmix pw generate\" turns them into");
        text.AppendLine("# ~/.config/pipewire/pipewire.conf.d/60-bbfmix.conf. Example:");
        text.AppendLine("#");
        text.AppendLine("# [[pipewire.sink]]                  # apps play into it");
        text.AppendLine("# name = \"desktop\"");
        text.AppendLine("# description = \"Desktop\"");
        text.AppendLine("# playback = [\"pcm-ph3\", \"pcm-ph4\"]  # Babyface playback channels, left and right");
        text.AppendLine("# inputs = [\"in4\"]                   # optional: inputs mixed in, e.g. in4 or as1/as2");
        text.AppendLine("# default = true");
        text.AppendLine("#");
        text.AppendLine("# [[pipewire.source]]                # apps record from it");
        text.AppendLine("# name = \"mic\"");
        text.AppendLine("# description = \"Virtual Microphone\"");
        text.AppendLine("# inputs = [\"an1\", \"in4\"]");
        text.AppendLine("#");
        text.AppendLine("# node_name (and mixer_node_name for sources) keep an existing PipeWire name.");

        foreach (var sink in Sinks)
        {
            text.AppendLine();
            text.AppendLine("[[pipewire.sink]]");
            text.AppendLine($"name = {TomlText.Quote(sink.Name)}");
            text.AppendLine($"description = {TomlText.Quote(sink.Description)}");
            text.AppendLine($"playback = {List(sink.Playback.Select(o => Source.FromPlayback(o).Key))}");
            if (sink.Inputs.Count > 0)
            {
                text.AppendLine($"inputs = {List(sink.Inputs.Select(f => f.Key))}");
            }

            if (sink.IsDefault)
            {
                text.AppendLine("default = true");
            }

            if (sink.CustomNodeName is { } node)
            {
                text.AppendLine($"node_name = {TomlText.Quote(node)}");
            }
        }

        foreach (var source in Sources)
        {
            text.AppendLine();
            text.AppendLine("[[pipewire.source]]");
            text.AppendLine($"name = {TomlText.Quote(source.Name)}");
            text.AppendLine($"description = {TomlText.Quote(source.Description)}");
            text.AppendLine($"inputs = {List(source.Inputs.Select(f => f.Key))}");
            if (source.IsDefault)
            {
                text.AppendLine("default = true");
            }

            if (source.CustomNodeName is { } node)
            {
                text.AppendLine($"node_name = {TomlText.Quote(node)}");
            }

            if (source.CustomMixerNodeName is { } mixer)
            {
                text.AppendLine($"mixer_node_name = {TomlText.Quote(mixer)}");
            }
        }

        static string List(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(TomlText.Quote)) + "]";
    }
}
