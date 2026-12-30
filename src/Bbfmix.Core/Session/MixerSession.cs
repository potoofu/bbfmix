using Bbfmix.Core.Devices;
using Bbfmix.Core.Config;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Session;

/// <summary>One row of the mixer screen: a source in the current mix, or the output pair's level.</summary>
public readonly record struct MixerRow(Source? Source)
{
    public static MixerRow OutputLevel { get; } = new(null);

    public bool IsOutputLevel => Source is null;
}

/// <summary>What a <see cref="MixerSession"/> needs besides the mixer.</summary>
public sealed record SessionOptions
{
    public required PanLaw PanLaw { get; init; }

    public required PresetStore Presets { get; init; }

    /// <summary>Where the sync marker lives (see <see cref="SyncMarker"/>).</summary>
    public required string SyncFile { get; init; }

    /// <summary>config.toml, for hidden channels and the active preset. Null: settings are not saved.</summary>
    public string? ConfigFile { get; init; }

    public BbfmixConfig Config { get; init; } = new();

    /// <summary>A simulated mixer: applying a preset doesn't change the active preset in config.toml.</summary>
    public bool IsFake { get; init; }

    /// <summary>Allow levels above 0 dB.</summary>
    public bool AllowBoost { get; init; }
}

/// <summary>
/// The state and actions behind the interactive mixer, with no UI code: which mix is shown, which
/// row is selected, stepping levels and pans, mute and solo, input settings, hidden channels and
/// presets. Every action reports problems in <see cref="Message"/> instead of throwing.
/// <see cref="Changed"/> fires, possibly on another thread, when the mixer changes underneath.
/// </summary>
public sealed class MixerSession : IDisposable
{
    /// <summary>An output level that was unknown (front-panel knob) starts here when first changed.</summary>
    public const double UnknownOutputStartDb = -40;

    public const double LevelStep = 1;
    public const double LevelBigStep = 6;
    public const double PanStep = 10;

    /// <summary>The level a source gets when added to a mix with <see cref="AddSource"/>.</summary>
    public const double AddLevelDb = -20;

    private readonly SessionOptions _options;
    private readonly Dictionary<(OutputPair, Source), Mix> _muted = [];
    private readonly Dictionary<(OutputPair, Source), Mix> _written = [];
    private readonly Dictionary<(OutputPair, Source), Mix> _removed = [];
    private readonly Dictionary<OutputPair, (Source Source, Dictionary<Source, Mix> Others)> _solo = [];
    private BbfmixConfig _config;
    private OutputPair _pair;
    private MixerRow _current = MixerRow.OutputLevel;
    private volatile bool _stale = true;
    private bool _dirty;
    private int _brokenCount;
    private SyncStatus _status;
    private Preset? _activePresetValue;

    public MixerSession(IMixerDevice model, SessionOptions options)
    {
        Model = model;
        _options = options;
        _config = options.Config;
        _status = LoadStatus(out var marker);
        ActivePreset = marker is not null && _status.State == SyncState.Known ? marker.Preset : _config.ActivePresetFor(Model.Mode);
        LoadActivePreset();
        _pair = VisiblePairs.FirstOrDefault(OutputPair.Main);
        _current = Rows[0];
        Model.Backend.ControlChanged += OnControlChanged;
    }

    public IMixerDevice Model { get; }

    public PanLaw PanLaw => _options.PanLaw;

    /// <summary>The loudest level the session will set: 0 dB, or +6 dB with boost allowed.</summary>
    public double MaxDb => _options.AllowBoost ? Levels.MaxDb : 0;

    /// <summary>Fires when a control changes, also from outside bbfmix. May fire on any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The last action's result or problem, for the status line.</summary>
    public string? Message { get; private set; }

    public bool MessageIsError { get; private set; }

    public void ClearMessage() => Message = null;

    public void Dispose() => Model.Backend.ControlChanged -= OnControlChanged;

    private void OnControlChanged(object? sender, ControlChangedEventArgs e)
    {
        _stale = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Layout

    public IReadOnlyList<OutputPair> VisiblePairs =>
        [.. Channels.AllPairs.Where(p => ShowHidden || !IsHidden(Channels.Key(p)))];

    public OutputPair Pair
    {
        get => _pair;
        set
        {
            _pair = value;

            // Keep the same source selected if it is in the new mix; an off source isn't carried over.
            if (_current.Source is { } source && !IsInMix(source))
            {
                _current = MixerRow.OutputLevel; // first, so Rows no longer lists the old source
                _current = Rows[0];
            }
        }
    }

    /// <summary>Also show channels hidden in config.toml (in <see cref="ShowAll"/> and <see cref="OffSources"/>).</summary>
    public bool ShowHidden { get; private set; }

    public void ToggleShowHidden()
    {
        ShowHidden = !ShowHidden;
        Say(ShowHidden ? "Showing hidden channels (marked ~). Press h on a row to hide or unhide it." : "Hidden channels are hidden again.");
    }

    /// <summary>List every source in every mix, not just the ones routed to it.</summary>
    public bool ShowAll { get; private set; }

    public void ToggleShowAll()
    {
        ShowAll = !ShowAll;
        Say(ShowAll ? "Showing every source, also those that are off in this mix." : "Showing only the sources routed to this mix.");
    }

    public bool IsHidden(Source source) => IsHidden(source.Key);

    private bool IsHidden(string key) => _config.Hidden.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The source is part of the current mix: on, or turned off by this session's mute or solo
    /// (so it can be brought back).
    /// </summary>
    public bool IsInMix(Source source) =>
        !double.IsNegativeInfinity(MixOf(source).LevelDb)
        || _muted.ContainsKey((_pair, source))
        || (_solo.TryGetValue(_pair, out var solo) && solo.Others.ContainsKey(source));

    /// <summary>
    /// The rows of the current mix: the sources in it (inputs first, then playback channels), then
    /// the output level. With <see cref="ShowAll"/>, every source that isn't hidden. The selected
    /// source stays listed until another row is selected, so turning it off doesn't make it vanish.
    /// </summary>
    public IReadOnlyList<MixerRow> Rows =>
    [
        .. Model.Sources
            .Where(s => s == _current.Source || IsInMix(s) || (ShowAll && (ShowHidden || !IsHidden(s))))
            .Select(s => new MixerRow(s)),
        MixerRow.OutputLevel,
    ];

    /// <summary>Sources not in the current mix, for adding one.</summary>
    public IReadOnlyList<Source> OffSources =>
        [.. Model.Sources.Where(s => !IsInMix(s) && (ShowHidden || !IsHidden(s)))];

    public int Selected
    {
        get
        {
            var rows = Rows;
            var index = rows.ToList().IndexOf(_current);
            return index >= 0 ? index : 0;
        }
        set
        {
            var rows = Rows;
            _current = rows[Math.Clamp(value, 0, rows.Count - 1)];
        }
    }

    public MixerRow CurrentRow => _current;

    /// <summary>Selects a source, also one that is off in this mix (it is listed while selected).</summary>
    public void Select(Source source) => _current = new MixerRow(source);

    /// <summary>Routes a source into the current mix at <see cref="AddLevelDb"/>, centred, and selects it.</summary>
    public void AddSource(Source source)
    {
        _current = new MixerRow(source);
        if (IsInMix(source))
        {
            Say($"{source.Label} is already in this mix.");
            return;
        }

        if (_removed.Remove((_pair, source), out var before) && SetMix(source, before with { LevelDb = Math.Min(before.LevelDb, MaxDb) }))
        {
            Say($"Added {source.Label} back at {Levels.FormatDb(MixOf(source).LevelDb)}, {Levels.FormatPan(MixOf(source).Pan)}.");
            return;
        }

        if (SetMix(source, new Mix(Math.Min(AddLevelDb, MaxDb), MixOf(source).Pan)))
        {
            Say($"Added {source.Label} at {Levels.FormatDb(AddLevelDb)}. x removes it again.");
        }
    }

    /// <summary>
    /// Takes the selected source out of the current mix (turns it off) and selects the next row.
    /// Its level and pan are remembered: adding it again with + brings them back.
    /// </summary>
    public void RemoveSource()
    {
        if (CurrentRow.Source is not { } source)
        {
            Fail("The output level can't be removed.");
            return;
        }

        if (SoloedSource == source)
        {
            Fail($"{source.Label} is soloed. End the solo (s) first.");
            return;
        }

        if (!IsInMix(source))
        {
            Fail($"{source.Label} is not in this mix.");
            return;
        }

        var mix = MixOf(source);
        var remembered = _muted.TryGetValue((_pair, source), out var muted) ? muted
            : _solo.TryGetValue(_pair, out var solo) && solo.Others.TryGetValue(source, out var soloed) ? soloed
            : mix;
        if (!double.IsNegativeInfinity(mix.LevelDb) && !Try(() => WriteMix(source, _pair, mix with { LevelDb = double.NegativeInfinity })))
        {
            return;
        }

        _muted.Remove((_pair, source));
        if (_solo.TryGetValue(_pair, out var current))
        {
            current.Others.Remove(source); // ending the solo must not bring it back
        }

        _removed[(_pair, source)] = remembered;
        var index = Selected;
        _current = MixerRow.OutputLevel;
        var rows = Rows;
        _current = rows[Math.Min(index, rows.Count - 1)];
        Say($"Removed {source.Label} from {Channels.Label(_pair)}. + adds it back at {Levels.FormatDb(remembered.LevelDb)}.");
    }

    /// <summary>Hides the selected source (or shows it again) in every mix, and saves that in config.toml.</summary>
    public void ToggleHidden()
    {
        if (CurrentRow.Source is not { } source)
        {
            Fail("The output level can't be hidden.");
            return;
        }

        var hidden = IsHidden(source);
        var changed = TryUpdateConfig(config => config with
        {
            Hidden = hidden
                ? [.. config.Hidden.Where(k => !string.Equals(k, source.Key, StringComparison.OrdinalIgnoreCase))]
                : [.. config.Hidden.Where(k => !string.Equals(k, source.Key, StringComparison.OrdinalIgnoreCase)), source.Key],
        });

        if (!changed)
        {
            return;
        }

        Say(hidden
            ? $"{source.Label} is shown again."
            : $"{source.Label} is hidden: it is left out of the add list and the full list. Press H to show hidden channels.");
    }

    // Levels and pan

    /// <summary>
    /// Level and pan of a source in the current mix. Near the bottom of the scale the raw values are
    /// coarse (−60 dB is raw 22 per side), so reading them back gives a slightly different level and a
    /// pan with only a few possible positions. While a route still holds what this session last wrote
    /// to it, that exact level and pan are returned instead, so steps always move on and a source turned
    /// off keeps its pan.
    /// </summary>
    public Mix MixOf(Source source) => MixOf(source, _pair);

    private Mix MixOf(Source source, OutputPair pair)
    {
        return _written.TryGetValue((pair, source), out var written) && Model.Holds(source, pair, written, PanLaw)
            ? written
            : Model.GetMix(source, pair, PanLaw);
    }

    /// <summary>Writes a mix and remembers it exactly (see <see cref="MixOf(Source)"/>).</summary>
    private void WriteMix(Source source, OutputPair pair, Mix mix)
    {
        Model.SetMix(source, pair, mix, PanLaw);
        _written[(pair, source)] = mix;
    }

    /// <summary>Level of the current pair's outputs; null where unknown (not set since plug-in).</summary>
    public (double? Left, double? Right) OutputLevel
    {
        get
        {
            var (left, right) = Channels.Outputs(_pair);
            return (Known(left), Known(right));

            double? Known(Output output) => Model.IsOutputLevelUnknown(output) ? null : Model.GetOutputLevelDb(output);
        }
    }

    public void ChangeLevel(double step)
    {
        var row = CurrentRow;

        if (row.IsOutputLevel)
        {
            var (left, right) = OutputLevel;
            if (left is null && right is null)
            {
                SetOutputLevel(UnknownOutputStartDb);
                Say($"The output level was unknown (it follows the front-panel knob). Set to {Levels.FormatDb(UnknownOutputStartDb)}.");
                return;
            }

            var current = Math.Max(left ?? double.NegativeInfinity, right ?? double.NegativeInfinity);
            var next = Levels.StepDb(current, step, MaxDb);
            if (next != current)
            {
                SetOutputLevel(next);
            }
            else
            {
                SayLimit(step);
            }

            return;
        }

        var source = row.Source!.Value;
        var mix = MixOf(source);
        var db = Levels.StepDb(mix.LevelDb, step, MaxDb);
        if (db == mix.LevelDb)
        {
            SayLimit(step);
            return;
        }

        SetMix(source, mix with { LevelDb = db });
    }

    private void SayLimit(double step)
    {
        if (step > 0)
        {
            Say(_options.AllowBoost ? "Already at the maximum, +6 dB." : "Already at 0 dB. Start with --allow-boost to go up to +6 dB.");
        }
    }

    /// <summary>Sets the selected row's level (mouse click on a bar). Capped at <see cref="MaxDb"/>.</summary>
    public void SetLevel(double db)
    {
        var row = CurrentRow;

        db = Math.Min(db, MaxDb);
        if (row.IsOutputLevel)
        {
            SetOutputLevel(db);
        }
        else
        {
            var source = row.Source!.Value;
            SetMix(source, MixOf(source) with { LevelDb = db });
        }
    }

    public void ChangePan(double step)
    {
        if (CurrentRow.Source is not { } source)
        {
            Fail("The output level has no pan.");
            return;
        }

        var mix = MixOf(source);
        if (double.IsNegativeInfinity(mix.LevelDb))
        {
            Fail("This source is off. Raise its level first.");
            return;
        }

        var pan = Levels.StepPan(mix.Pan, step);
        if (Math.Abs(pan - mix.Pan) > 0.05)
        {
            SetMix(source, mix with { Pan = pan });
        }
    }

    public void SetPan(double pan)
    {
        if (CurrentRow.Source is not { } source)
        {
            return;
        }

        var mix = MixOf(source);
        if (double.IsNegativeInfinity(mix.LevelDb))
        {
            Fail("This source is off. Raise its level first.");
            return;
        }

        SetMix(source, mix with { Pan = Math.Clamp(Math.Round(pan), Levels.PanMin, Levels.PanMax) });
    }

    private bool SetMix(Source source, Mix mix)
    {
        if (!Try(() => WriteMix(source, _pair, mix)))
        {
            return false;
        }

        _muted.Remove((_pair, source));
        _removed.Remove((_pair, source));
        return true;
    }

    private void SetOutputLevel(double db)
    {
        var (left, right) = Channels.Outputs(_pair);
        Try(() =>
        {
            Model.SetOutputLevelDb(left, db);
            Model.SetOutputLevelDb(right, db);
        });
    }

    // Mute and solo

    /// <summary>Muted by this session: off now, with the level to go back to remembered.</summary>
    public bool IsMuted(Source source) => _muted.ContainsKey((_pair, source)) && double.IsNegativeInfinity(MixOf(source).LevelDb);

    public Source? SoloedSource => _solo.TryGetValue(_pair, out var solo) ? solo.Source : null;

    public void ToggleMute()
    {
        if (CurrentRow.Source is not { } source)
        {
            Fail("Only sources can be muted.");
            return;
        }

        var mix = MixOf(source);
        if (!double.IsNegativeInfinity(mix.LevelDb))
        {
            if (Try(() => WriteMix(source, _pair, mix with { LevelDb = double.NegativeInfinity })))
            {
                _muted[(_pair, source)] = mix;
            }

            return;
        }

        if (_muted.TryGetValue((_pair, source), out var before))
        {
            SetMix(source, before);
            return;
        }

        Fail("This source is off. Raise its level with → to route it.");
    }

    /// <summary>
    /// Solo: turns off every other source in this mix, remembering their levels. Pressing it again
    /// brings them back (those still off; a source changed meanwhile keeps its new level).
    /// </summary>
    public void ToggleSolo()
    {
        if (_solo.Remove(_pair, out var solo))
        {
            foreach (var (other, mix) in solo.Others)
            {
                if (double.IsNegativeInfinity(MixOf(other).LevelDb))
                {
                    Try(() => WriteMix(other, _pair, mix));
                }
            }

            if (CurrentRow.Source is not { } next || next == solo.Source)
            {
                Say("Solo off.");
                return;
            }
        }

        if (CurrentRow.Source is not { } source)
        {
            Fail("Only sources can be soloed.");
            return;
        }

        var others = new Dictionary<Source, Mix>();
        foreach (var other in Model.Sources.Where(s => s != source))
        {
            var mix = MixOf(other);
            if (!double.IsNegativeInfinity(mix.LevelDb)
                && Try(() => WriteMix(other, _pair, mix with { LevelDb = double.NegativeInfinity })))
            {
                others[other] = mix;
            }
        }

        _solo[_pair] = (source, others);
        Say($"Solo {source.Label}: {others.Count} other source{(others.Count == 1 ? "" : "s")} off until you press s again.");
    }

    /// <summary>Ends every solo, bringing the other sources back. Call before quitting: a solo is temporary.</summary>
    /// <summary>
    /// The Babyface was unplugged and is back: it lost its mixer, and the hotplug service has
    /// probably applied the active preset. Solos and removed sources remembered from before no
    /// longer match it, so they are forgotten, not written back.
    /// </summary>
    public void Replugged()
    {
        _solo.Clear();
        _removed.Clear();
        Say("The Babyface is back.");
    }

    public void EndSolos()
    {
        var current = _pair;
        foreach (var pair in _solo.Keys.ToList())
        {
            _pair = pair;
            var (_, others) = _solo[pair];
            _solo.Remove(pair);
            foreach (var (other, mix) in others)
            {
                if (double.IsNegativeInfinity(MixOf(other).LevelDb))
                {
                    Try(() => WriteMix(other, pair, mix));
                }
            }
        }

        _pair = current;
    }

    // Input settings

    /// <summary>The selected input when it has settings (AN1, AN2, IN3, IN4).</summary>
    public Input? SelectedInput =>
        CurrentRow.Source is { Kind: SourceKind.Input } source && Channels.HasGain(source.AsInput)
            ? source.AsInput
            : null;

    /// <summary>
    /// The input's gain, or null when the kernel reports 0: that almost always means "not set since
    /// plug-in", with the real gain set on the front panel.
    /// </summary>
    public double? GainOf(Input input) => Model.GetGainDb(input) is var db && db > 0 ? db : null;

    public void ChangeGain(int direction)
    {
        if (SelectedInput is not { } input)
        {
            Fail("Select Mic 1, Mic 2, Line 3 or Line 4 to change a gain.");
            return;
        }

        var step = Channels.IsMic(input) ? 1 : 0.5;
        var max = Channels.IsMic(input) ? Levels.MicGainMax : Levels.LineGainMax / 2.0;
        var current = Model.GetGainDb(input);
        var next = Math.Clamp(current + direction * step, 0, max);
        if (next != current)
        {
            Try(() => Model.SetGainDb(input, next));
        }
    }

    public void TogglePhantom()
    {
        if (SelectedInput is not { } input || !Channels.IsMic(input))
        {
            Fail("48V is only on Mic 1 and Mic 2.");
            return;
        }

        var on = !Model.GetPhantom(input);
        if (Try(() => Model.SetPhantom(input, on)))
        {
            Say($"48V {(on ? "on" : "off")} for {Channels.Label(input)}.");
        }
    }

    public void TogglePad()
    {
        if (SelectedInput is not { } input || !Channels.IsMic(input))
        {
            Fail("PAD is only on Mic 1 and Mic 2.");
            return;
        }

        var on = !Model.GetPad(input);
        Try(() => Model.SetPad(input, on));
    }

    public void ToggleSensitivity()
    {
        if (SelectedInput is not { } input || !Channels.IsLine(input))
        {
            Fail("Sensitivity is only on Line 3 and Line 4.");
            return;
        }

        var next = Model.GetSensitivity(input) == LineSensitivity.Plus4dBu ? LineSensitivity.Minus10dBV : LineSensitivity.Plus4dBu;
        Try(() => Model.SetSensitivity(input, next));
    }

    // State and presets

    /// <summary>The preset the mixer is compared with: the one last applied, else config.toml's active preset.</summary>
    public string? ActivePreset { get; private set; }

    public SyncStatus Status
    {
        get
        {
            Refresh();
            return _status;
        }
    }

    /// <summary>The mixer differs audibly from <see cref="ActivePreset"/>.</summary>
    public bool IsDirty
    {
        get
        {
            Refresh();
            return _dirty;
        }
    }

    /// <summary>Routes the kernel would send to the wrong address (see <see cref="IMixerDevice.IsRouteBroken"/>).</summary>
    public int BrokenRouteCount
    {
        get
        {
            Refresh();
            return _brokenCount;
        }
    }

    public IReadOnlyList<string> PresetNames() => _options.Presets.List();

    public void ApplyPreset(string name)
    {
        Preset preset;
        try
        {
            preset = _options.Presets.Load(name);
        }
        catch (Exception ex) when (ex is ConfigException or IOException)
        {
            Fail(ex.Message);
            return;
        }

        var fit = PresetModes.For(preset, Model);
        if (!fit.IsExact)
        {
            Fail($"Preset \"{name}\" not applied. {fit.Summary(Model.Mode)} " +
                $"\"bbfmix preset diff {name}\" lists them; save a preset in this mode instead.");
            return;
        }

        preset = fit.Preset;
        if (preset.LoudestDb > 0 && !_options.AllowBoost)
        {
            Fail($"Preset \"{name}\" has levels up to {Levels.FormatDb(preset.LoudestDb)}. Start with --allow-boost to apply it.");
            return;
        }

        // After a replug the kernel's values may not be what the device has: write everything.
        var resync = LoadStatus(out _).State == SyncState.Unknown;
        Log.Info($"Applying preset \"{name}\" from the mixer");
        ApplyResult? result = null;
        if (!Try(() => result = Model.Apply(preset, resync)))
        {
            return;
        }

        _muted.Clear();
        _written.Clear();
        _removed.Clear();
        _solo.Clear();
        ActivePreset = name;
        _activePresetValue = preset;
        if (!Try(() => new SyncMarker(Model.Backend.CardId, Model.Backend.Instance, name, DateTimeOffset.Now).Save(_options.SyncFile)))
        {
            return;
        }

        if (!_options.IsFake)
        {
            if (!TryUpdateConfig(config => config.WithActivePreset(Model.Mode, name)))
            {
                return;
            }
        }

        _stale = true;
        var translated = fit.FromOtherMode ? $" (saved in the other mode, translated{(fit.Changed.Count > 0 ? ": " + string.Join(" ", fit.Changed) : "")})" : "";
        Say(result!.Skipped.Count == 0
            ? $"Applied preset \"{name}\"{translated}: {result.Written} control{(result.Written == 1 ? "" : "s")} written."
            : $"Applied preset \"{name}\", but skipped {result.Skipped.Count} broken route{(result.Skipped.Count == 1 ? "" : "s")}: replug the Babyface and apply again.");
        MessageIsError = result.Skipped.Count > 0;
    }

    /// <summary>Saves the mixer as a preset (over an existing one, keeping what the mixer can't tell; see <see cref="Preset.Capture"/>).</summary>
    public void SavePreset(string name)
    {
        if (!PresetStore.IsValidName(name))
        {
            Fail($"\"{name}\" is not a valid preset name: use a-z, 0-9, - and _.");
            return;
        }

        Preset? previous = null;
        try
        {
            if (_options.Presets.Exists(name))
            {
                previous = _options.Presets.Load(name);
            }
        }
        catch (Exception ex) when (ex is ConfigException or IOException)
        {
            Fail($"Can't read the existing preset \"{name}\": {ex.Message}");
            return;
        }

        var preset = Preset.Capture(Model, PanLaw, previous: previous);
        if (!Try(() => _options.Presets.Save(name, preset)))
        {
            return;
        }

        // The mixer still matches the device as well as it did; it is now described by this preset.
        if (LoadStatus(out _).State == SyncState.Known)
        {
            Try(() => new SyncMarker(Model.Backend.CardId, Model.Backend.Instance, name, DateTimeOffset.Now).Save(_options.SyncFile));
        }

        if (!_options.IsFake && _config.ActivePresetFor(Model.Mode) != name)
        {
            TryUpdateConfig(config => config.WithActivePreset(Model.Mode, name));
        }

        ActivePreset = name;
        _activePresetValue = preset;
        _stale = true;
        Say($"Saved preset \"{name}\".");
    }

    private void LoadActivePreset()
    {
        _activePresetValue = null;
        if (ActivePreset is null || !_options.Presets.Exists(ActivePreset))
        {
            return;
        }

        try
        {
            _activePresetValue = PresetModes.For(_options.Presets.Load(ActivePreset), Model).Preset;
        }
        catch (Exception ex) when (ex is ConfigException or IOException)
        {
            Fail(ex.Message);
        }
    }

    private SyncStatus LoadStatus(out SyncMarker? marker)
    {
        marker = SyncMarker.Load(_options.SyncFile);
        return SyncStatus.Of(marker, Model.Backend.CardId, Model.Backend.Instance, Model.Mode);
    }

    /// <summary>Re-reads what depends on the whole mixer, if something changed since the last time.</summary>
    public void Refresh()
    {
        if (!_stale)
        {
            return;
        }

        _stale = false;
        _status = LoadStatus(out _);
        _dirty = _activePresetValue is not null && Model.Diff(_activePresetValue).Any(c => c.IsAudible);
        _brokenCount = Model.BrokenRoutes().Count;
    }

    // Helpers

    /// <summary>
    /// Changes config.toml: re-reads it, applies <paramref name="change"/> and saves, so settings
    /// changed elsewhere meanwhile (the routing screen's profile, for example) are kept.
    /// </summary>
    private bool TryUpdateConfig(Func<BbfmixConfig, BbfmixConfig> change)
    {
        _config = change(_config);
        if (_options.ConfigFile is null)
        {
            return true;
        }

        try
        {
            var updated = change(BbfmixConfig.Load(_options.ConfigFile));
            updated.Save(_options.ConfigFile);
            _config = updated;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ConfigException)
        {
            Fail(ex.Message);
            return false;
        }
    }

    private bool Try(Action action)
    {
        try
        {
            action();
            _stale = true;
            return true;
        }
        catch (Exception ex) when (ex is MixerException or IOException or UnauthorizedAccessException)
        {
            Fail(ex.Message);
            return false;
        }
    }

    /// <summary>Shows a message in the mixer's status line, as the session's own messages are.</summary>
    public void Notice(string message) => Say(message);

    /// <summary>Shows a problem the view found (such as a value that can't be read), as an error.</summary>
    public void Warn(string message) => Fail(message);

    /// <summary>Sets one of the mode's own settings (PC mode's EQ, width, DIM …) and says what it now is.</summary>
    public void SetSetting(DeviceSetting setting, long raw)
    {
        if (Try(() => Model.SetSetting(setting, raw)))
        {
            Say($"{setting.Group}, {setting.Label}: {setting.Format(raw)}" +
                (setting.Unverified ? " (what this value means is the driver's, not checked on the unit yet)" : ""));
        }
    }

    private void Say(string message)
    {
        Log.Debug("mixer: " + message);
        Message = message;
        MessageIsError = false;
    }

    private void Fail(string message)
    {
        Log.Warning("mixer: " + message);
        Message = message;
        MessageIsError = true;
    }
}
