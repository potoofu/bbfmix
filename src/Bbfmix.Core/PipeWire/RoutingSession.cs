using System.Text.RegularExpressions;
using Bbfmix.Core.Babyface;
using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;

namespace Bbfmix.Core.PipeWire;

/// <summary>The running PipeWire, as the routing screen needs it. Faked in tests.</summary>
public interface IPipeWireHost
{
    /// <summary>The <c>pipewire.conf.d</c> folder.</summary>
    string ConfigDir { get; }

    /// <summary><c>pw-dump</c> output.</summary>
    string Dump();

    /// <summary>Restarts PipeWire so it loads its config again. Interrupts all audio briefly.</summary>
    void Restart();

    /// <summary>Makes a node the default sink or source (<c>wpctl set-default</c>); WirePlumber saves it.</summary>
    void SetDefault(int nodeId);

    /// <summary>Waits a little, while PipeWire starts up.</summary>
    void Pause();
}

public sealed class SystemPipeWireHost : IPipeWireHost
{
    public string ConfigDir => PipeWireSystem.ConfigDir;

    public string Dump() => PipeWireSystem.RunPwDump();

    public void Restart()
    {
        var result = SystemCommands.Run("systemctl", "--user", "restart", "pipewire", "pipewire-pulse", "wireplumber");
        if (!result.Ok)
        {
            throw new IOException($"Restarting PipeWire failed: {result.Error.Trim()}");
        }
    }

    public void SetDefault(int nodeId)
    {
        var result = SystemCommands.Run("wpctl", "set-default", nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!result.Ok)
        {
            throw new IOException($"wpctl set-default {nodeId} failed: {(result.Error + result.Output).Trim()}");
        }
    }

    public void Pause() => Thread.Sleep(500);
}

/// <summary>
/// Makes the profile's default sink and source the defaults in WirePlumber. Needed because
/// <c>priority.session</c> only counts until a user has picked a default: WirePlumber's saved
/// choice wins over it, and when the saved device is gone it falls back to an older saved one
/// rather than to the highest priority (seen on hardware, see hardware.md).
/// </summary>
public static class PipeWireDefaults
{
    /// <summary>How often to look for the nodes after a restart, <see cref="IPipeWireHost.Pause"/> apart.</summary>
    public const int Attempts = 20;

    /// <summary>
    /// Waits for the default devices' nodes (they appear a moment after a restart), then sets them.
    /// Returns a sentence for the user. Throws <see cref="IOException"/> when a node doesn't appear or
    /// wpctl fails.
    /// </summary>
    public static string Apply(IPipeWireHost host, PipeWireProfile profile)
    {
        var wanted = new List<(string NodeName, string Description, bool IsSink)>();
        if (profile.Sinks.FirstOrDefault(s => s.IsDefault) is { } sink)
        {
            wanted.Add((sink.NodeName, sink.Description, true));
        }

        if (profile.Sources.FirstOrDefault(s => s.IsDefault) is { } source)
        {
            wanted.Add((source.NodeName, source.Description, false));
        }

        if (wanted.Count == 0)
        {
            return "";
        }

        IReadOnlyDictionary<string, int> ids = new Dictionary<string, int>();
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            try
            {
                ids = PipeWireSystem.NodeIds(host.Dump());
            }
            catch (Exception ex) when (ex is PipeWireException or IOException or System.Text.Json.JsonException)
            {
                // PipeWire is still starting.
            }

            if (wanted.All(w => ids.ContainsKey(w.NodeName)))
            {
                break;
            }

            host.Pause();
        }

        var missing = wanted.Where(w => !ids.ContainsKey(w.NodeName)).Select(w => w.NodeName).ToList();
        if (missing.Count > 0)
        {
            throw new IOException($"{string.Join(" and ", missing)} did not show up in PipeWire, so the default was not set. Is the Babyface plugged in?");
        }

        foreach (var (nodeName, _, _) in wanted)
        {
            host.SetDefault(ids[nodeName]);
        }

        return string.Join(" ", wanted.Select(w => $"\"{w.Description}\" is the default {(w.IsSink ? "output" : "input")}."));
    }
}

/// <summary>One row of the routing screen: a sink or a source of the profile.</summary>
public readonly record struct RoutingItem(bool IsSink, int Index);

/// <summary>How the generated file on disk compares with the profile.</summary>
public enum GeneratedFileState
{
    /// <summary>The Babyface isn't in PipeWire, so the file can't be generated now.</summary>
    Unknown,
    Missing,
    UpToDate,
    Differs,

    /// <summary>A file of that name exists that bbfmix didn't write.</summary>
    Foreign,
}

/// <summary>
/// The state and actions behind the routing screen: an editable copy of config.toml's [pipewire]
/// profile, how each virtual device reaches the hardware mixer, and writing the generated file.
/// Edits stay in memory until <see cref="Write"/>.
/// </summary>
public sealed partial class RoutingSession(BabyfaceModel model, PanLaw panLaw, string configFile, IPipeWireHost host)
{
    private PipeWireProfile _saved = BbfmixConfig.Load(configFile).PipeWire;

    public PipeWireProfile Profile { get; private set; } = BbfmixConfig.Load(configFile).PipeWire;

    public bool IsChanged => ProfileText(Profile) != ProfileText(_saved);

    public string? Message { get; private set; }

    public bool MessageIsError { get; private set; }

    public void ClearMessage() => Message = null;

    // Rows and selection

    public IReadOnlyList<RoutingItem> Items =>
        [.. Profile.Sinks.Select((_, i) => new RoutingItem(true, i)), .. Profile.Sources.Select((_, i) => new RoutingItem(false, i))];

    private int _selected;

    public int Selected
    {
        get => Math.Clamp(_selected, 0, Math.Max(0, Items.Count - 1));
        set => _selected = Math.Clamp(value, 0, Math.Max(0, Items.Count - 1));
    }

    public RoutingItem? Current => Items.Count == 0 ? null : Items[Selected];

    public VirtualSink? CurrentSink => Current is { IsSink: true } item ? Profile.Sinks[item.Index] : null;

    public VirtualSource? CurrentSource => Current is { IsSink: false } item ? Profile.Sources[item.Index] : null;

    // PipeWire state

    public BabyfaceNodes? Nodes { get; private set; }

    /// <summary>Why <see cref="Nodes"/> is null.</summary>
    public string? NodesProblem { get; private set; }

    public IReadOnlySet<string> RunningNodes { get; private set; } = new HashSet<string>();

    public IReadOnlyList<(string File, string NodeName)> Conflicts { get; private set; } = [];

    public GeneratedFileState FileState { get; private set; }

    public string? Generated { get; private set; }

    public string FilePath => Path.Combine(host.ConfigDir, PipeWireConfig.FileName);

    /// <summary>Asks PipeWire again and compares the profile with the file on disk.</summary>
    public void Refresh()
    {
        try
        {
            var dump = host.Dump();
            RunningNodes = PipeWireSystem.RunningNodeNames(dump);
            Nodes = PipeWireSystem.FindBabyface(dump);
            NodesProblem = null;
        }
        catch (Exception ex) when (ex is PipeWireException or IOException or System.Text.Json.JsonException)
        {
            Nodes = null;
            NodesProblem = ex.Message;
        }

        Compare();
    }

    private void Compare()
    {
        Conflicts = PipeWireSystem.Conflicts(host.ConfigDir, PipeWireSystem.NodeNames(Profile));
        Generated = Nodes is null || Profile.Validate().Count > 0 ? null : PipeWireConfig.Generate(Profile, Nodes);
        var onDisk = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;
        FileState = onDisk is not null && !onDisk.StartsWith(PipeWireConfig.Header, StringComparison.Ordinal) ? GeneratedFileState.Foreign
            : Generated is null ? GeneratedFileState.Unknown
            : onDisk is null ? (Profile.IsEmpty ? GeneratedFileState.UpToDate : GeneratedFileState.Missing)
            : onDisk == Generated ? GeneratedFileState.UpToDate
            : GeneratedFileState.Differs;
    }

    /// <summary>What is wrong with the edited profile (for example a channel used twice); empty when it can be written.</summary>
    public IReadOnlyList<string> Problems => Profile.Validate();

    /// <summary>The device is in the running PipeWire (its node exists).</summary>
    public bool IsRunning(VirtualSink sink) => RunningNodes.Contains(sink.NodeName);

    public bool IsRunning(VirtualSource source) => RunningNodes.Contains(source.NodeName);

    // Chains

    /// <summary>
    /// Where a sink's sound goes in the hardware mixer, one line per playback channel: for example
    /// "PCM AN2 (AUX1) → Phones 0.0 dB L100", or "… → not routed in the mixer".
    /// </summary>
    public IReadOnlyList<string> MixerChain(VirtualSink sink) =>
    [
        .. sink.Playback.Select(output =>
        {
            var source = Source.FromPlayback(output);
            var mixes = Channels.AllPairs
                .Select(pair => (Pair: pair, Mix: model.GetMix(source, pair, panLaw)))
                .Where(m => !double.IsNegativeInfinity(m.Mix.LevelDb))
                .Select(m => $"{Short(m.Pair)} {Levels.FormatDb(m.Mix.LevelDb)} {Levels.FormatPan(m.Mix.Pan)}")
                .ToList();
            return $"{source.Label} ({PipeWireConfig.Aux(output)}) → " + (mixes.Count == 0 ? "not routed in the mixer" : string.Join(", ", mixes));
        }),
    ];

    private static string Short(OutputPair pair) => pair switch
    {
        OutputPair.Main => "Main",
        OutputPair.Phones => "Phones",
        OutputPair.Spdif => "S/PDIF",
        _ => Channels.Label(pair),
    };

    // Edits

    public void AddSink()
    {
        var used = Profile.Sinks.SelectMany(s => s.Playback).ToHashSet();
        var pair = Channels.AllPairs.Select(Channels.Outputs).FirstOrDefault(p => !used.Contains(p.Left) && !used.Contains(p.Right), Channels.Outputs(OutputPair.Main));
        var sink = new VirtualSink(UniqueName("output"), "New output", [pair.Left, pair.Right], []);
        Profile = Profile with { Sinks = [.. Profile.Sinks, sink] };
        _selected = Profile.Sinks.Count - 1;
        Changed($"Added sink \"{sink.Name}\" on {Source.FromPlayback(pair.Left).Label} + {Source.FromPlayback(pair.Right).Label}. Enter edits it.");
    }

    public void AddSource()
    {
        var source = new VirtualSource(UniqueName("input"), "New input", [new InputFeed(Input.AN1)]);
        Profile = Profile with { Sources = [.. Profile.Sources, source] };
        _selected = Items.Count - 1;
        Changed($"Added source \"{source.Name}\" with Mic 1. Enter edits it.");
    }

    public void RemoveCurrent()
    {
        switch (Current)
        {
            case { IsSink: true } s:
                var sink = Profile.Sinks[s.Index];
                Profile = Profile with { Sinks = [.. Profile.Sinks.Where((_, i) => i != s.Index)] };
                Changed($"Removed sink \"{sink.Name}\".");
                break;
            case { IsSink: false } s:
                var source = Profile.Sources[s.Index];
                Profile = Profile with { Sources = [.. Profile.Sources.Where((_, i) => i != s.Index)] };
                Changed($"Removed source \"{source.Name}\".");
                break;
        }
    }

    public void SetDescription(string description)
    {
        description = description.Trim();
        if (description.Length == 0)
        {
            Fail("The name can't be empty.");
            return;
        }

        Update(sink => sink with { Description = description }, source => source with { Description = description });
    }

    /// <summary>Makes the current device the default sink or source, or not.</summary>
    public void ToggleDefault()
    {
        if (CurrentSink is { } sink)
        {
            var makeDefault = !sink.IsDefault;
            Profile = Profile with { Sinks = [.. Profile.Sinks.Select(s => s with { IsDefault = makeDefault && s == sink })] };
            Changed(makeDefault ? $"\"{sink.Description}\" is the default output." : "No default output.");
        }
        else if (CurrentSource is { } source)
        {
            var makeDefault = !source.IsDefault;
            Profile = Profile with { Sources = [.. Profile.Sources.Select(s => s with { IsDefault = makeDefault && s == source })] };
            Changed(makeDefault ? $"\"{source.Description}\" is the default input." : "No default input.");
        }
    }

    /// <summary>
    /// Steps the current sink's left (<paramref name="side"/> 0) or right (1) playback channel through
    /// PCM AN1 .. PCM ADAT8; the right side also has "none", which makes the sink mono.
    /// </summary>
    public void CyclePlayback(int side, int direction)
    {
        if (CurrentSink is not { } sink)
        {
            return;
        }

        var outputs = Channels.AllOutputs;
        if (side == 0)
        {
            var next = outputs[(outputs.ToList().IndexOf(sink.Playback[0]) + direction + outputs.Count) % outputs.Count];
            Update(s => s with { Playback = [next, .. s.Playback.Skip(1)] }, null);
            return;
        }

        // Right side: none, AN1 .. ADAT8
        var choices = new List<Output?> { null };
        choices.AddRange(outputs.Select(o => (Output?)o));
        var current = sink.Playback.Count > 1 ? sink.Playback[1] : (Output?)null;
        var right = choices[(choices.IndexOf(current) + direction + choices.Count) % choices.Count];
        Update(s => s with { Playback = right is { } r ? [s.Playback[0], r] : [s.Playback[0]] }, null);
    }

    /// <summary>Adds or removes an input feed of the current device.</summary>
    public void ToggleInput(InputFeed feed)
    {
        static IReadOnlyList<InputFeed> Toggle(IReadOnlyList<InputFeed> inputs, InputFeed feed) =>
            inputs.Contains(feed)
                ? [.. inputs.Where(f => f != feed)]
                : [.. inputs.Where(f => !f.All.Intersect(feed.All).Any()), feed]; // a mono input replaces a pair that has it, and back

        Update(sink => sink with { Inputs = Toggle(sink.Inputs, feed) }, source => source with { Inputs = Toggle(source.Inputs, feed) });
    }

    /// <summary>Throws the edits away: back to config.toml.</summary>
    public void Revert()
    {
        Profile = _saved;
        Changed("Back to the profile in config.toml.");
    }

    private void Update(Func<VirtualSink, VirtualSink> sinkChange, Func<VirtualSource, VirtualSource>? sourceChange)
    {
        switch (Current)
        {
            case { IsSink: true } s:
                Profile = Profile with { Sinks = [.. Profile.Sinks.Select((x, i) => i == s.Index ? sinkChange(x) : x)] };
                break;
            case { IsSink: false } s when sourceChange is not null:
                Profile = Profile with { Sources = [.. Profile.Sources.Select((x, i) => i == s.Index ? sourceChange(x) : x)] };
                break;
            default:
                return;
        }

        Changed(null);
    }

    private string UniqueName(string stem)
    {
        var names = Profile.Sinks.Select(s => s.Name).Concat(Profile.Sources.Select(s => s.Name)).ToHashSet();
        for (var i = 1; ; i++)
        {
            var name = i == 1 ? stem : $"{stem}-{i}";
            if (!names.Contains(name))
            {
                return name;
            }
        }
    }

    private void Changed(string? message)
    {
        Compare();
        if (message is not null)
        {
            Say(message);
        }
    }

    // Writing

    /// <summary>
    /// Saves the profile in config.toml and writes the generated file. Refuses when the profile has a
    /// problem, the Babyface isn't in PipeWire, or another file creates the same node names.
    /// Returns true when PipeWire needs a restart to use it.
    /// </summary>
    public bool Write()
    {
        if (Profile.Validate() is { Count: > 0 } problems)
        {
            Fail(problems[0]);
            return false;
        }

        Refresh();
        if (FileState == GeneratedFileState.Foreign)
        {
            Fail($"{FilePath} was not written by bbfmix. Move it away first.");
            return false;
        }

        if (Conflicts.Count > 0)
        {
            Fail($"{Conflicts[0].File} also creates {Conflicts[0].NodeName}: move the old files out of pipewire.conf.d first.");
            return false;
        }

        if (Nodes is null)
        {
            Fail($"Can't generate the file: {NodesProblem}");
            return false;
        }

        try
        {
            var config = BbfmixConfig.Load(configFile) with { PipeWire = Profile };
            config.Save(configFile);
            _saved = Profile;
            if (FileState == GeneratedFileState.UpToDate)
            {
                Say("Saved. The PipeWire file was already up to date.");
                return false;
            }

            if (Profile.IsEmpty)
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }
            }
            else
            {
                BbfmixPaths.WriteAtomically(FilePath, Generated!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ConfigException)
        {
            Fail(ex.Message);
            return false;
        }

        Compare();
        Say($"Saved and wrote {PipeWireConfig.FileName}. PipeWire uses it after a restart.");
        return true;
    }

    public void RestartPipeWire()
    {
        try
        {
            host.Restart();
        }
        catch (IOException ex)
        {
            Fail(ex.Message);
            return;
        }

        try
        {
            Say(("PipeWire restarted. " + PipeWireDefaults.Apply(host, _saved)).Trim());
        }
        catch (IOException ex)
        {
            Fail("PipeWire restarted, but: " + ex.Message);
        }

        Refresh();
    }

    private static string ProfileText(PipeWireProfile profile)
    {
        var text = new System.Text.StringBuilder();
        profile.AppendToml(text);
        return text.ToString();
    }

    private void Say(string message)
    {
        Message = message;
        MessageIsError = false;
    }

    private void Fail(string message)
    {
        Message = message;
        MessageIsError = true;
    }
}

/// <summary>
/// For <c>--fake</c>: a Babyface that is always in PipeWire, a config folder in bbfmix's state
/// folder instead of the real one, and a restart that does nothing.
/// </summary>
public sealed partial class FakePipeWireHost(string configDir) : IPipeWireHost
{
    public string ConfigDir { get; } = configDir;

    /// <summary>The fake Babyface, plus the nodes the generated file creates, as if PipeWire had loaded it.</summary>
    public string Dump()
    {
        var names = new List<string>
        {
            "alsa_output.usb-RME_Babyface_Pro_fake-00.pro-output-0",
            "alsa_input.usb-RME_Babyface_Pro_fake-00.pro-input-0",
        };
        var file = Path.Combine(ConfigDir, PipeWireConfig.FileName);
        if (File.Exists(file))
        {
            names.AddRange(FakeNodeName().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value));
        }

        return "[" + string.Join(",", names.Select((n, i) =>
            $$"""{"id": {{i + 1}}, "type": "PipeWire:Interface:Node", "info": {"props": {"node.name": "{{n}}"} } }""")) + "]";
    }

    public void Restart()
    {
    }

    public void SetDefault(int nodeId)
    {
    }

    public void Pause()
    {
    }

    [GeneratedRegex(@"node\.name\s*=\s*""([^""]+)""")]
    private static partial Regex FakeNodeName();
}
