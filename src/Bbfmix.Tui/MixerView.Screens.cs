using Bbfmix.Core;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Text;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Bbfmix.Tui;

/// <summary>The Routing screen (virtual PipeWire devices) and the Setup screen (hotplug, PipeWire status).</summary>
internal sealed partial class MixerView
{
    private const string RestartWarning =
        "Restart PipeWire now? All audio stops for a moment, and apps may need to pick their device again.";

    private readonly RoutingSession _routing;
    private readonly HotplugSetup? _hotplug;
    private Screen _screen = Screen.Mixer;
    private int _routingScroll;
    private int _field;
    private HotplugStatus? _hotplugStatus;
    private ModeStatus? _modeStatus;
    private string? _setupMessage;
    private bool _setupMessageIsError;
    private IReadOnlyList<string> _fileLines = [];
    private string _fileTitle = PipeWireConfig.FileName;
    private int _setupScroll;
    private int _fileScroll;

    /// <summary>A line of the device editor: a toggle (Enter / space) or a choice (← →).</summary>
    private sealed record Field(string Text, Action? Toggle = null, Action<int>? Cycle = null);

    private static readonly InputFeed[] Feeds =
    [
        .. Channels.AllInputs.Select(i => new InputFeed(i)),
        .. Channels.AllInputs.Chunk(2).Select(pair => new InputFeed(pair[0], pair[1])),
    ];

    private void ShowRouting()
    {
        _screen = Screen.Routing;
        _routing.ClearMessage();
        _routing.Refresh();
    }

    /// <summary>
    /// Called every few seconds. While the Routing or Setup screen shows the Babyface missing from
    /// PipeWire, looks again, so the warning goes away by itself once it is plugged in or PipeWire
    /// has finished starting. Not while editing, and not when the Babyface is there (pw-dump isn't free).
    /// </summary>
    public void Tick()
    {
        if (Unplugged || _mode != Mode.Mixer || _screen == Screen.Mixer || _routing.Nodes is not null)
        {
            return;
        }

        if (_screen == Screen.Setup)
        {
            RefreshSetup();
        }
        else
        {
            _routing.Refresh();
        }

        if (_routing.Nodes is not null)
        {
            SetNeedsDraw();
        }
    }

    private void ShowSetup()
    {
        _screen = Screen.Setup;
        _setupMessage = null;
        RefreshSetup();
    }

    private void RefreshSetup()
    {
        _routing.Refresh();
        _modeStatus = new ModeProbe().Probe();
        try
        {
            _hotplugStatus = _hotplug?.Status();
        }
        catch (IOException ex)
        {
            _hotplugStatus = null;
            SetupSay(ex.Message, error: true);
        }
    }

    private void SetupSay(string text, bool error = false)
    {
        _setupMessage = text;
        _setupMessageIsError = error;
    }

    private readonly List<(int X, int Width, Screen Screen)> _screenTabHits = [];

    /// <summary>
    /// The screen tabs in the title line, " Mixer  Routing  Setup ", with the key letter marked.
    /// Returns where they end.
    /// </summary>
    private int DrawScreenTabs(int x)
    {
        _screenTabHits.Clear();
        (Screen, string)[] screens = HasDsp
            ? [(Screen.Mixer, "Mixer"), (Screen.Routing, "Routing"), (Screen.Setup, "Setup"), (Screen.Dsp, "DSP")]
            : [(Screen.Mixer, "Mixer"), (Screen.Routing, "Routing"), (Screen.Setup, "Setup")];
        foreach (var (screen, label) in screens)
        {
            var current = screen == _screen;
            SetAttribute(current ? Inverse : Normal);
            AddStr(x, 0, $" {label} ");
            SetAttribute(current ? new Attribute(Color.Black, Color.BrightCyan, TextStyle.Underline) : new Attribute(Color.BrightYellow, Background, TextStyle.Underline));
            AddStr(x + 1, 0, label[..1]);
            _screenTabHits.Add((x, label.Length + 2, screen));
            x += label.Length + 3;
        }

        return x;
    }

    private void SwitchScreen(Screen screen)
    {
        switch (screen)
        {
            case Screen.Routing:
                ShowRouting();
                break;
            case Screen.Setup:
                ShowSetup();
                break;
            case Screen.Dsp:
                _session.ClearMessage();
                _screen = Screen.Dsp;
                break;
            default:
                _screen = Screen.Mixer;
                break;
        }
    }

    private void DrawScreenHeading(int width)
    {
        var status = DrawInputStatus(width);
        SetAttribute(Fg(Color.Gray));
        AddStr(1, 1, Fit(_screen switch
        {
            Screen.Routing => "Virtual PipeWire devices: what apps see, and which Babyface channels they use.",
            Screen.Dsp => $"Settings of {SettingNames.Label(_session.Model.Mode)}: EQ and low cut of the analog inputs, width, DIM, loopback.",
            _ => "What runs outside bbfmix: the hotplug service, the udev rule and PipeWire.",
        }, width - 2 - status));
        SetAttribute(Fg(Color.DarkGray));
        AddStr(0, 2, Line($"─ {_screen switch { Screen.Routing => "Routing", Screen.Dsp => "DSP", _ => "Setup" }} ", width));
    }

    // Routing screen

    private void DrawRouting(int width, int height)
    {
        var lines = new List<(string Text, Attribute Attr, bool Selected)>();
        void Add(string text, Attribute attr, bool selected = false) => lines.Add((text, attr, selected));

        var profile = _routing.Profile;
        var current = _routing.Current;
        Add("OUTPUTS  apps play to these; the mixer routes them to the outputs", Fg(Color.BrightCyan));
        if (profile.Sinks.Count == 0)
        {
            Add("  none yet: n adds one", Fg(Color.DarkGray));
        }

        for (var i = 0; i < profile.Sinks.Count; i++)
        {
            var sink = profile.Sinks[i];
            var selected = current is { IsSink: true } c && c.Index == i;
            var playback = string.Join(" + ", sink.Playback.Select(o => Source.FromPlayback(o).Label));
            Add(DeviceLine(_routing.IsRunning(sink), sink.Description, sink.NodeName, sink.IsDefault, playback), Normal, selected);
            foreach (var chain in _routing.MixerChain(sink))
            {
                Add("      " + chain, Fg(chain.EndsWith("not routed in the mixer", StringComparison.Ordinal) ? Color.BrightYellow : Color.Gray));
            }

            if (sink.Inputs.Count > 0)
            {
                Add("      + " + string.Join(", ", sink.Inputs.Select(f => f.Label)) + " mixed in by PipeWire", Fg(Color.Gray));
            }
        }

        Add("", Normal);
        Add("INPUTS  apps record from these", Fg(Color.BrightCyan));
        if (profile.Sources.Count == 0)
        {
            Add("  none yet: N adds one", Fg(Color.DarkGray));
        }

        for (var i = 0; i < profile.Sources.Count; i++)
        {
            var source = profile.Sources[i];
            var selected = current is { IsSink: false } c && c.Index == i;
            var inputs = source.Inputs.Count == 0 ? "no inputs" : "← " + string.Join(", ", source.Inputs.Select(f => f.Label));
            Add(DeviceLine(_routing.IsRunning(source), source.Description, source.NodeName, source.IsDefault, inputs), Normal, selected);
        }

        // Scroll so the selected device is in view.
        var top = TopLines;
        var room = height - top - BottomLines;
        var selectedLine = lines.FindIndex(l => l.Selected);
        _routingScroll = Math.Clamp(_routingScroll, Math.Max(0, selectedLine - room + 2), Math.Max(0, selectedLine - 1));
        _routingScroll = Math.Clamp(_routingScroll, 0, Math.Max(0, lines.Count - room));
        for (var i = 0; i < room && _routingScroll + i < lines.Count; i++)
        {
            var (text, attr, selected) = lines[_routingScroll + i];
            SetAttribute(selected ? Inverse : attr);
            AddStr(0, top + i, Fit((selected ? "▸ " : "  ") + text, width));
        }

        var y = height - BottomLines;
        SetAttribute(Fg(Color.DarkGray));
        AddStr(0, y, new string('─', width));
        var (status, statusColor) = RoutingStatus();
        SetAttribute(Fg(statusColor));
        AddStr(1, y + 1, Fit(status, width - 2));
        if (_routing.Message is { } message)
        {
            SetAttribute(Fg(_routing.MessageIsError ? Color.BrightRed : Color.BrightGreen));
            AddStr(1, y + 2, Fit(message, width - 2));
        }

        var setup = _routing.Setup;
        (string Long, string Short, bool Enabled)[] keys =
        [
            ("↑↓ select", "", true),
            ("Enter edit", "↵ edit", true),
            ("n new output  N new input", "n/N new", true),
            ("x delete", "x del", true),
            ("d default", "d dflt", true),
            ("v view file", "v view", true),
            ("w write", "w write", true),
            ("P restart PipeWire", "P restart", setup.CanRestart),
            ("D set defaults", "D dflts", setup.CanSetDefaults),
            ("u undo", "", true),
            ("M R S screens", "M R S", true),
        ];
        var full = keys.Sum(k => k.Long.Length + 2) <= width - 2;
        var x = 1;
        foreach (var (longText, shortText, enabled) in keys)
        {
            var text = full ? longText : shortText;
            if (text.Length == 0 || x + text.Length > width - 1)
            {
                continue;
            }

            SetAttribute(Fg(enabled ? Color.Gray : Color.DarkGray));
            AddStr(x, y + 3, text);
            x += text.Length + 2;
        }
    }

    private static string DeviceLine(bool running, string description, string nodeName, bool isDefault, string detail) =>
        $"{(running ? "●" : "○")} {Fit(description, 20)} {Fit(nodeName, 24)} {(isDefault ? "default" : ""),-8} {detail}";

    private (string Text, Color Color) RoutingStatus()
    {
        var file = PipeWireConfig.FileName;
        if (_routing.Conflicts.Count > 0)
        {
            var (otherFile, node) = _routing.Conflicts[0];
            return ($"⚠ {otherFile} also creates {node}: move the old files out of pipewire.conf.d before writing.", Color.BrightRed);
        }

        if (_routing.Problems is [var problem, ..])
        {
            return ($"⚠ {problem}", Color.BrightRed);
        }

        if (_routing.Setup.DevicesProblem is { } setupProblem && _routing.Setup.IsRunning)
        {
            return ($"⚠ {setupProblem}", Color.BrightRed); // without PipeWire, the file state below says so
        }

        var unsaved = _routing.IsChanged ? "Unsaved changes: w writes them. " : "";
        return _routing.FileState switch
        {
            GeneratedFileState.Unknown => ($"{unsaved}⚠ {_routing.NodesProblem}", Color.BrightYellow),
            GeneratedFileState.Foreign => ($"⚠ {_routing.FilePath} was not written by bbfmix.", Color.BrightRed),
            _ when _routing.Profile.IsEmpty && !File.Exists(_routing.FilePath) => ($"{unsaved}No virtual devices, so no {file}. n or N adds one.", Color.Gray),
            GeneratedFileState.Missing => ($"{unsaved}{file} is not written yet.", Color.BrightYellow),
            GeneratedFileState.Differs => ($"{unsaved}{file} differs from this: w writes it.", Color.BrightYellow),
            GeneratedFileState.OtherNodes => ($"⚠ {file} is for the Babyface's other USB mode, so its devices are silent: w writes it for this one, then P.", Color.BrightRed),
            _ when _routing.IsChanged => (unsaved.TrimEnd(), Color.BrightYellow),
            _ => ($"{file} is up to date. ● running in PipeWire  ○ not loaded (P restarts PipeWire)", Color.Gray),
        };
    }

    private bool RoutingKey(Key key)
    {
        _routing.ClearMessage();
        var ch = Char(key);
        if (key == Key.CursorUp || ch == 'k')
        {
            _routing.Selected--;
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _routing.Selected++;
        }
        else if (key == Key.Enter && _routing.Current is not null)
        {
            _field = 0;
            _mode = Mode.EditDevice;
        }
        else if (ch == 'n')
        {
            _routing.AddSink();
            _field = 0;
            _mode = Mode.EditDevice;
        }
        else if (ch == 'N')
        {
            _routing.AddSource();
            _field = 0;
            _mode = Mode.EditDevice;
        }
        else if ((ch == 'x' || key == Key.Delete) && _routing.Current is not null)
        {
            var name = _routing.CurrentSink?.Description ?? _routing.CurrentSource!.Description;
            Confirm($"Delete \"{name}\"? Nothing changes in PipeWire until you write.", _routing.RemoveCurrent);
        }
        else if (ch == 'd')
        {
            _routing.ToggleDefault();
        }
        else if (ch == 'w')
        {
            if (_routing.Write() && _routing.Setup.CanRestart)
            {
                Confirm($"{_routing.Message} {RestartWarning}", _routing.RestartPipeWire);
            }
        }
        else if (ch == 'v')
        {
            ShowFile();
        }
        else if (ch == 'P')
        {
            if (_routing.Setup.CanRestart)
            {
                Confirm(RestartWarning, _routing.RestartPipeWire);
            }
            else
            {
                _routing.RestartPipeWire(); // says why not and what to do
            }
        }
        else if (ch == 'D')
        {
            _routing.SetDefaults();
        }
        else if (ch == 'u' && _routing.IsChanged)
        {
            Confirm("Throw away the changes since the last write?", _routing.Revert);
        }
        else if (ch == '?')
        {
            _mode = Mode.Help;
        }
        else if (ch == 'q')
        {
            Quit();
        }
        else if (key == Key.Esc)
        {
            // Unsaved edits stay; the status line says so when coming back.
            _screen = Screen.Mixer;
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>Quits, after asking when routing edits would be lost.</summary>
    private void Quit()
    {
        if (_routing.IsChanged)
        {
            Confirm("Quit without writing the routing changes?", _quit);
        }
        else
        {
            _quit();
        }
    }

    // Generated file

    /// <summary>Shows what writing would put in the file: the changes when it exists, else the whole file.</summary>
    private void ShowFile()
    {
        _routing.Refresh();
        var onDisk = File.Exists(_routing.FilePath) ? File.ReadAllText(_routing.FilePath) : null;
        _fileLines = _routing.Generated is not { } generated
            ? [_routing.Problems is [var problem, ..] ? problem : _routing.NodesProblem ?? "The file can't be generated now."]
            : _routing.FileState is GeneratedFileState.Differs or GeneratedFileState.OtherNodes && onDisk is not null
                ? ["Changes that w makes to the file (- now, + after):", "", .. LineDiff.Format(LineDiff.Compare(onDisk, generated))]
                : _routing.Profile.IsEmpty && onDisk is null
                    ? ["No virtual devices, so no file."]
                    : [_routing.FileState == GeneratedFileState.UpToDate ? "The file is up to date:" : "w writes this file:", "", .. generated.Split('\n')];
        _fileTitle = PipeWireConfig.FileName;
        _fileScroll = 0;
        _mode = Mode.ViewFile;
    }

    private int FileRoom => Math.Max(3, Viewport.Height - 6);

    private void DrawFileView(int width, int height)
    {
        _fileScroll = Math.Clamp(_fileScroll, 0, Math.Max(0, _fileLines.Count - FileRoom));
        var lines = _fileLines.Skip(_fileScroll).Take(FileRoom).ToList();
        lines.Add("");
        lines.Add("↑↓ PgUp PgDn scroll   Esc close" + (_fileLines.Count > FileRoom ? $"   ({_fileScroll + 1}-{_fileScroll + lines.Count - 2} of {_fileLines.Count})" : ""));
        DrawBox(width, height, _fileTitle, lines);
    }

    private bool FileViewKey(Key key)
    {
        var ch = Char(key);
        if (key == Key.CursorUp || ch == 'k')
        {
            _fileScroll--;
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _fileScroll++;
        }
        else if (key == Key.PageUp)
        {
            _fileScroll -= FileRoom;
        }
        else if (key == Key.PageDown || ch == ' ')
        {
            _fileScroll += FileRoom;
        }
        else if (key == Key.Esc || ch is 'q' or 'v')
        {
            _mode = Mode.Mixer;
        }

        _fileScroll = Math.Clamp(_fileScroll, 0, Math.Max(0, _fileLines.Count - FileRoom));
        return true;
    }

    // Device editor

    private List<(string? Heading, Field? Field)> EditorLines()
    {
        var lines = new List<(string?, Field?)>();
        if (_routing.CurrentSink is { } sink)
        {
            lines.Add((null, new Field($"Name:    {sink.Description}   (Enter to change)", Toggle: StartDescribe)));
            lines.Add((null, new Field($"Node:    {sink.NodeName}   (for scripts; fixed)")));
            lines.Add((null, new Field($"Left:    ◀ {Source.FromPlayback(sink.Playback[0]).Label} ▶", Cycle: d => _routing.CyclePlayback(0, d))));
            var right = sink.Playback.Count > 1 ? Source.FromPlayback(sink.Playback[1]).Label : "none (mono)";
            lines.Add((null, new Field($"Right:   ◀ {right} ▶", Cycle: d => _routing.CyclePlayback(1, d))));
            lines.Add((null, new Field($"Default: [{(sink.IsDefault ? "x" : " ")}] apps play here unless told otherwise", Toggle: _routing.ToggleDefault)));
            lines.Add(("", null));
            lines.Add(("Also play these inputs into it (PipeWire mixes them in):", null));
            AddFeeds(sink.Inputs);
        }
        else if (_routing.CurrentSource is { } source)
        {
            lines.Add((null, new Field($"Name:    {source.Description}   (Enter to change)", Toggle: StartDescribe)));
            lines.Add((null, new Field($"Node:    {source.NodeName}   (for scripts; fixed)")));
            lines.Add((null, new Field($"Default: [{(source.IsDefault ? "x" : " ")}] apps record from here unless told otherwise", Toggle: _routing.ToggleDefault)));
            lines.Add(("", null));
            lines.Add(("Inputs it records (mono ones are mixed to both sides):", null));
            AddFeeds(source.Inputs);
        }

        return lines;

        void AddFeeds(IReadOnlyList<InputFeed> inputs)
        {
            foreach (var feed in Feeds)
            {
                var on = inputs.Contains(feed);
                lines.Add((null, new Field($"  [{(on ? "x" : " ")}] {feed.Label,-20} {feed.Key}", Toggle: () => _routing.ToggleInput(feed))));
            }
        }
    }

    private void DrawDeviceEditor(int width, int height)
    {
        var lines = EditorLines();
        var fields = lines.Select((l, i) => (l.Field, Line: i)).Where(l => l.Field is not null).ToList();
        if (fields.Count == 0)
        {
            _mode = Mode.Mixer;
            return;
        }

        _field = Math.Clamp(_field, 0, fields.Count - 1);
        var text = lines.Select(l => l.Heading ?? l.Field!.Text).ToList();
        var message = _routing.Message is { } m && _routing.MessageIsError ? m
            : _routing.Problems is [var problem, ..] ? "⚠ " + problem
            : "";
        text.Add(message);
        text.Add("↑↓ field  Enter/space toggle  ←→ choose  Esc done");
        var title = _routing.CurrentSink is not null ? "Output (sink)" : "Input (source)";
        DrawBox(width, height, title, text, highlight: fields[_field].Line, scrollTo: fields[_field].Line);
    }

    private bool EditDeviceKey(Key key)
    {
        var fields = EditorLines().Where(l => l.Field is not null).Select(l => l.Field!).ToList();
        var ch = Char(key);
        if (key == Key.Esc || ch == 'q' || fields.Count == 0)
        {
            _routing.ClearMessage();
            _mode = Mode.Mixer;
            return true;
        }

        _field = Math.Clamp(_field, 0, fields.Count - 1);
        var field = fields[_field];
        if (key == Key.CursorUp || ch == 'k')
        {
            _field = Math.Max(0, _field - 1);
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _field = Math.Min(fields.Count - 1, _field + 1);
        }
        else if ((key == Key.Enter || ch == ' ') && field.Toggle is { } toggle)
        {
            toggle();
        }
        else if ((key == Key.CursorLeft || ch == 'h') && field.Cycle is { } left)
        {
            left(-1);
        }
        else if ((key == Key.CursorRight || ch == 'l' || key == Key.Enter || ch == ' ') && field.Cycle is { } right)
        {
            right(+1);
        }

        return true;
    }

    private void StartDescribe()
    {
        _input = _routing.CurrentSink?.Description ?? _routing.CurrentSource?.Description ?? "";
        _mode = Mode.DescribeDevice;
    }

    private bool DescribeKey(Key key)
    {
        if (key == Key.Esc)
        {
            _mode = Mode.EditDevice;
        }
        else if (key == Key.Enter)
        {
            _routing.SetDescription(_input);
            _mode = Mode.EditDevice;
        }
        else if (key == Key.Backspace)
        {
            _input = _input.Length > 0 ? _input[..^1] : "";
        }
        else if (Char(key) is var ch and not '\0' and not '"' and not '\\' && _input.Length < 48)
        {
            _input += ch;
        }

        return true;
    }

    // Setup screen

    private void DrawSetup(int width, int height)
    {
        var lines = new List<(string Text, Color Color)>();
        void Add(string text, Color? color = null) => lines.Add((text, color ?? Color.White));

        Add("MODE  the Babyface's USB mode and the driver for it", Color.BrightCyan);
        Add($"  Mixer            ● {SettingNames.Label(_session.Model.Mode)}{(_hotplug is null ? " (simulated)" : "")}", Color.BrightGreen);
        foreach (var line in _modeStatus?.Lines() ?? [])
        {
            Add("  " + line.Text, Level(line.Level));
        }

        Add("  w shows how to install the PC-mode driver and switch modes.", Color.Gray);
        Add("");
        Add("HOTPLUG  applies the active preset when the Babyface is plugged in and at login", Color.BrightCyan);
        Add($"  Active preset: {_session.ActivePreset ?? "none (p in the mixer picks one)"}", _session.ActivePreset is null ? Color.BrightYellow : Color.White);
        if (_hotplug is null)
        {
            Add("  Not available with --fake.", Color.DarkGray);
        }
        else if (_hotplugStatus is { } status)
        {
            Add(!status.ServiceInstalled ? "  Service:   ○ not installed: i installs it"
                : !status.ServiceEnabled ? "  Service:   ⚠ installed but not enabled: i fixes it"
                : !status.ServiceCurrent ? "  Service:   ● enabled, but for another bbfmix build: i updates it"
                : status.ServicePackaged ? "  Service:   ● the package's, enabled"
                : "  Service:   ● installed and enabled",
                !status.ServiceInstalled || !status.ServiceEnabled ? Color.BrightYellow : status.ServiceCurrent ? Color.BrightGreen : Color.BrightYellow);
            if (status.ServiceProgramMissing is { } missing)
            {
                Add($"  ⚠ The service runs {missing}, which no longer exists: i updates it.", Color.BrightRed);
            }

            if (HotplugSetup.IsDevelopmentBuild(HotplugSetup.CommandLine()) && _hotplug.HasPackagedUnit)
            {
                Add("  Note: this is a development build, and the package's bbfmix is installed too. i makes the", Color.Gray);
                Add("        service run this build instead (a user unit that hides the package's).", Color.Gray);
            }
            else if (HotplugSetup.IsDevelopmentBuild(HotplugSetup.CommandLine()))
            {
                Add("  Note: this is a development build; the service runs it from the build folder.", Color.Gray);
            }

            if (status.RuleInstalled && status.RuleCurrent)
            {
                Add(status.RulePackaged ? "  udev rule: ● installed by the package" : "  udev rule: ● installed", Color.BrightGreen);
            }
            else
            {
                Add(status.RuleInstalled ? "  udev rule: ⚠ outdated. As root, run:" : "  udev rule: ○ not installed (needed for plug-in). After i, run as root:", Color.BrightYellow);
                foreach (var step in _hotplug.RootSteps())
                {
                    Add("    " + step, Color.White);
                }
            }

            if (status.LastRun.Count > 0)
            {
                Add("  Last runs:", Color.Gray);
                foreach (var run in status.LastRun)
                {
                    Add("    " + run, Color.Gray);
                }
            }
        }

        Add("");
        Add("PIPEWIRE", Color.BrightCyan);
        foreach (var line in PipeWireStatus.Lines(_routing.Setup))
        {
            Add("  " + line.Text, Level(line.Level));
        }

        if (_routing.Nodes is { } nodes)
        {
            Add($"  Babyface         ● {nodes.Playback}", Color.BrightGreen);
            Add($"                   ● {nodes.Capture}", Color.BrightGreen);
        }
        else
        {
            Add($"  Babyface         ⚠ {_routing.NodesProblem}", Color.BrightYellow);
        }

        Add($"  Generated file   {_routing.FilePath}: {_routing.FileState switch
        {
            _ when _routing.Profile.IsEmpty && !File.Exists(_routing.FilePath) => "none (no virtual devices yet)",
            GeneratedFileState.Missing => "not written yet",
            GeneratedFileState.UpToDate => "up to date",
            GeneratedFileState.Differs => "differs from the profile (write it on the Routing screen)",
            GeneratedFileState.OtherNodes => $"targets {_routing.FileNodes?.Playback}, not this mode's nodes (write it on the Routing screen)",
            GeneratedFileState.Foreign => "not written by bbfmix",
            _ => "unknown",
        }}");
        foreach (var (file, node) in _routing.Conflicts)
        {
            Add($"  ⚠ {file} also creates {node}", Color.BrightRed);
        }

        static Color Level(StatusLevel level) => level switch
        {
            StatusLevel.Ok => Color.BrightGreen,
            StatusLevel.Problem => Color.BrightRed,
            _ => Color.Gray,
        };

        var top = TopLines;
        var room = height - top - BottomLines;
        _setupScroll = Math.Clamp(_setupScroll, 0, Math.Max(0, lines.Count - room));
        for (var i = 0; i < room && _setupScroll + i < lines.Count; i++)
        {
            SetAttribute(Fg(lines[_setupScroll + i].Color));
            AddStr(1, top + i, Fit(lines[_setupScroll + i].Text, width - 2));
        }

        SetAttribute(Fg(Color.DarkGray));
        if (_setupScroll > 0)
        {
            AddStr(width - 2, top, "▲");
        }

        if (_setupScroll + room < lines.Count)
        {
            AddStr(width - 2, top + room - 1, "▼");
        }

        var y = height - BottomLines;
        SetAttribute(Fg(Color.DarkGray));
        AddStr(0, y, new string('─', width));
        if (_setupMessage is { } message)
        {
            SetAttribute(Fg(_setupMessageIsError ? Color.BrightRed : Color.BrightGreen));
            AddStr(1, y + 2, Fit(message, width - 2));
        }

        SetAttribute(Fg(Color.Gray));
        AddStr(1, y + 3, Fit("i install / update hotplug  U how to undo  w modes  g check again  ↑↓ scroll  M R S screens  ? help  q quit", width - 2));
    }

    private bool SetupKey(Key key)
    {
        var ch = Char(key);
        if (ch == 'i' && _hotplug is { } hotplug)
        {
            var command = HotplugSetup.CommandLine();
            var usesPackage = hotplug.HasPackagedUnit && command == HotplugFiles.PackagedCommand;
            Confirm((usesPackage
                    ? "Enable the package's hotplug service?"
                    : $"Install the hotplug service? It writes {hotplug.UnitPath} and enables it.") +
                (hotplug.HasPackagedRule ? "" : $" The udev rule goes to {hotplug.RulePath}, for you to install as root."), () =>
                {
                    try
                    {
                        var done = hotplug.Install(command);
                        RefreshSetup();
                        SetupSay((done.UnitPath is null ? "Enabled the package's service." : "Installed and enabled.") +
                            (hotplug.RootSteps().Count > 0 ? " Install the udev rule as root for plug-in (see above)." : ""));
                    }
                    catch (IOException ex)
                    {
                        SetupSay(ex.Message, error: true);
                    }
                });
        }
        else if (ch == 'U' && _hotplug is { } undo)
        {
            _fileLines =
            [
                "To remove the hotplug setup again, run these in a terminal:",
                "",
                .. undo.UndoSteps().Select(step => "  " + step),
                "",
                "Lines with sudo remove the udev rule you installed as root;",
                "the others need no root.",
            ];
            _fileTitle = "Undo hotplug";
            _fileScroll = 0;
            _mode = Mode.ViewFile;
        }
        else if (ch == 'w')
        {
            _fileLines = (_modeStatus ?? new ModeProbe().Probe()).Instructions();
            _fileTitle = "USB modes";
            _fileScroll = 0;
            _mode = Mode.ViewFile;
        }
        else if (key == Key.CursorUp || ch == 'k')
        {
            _setupScroll--;
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _setupScroll++;
        }
        else if (ch == 'g')
        {
            _setupMessage = null;
            RefreshSetup();
        }
        else if (ch == '?')
        {
            _mode = Mode.Help;
        }
        else if (ch == 'q')
        {
            Quit();
        }
        else if (key == Key.Esc)
        {
            _screen = Screen.Mixer;
        }
        else
        {
            return false;
        }

        return true;
    }
}
