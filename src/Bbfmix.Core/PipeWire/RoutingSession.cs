using System.Text.RegularExpressions;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.PipeWire;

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

    /// <summary>
    /// The file targets other Babyface nodes than the ones in PipeWire: the unit is in the other USB
    /// mode (or it is another unit). Its devices wait for those nodes, so they are silent.
    /// </summary>
    OtherNodes,

    /// <summary>A file of that name exists that bbfmix didn't write.</summary>
    Foreign,
}

/// <summary>
/// The state and actions behind the routing screen: an editable copy of config.toml's [pipewire]
/// profile, how each virtual device reaches the hardware mixer, and writing the generated file.
/// Edits stay in memory until <see cref="Write"/>.
/// </summary>
public sealed partial class RoutingSession(IMixerDevice model, PanLaw panLaw, string configFile, IPipeWireHost host)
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

    /// <summary>What of PipeWire is there: which features can work.</summary>
    public PipeWireSetup Setup { get; private set; } = new("Not checked yet.", null, [], false, false);

    /// <summary>Why <see cref="Nodes"/> is null.</summary>
    public string? NodesProblem { get; private set; }

    public IReadOnlySet<string> RunningNodes { get; private set; } = new HashSet<string>();

    /// <summary>The Babyface's playback ports as PipeWire names them, by channel; empty when it isn't there.</summary>
    private IReadOnlyDictionary<string, string> _playbackPorts = new Dictionary<string, string>();

    public IReadOnlyList<(string File, string NodeName)> Conflicts { get; private set; } = [];

    public GeneratedFileState FileState { get; private set; }

    public string? Generated { get; private set; }

    /// <summary>The Babyface nodes the file on disk targets; null when there is no generated file.</summary>
    public BabyfaceNodes? FileNodes { get; private set; }

    public string FilePath => Path.Combine(host.ConfigDir, PipeWireConfig.FileName);

    /// <summary>Asks PipeWire again and compares the profile with the file on disk.</summary>
    public void Refresh()
    {
        string? dump = null;
        try
        {
            dump = host.Dump();
            RunningNodes = PipeWireSystem.RunningNodeNames(dump);
            Nodes = PipeWireSystem.FindBabyface(dump);
            _playbackPorts = PipeWireSystem.InputPortNames(dump, Nodes.Playback);
            NodesProblem = null;
        }
        catch (Exception ex) when (ex is PipeWireException or IOException or System.Text.Json.JsonException)
        {
            Nodes = null;
            _playbackPorts = new Dictionary<string, string>();
            NodesProblem = ex.Message;
        }

        Setup = PipeWireSetup.Detect(host, dump);

        Compare();
    }

    private void Compare()
    {
        Conflicts = PipeWireSystem.Conflicts(host.ConfigDir, PipeWireSystem.NodeNames(Profile));
        Generated = Nodes is null || Profile.Validate().Count > 0 ? null : PipeWireConfig.Generate(Profile, Nodes);
        var onDisk = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;
        FileNodes = onDisk is null ? null : PipeWireConfig.TargetsOf(onDisk);
        FileState = onDisk is not null && !onDisk.StartsWith(PipeWireConfig.Header, StringComparison.Ordinal) ? GeneratedFileState.Foreign
            : Generated is null ? GeneratedFileState.Unknown
            : onDisk is null ? (Profile.IsEmpty ? GeneratedFileState.UpToDate : GeneratedFileState.Missing)
            : onDisk == Generated ? GeneratedFileState.UpToDate
            : FileNodes is not null && FileNodes != Nodes ? GeneratedFileState.OtherNodes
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
    /// "PCM AN2 (playback_AUX1) → Phones 0.0 dB L100", or "… → not routed in the mixer". The port is
    /// named as in PipeWire; without the Babyface there, only the channel (AUX1) is known.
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
            return $"{source.Label} ({_playbackPorts.GetValueOrDefault(PipeWireConfig.Aux(output), PipeWireConfig.Aux(output))}) → " + (mixes.Count == 0 ? "not routed in the mixer" : string.Join(", ", mixes));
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
                    Log.Info($"Deleted {FilePath}");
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
        Say(Setup.CanRestart
            ? $"Saved and wrote {PipeWireConfig.FileName}. PipeWire uses it after a restart."
            : $"Saved and wrote {PipeWireConfig.FileName}. Restart PipeWire the way your system does, then press D to set the defaults.");
        return true;
    }

    /// <summary>
    /// Restarts the PipeWire services that run (so the written file is loaded), then sets the
    /// defaults. Refuses without systemd, with what to do instead.
    /// </summary>
    public void RestartPipeWire()
    {
        if (Setup.RestartProblem is { } problem)
        {
            Fail(problem);
            return;
        }

        try
        {
            host.Restart(Setup.Services);
        }
        catch (IOException ex)
        {
            Fail(ex.Message);
            return;
        }

        // Without this, the refresh below can come before WirePlumber has added the Babyface
        // and report it missing. If it doesn't come, the refresh says so.
        PipeWireDefaults.WaitForBabyface(host);

        if (!Setup.CanSetDefaults)
        {
            Say("PipeWire restarted.");
        }
        else
        {
            try
            {
                Say(("PipeWire restarted. " + PipeWireDefaults.Apply(host, _saved)).Trim());
            }
            catch (IOException ex)
            {
                Fail("PipeWire restarted, but: " + ex.Message);
            }
        }

        Refresh();
    }

    /// <summary>Makes the written profile's default devices the defaults now (after restarting PipeWire some other way).</summary>
    public void SetDefaults()
    {
        if (Setup.DevicesProblem is { } problem)
        {
            Fail(problem);
            return;
        }

        try
        {
            var said = PipeWireDefaults.Apply(host, _saved);
            Say(said.Length > 0 ? said : "The profile has no default output or input (d marks one).");
        }
        catch (IOException ex)
        {
            Fail(ex.Message);
        }
    }

    private static string ProfileText(PipeWireProfile profile)
    {
        var text = new System.Text.StringBuilder();
        profile.AppendToml(text);
        return text.ToString();
    }

    private void Say(string message)
    {
        Log.Debug("routing: " + message);
        Message = message;
        MessageIsError = false;
    }

    private void Fail(string message)
    {
        Log.Warning("routing: " + message);
        Message = message;
        MessageIsError = true;
    }
}
