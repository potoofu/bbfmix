using System.Text;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Session;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Bbfmix.Tui;

/// <summary>
/// The whole mixer screen, drawn by hand: title, one tab per output pair, a row per source with a
/// level bar and pan, the selected row's settings, a status line and the key help. Overlays (preset
/// picker, prompts, help) are modes of this view, so every key goes through one place.
/// </summary>
internal sealed partial class MixerView : View
{
    private enum Mode
    {
        Mixer,
        Presets,
        AddSource,
        SaveName,
        Confirm,
        Help,
        EditDevice,
        DescribeDevice,
        ViewFile,

        /// <summary>Typing a value for a DSP setting.</summary>
        SettingValue,
    }

    private enum Screen
    {
        Mixer,
        Routing,
        Setup,

        /// <summary>The mode's own settings (PC mode only).</summary>
        Dsp,
    }

    // Columns of a row, left to right. The bar takes what is left.
    private const int MarkerWidth = 2;
    private const int NameWidth = 12; // "PCM ADAT3/4" fits
    private const int KeyWidth = 12; // "an1 48V PAD" fits
    private const int FlagWidth = 3;
    private const int LevelWidth = 10;
    private const int PanTrackWidth = 7; // ◀─────▶ with the knob on the 5 inner cells
    private const int PanTextWidth = 5;
    private const int TopLines = 3;
    private const int BottomLines = 4;

    private readonly MixerSession _session;
    private readonly Action _quit;
    private Mode _mode = Mode.Mixer;
    private int _scroll;
    private int _presetIndex;
    private int _addIndex;
    private string _input = "";
    private string _confirmText = "";
    private Action? _confirmed;

    // Where things were drawn, for the mouse.
    private readonly List<(int X, int Width, OutputPair Pair)> _tabHits = [];
    private readonly Dictionary<int, int> _rowAtLine = [];
    private int _barX;
    private int _barWidth;
    private int _panX;

    public MixerView(MixerSession session, RoutingSession routing, HotplugSetup? hotplug, Action quit)
    {
        _session = session;
        _routing = routing;
        _hotplug = hotplug;
        _quit = quit;
        CanFocus = true;
        Width = Dim.Fill();
        Height = Dim.Fill();
    }

    // Colours

    private Color Background => GetAttributeForRole(VisualRole.Normal).Background;

    private Attribute Normal => GetAttributeForRole(VisualRole.Normal);

    private Attribute Fg(Color color) => new(color, Background);

    private static readonly Attribute Inverse = new(Color.Black, Color.BrightCyan);

    // Drawing

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var width = Viewport.Width;
        var height = Viewport.Height;
        SetAttribute(Normal);
        for (var y = 0; y < height; y++)
        {
            Move(0, y);
            AddStr(new string(' ', width));
        }

        if (width < 60 || height < 12)
        {
            SetAttribute(Fg(Color.BrightYellow));
            AddStr(0, 0, Fit("bbfmix needs a terminal of at least 60×12.", width));
            return true;
        }

        if (!Unplugged)
        {
            try
            {
                DrawScreen(width, height);
                return true;
            }
            catch (DeviceGoneException)
            {
                // Unplugged while drawing: show that instead.
            }
        }

        DrawUnplugged(width, height);
        return true;
    }

    private void DrawScreen(int width, int height)
    {
        DrawTitle(width);
        switch (_screen)
        {
            case Screen.Routing:
                DrawScreenHeading(width);
                DrawRouting(width, height);
                break;
            case Screen.Setup:
                DrawScreenHeading(width);
                DrawSetup(width, height);
                break;
            case Screen.Dsp:
                DrawScreenHeading(width);
                DrawDsp(width, height);
                break;
            default:
                DrawTabs(width);
                DrawRows(width, height);
                DrawBottom(width, height);
                break;
        }

        switch (_mode)
        {
            case Mode.Presets:
                DrawPresetPicker(width, height);
                break;
            case Mode.AddSource:
                DrawAddPicker(width, height);
                break;
            case Mode.SaveName:
                DrawBox(width, height, "Save preset", ["Name (a-z, 0-9, -, _):", "", "> " + _input + "▏", "", "Enter save   Esc cancel"]);
                break;
            case Mode.Confirm:
                DrawBox(width, height, "Confirm", [.. Wrap(_confirmText, 56), "", "y yes   n / Esc no"]);
                break;
            case Mode.Help:
                DrawBox(width, height, "Keys", HelpLines);
                break;
            case Mode.EditDevice:
                DrawDeviceEditor(width, height);
                break;
            case Mode.ViewFile:
                DrawFileView(width, height);
                break;
            case Mode.DescribeDevice:
                DrawBox(width, height, "Name", ["Name shown in apps:", "", "> " + _input + "▏", "", "Enter set   Esc cancel"]);
                break;
            case Mode.SettingValue:
                DrawSettingValue(width, height);
                break;
        }

    }

    /// <summary>True while the Babyface is unplugged; the mixer waits for it to come back.</summary>
    private bool Unplugged => _session.Model.Backend is ReconnectingBackend { IsConnected: false };

    private void DrawUnplugged(int width, int height)
    {
        SetAttribute(Normal);
        for (var y = 0; y < height; y++)
        {
            Move(0, y);
            AddStr(new string(' ', width));
        }

        SetAttribute(Fg(Color.BrightYellow));
        AddStr(0, 0, Fit("bbfmix   The Babyface is unplugged.", width));
        SetAttribute(Normal);
        string[] lines =
        [
            "Waiting for it to come back. The mixer carries on when it does,",
            "with what you were doing (unsaved routing changes too).",
            "",
            "When it is plugged in, the hotplug service applies the active preset.",
            "",
            "q quits.",
        ];
        for (var i = 0; i < lines.Length && i + 2 < height; i++)
        {
            AddStr(0, i + 2, Fit(lines[i], width));
        }

        if (_mode == Mode.Confirm)
        {
            DrawBox(width, height, "Confirm", [.. Wrap(_confirmText, 56), "", "y yes   n / Esc no"]);
        }
    }

    /// <summary>The Babyface is back: the sessions carry on with it.</summary>
    public void Reconnected()
    {
        _session.Replugged();
        _routing.Refresh();
        SetNeedsDraw();
    }

    private void DrawTitle(int width)
    {
        var backend = _session.Model.Backend;
        SetAttribute(Fg(Color.BrightCyan));
        AddStr(1, 0, "bbfmix");
        var tabsEnd = DrawScreenTabs(9);

        var right = new List<(string Text, Attribute Attr)>();
        if (_session.BrokenRouteCount is var broken and > 0)
        {
            right.Add(($"⚠ {broken} broken route{(broken == 1 ? "" : "s")}: replug  ", Fg(Color.BrightRed)));
        }

        var status = _session.Status;
        right.Add(status.State == Core.Presets.SyncState.Known
            ? ("● in sync  ", Fg(Color.BrightGreen))
            : ("○ state unknown  ", Fg(Color.BrightYellow)));
        right.Add(_session.ActivePreset is { } preset
            ? ($"preset: {preset}{(_session.IsDirty ? "*" : "")} ", _session.IsDirty ? Fg(Color.BrightYellow) : Normal)
            : ("no preset ", Fg(Color.DarkGray)));

        var x = width - right.Sum(r => r.Text.Length);
        var card = $"{backend.CardName} [{backend.CardId}]";
        var room = x - tabsEnd - 3;
        if (room >= 12)
        {
            SetAttribute(Fg(Color.Gray));
            AddStr(tabsEnd + 2, 0, Fit(card, room));
        }

        foreach (var (text, attr) in right)
        {
            if (x > tabsEnd + 1)
            {
                SetAttribute(attr);
                AddStr(x, 0, text);
            }

            x += text.Length;
        }
    }

    private void DrawTabs(int width)
    {
        width -= DrawInputStatus(width);
        _tabHits.Clear();
        var x = 1;
        var number = 1;
        var pairs = _session.VisiblePairs;
        var full = pairs.Sum(p => Channels.Label(p).Length + 5) < width - 1;
        foreach (var pair in pairs)
        {
            var text = $" {number++} {(full ? Channels.Label(pair) : ShortLabel(pair))} ";
            if (x + text.Length >= width)
            {
                break;
            }

            SetAttribute(pair == _session.Pair ? Inverse : Normal);
            AddStr(x, 1, text);
            _tabHits.Add((x, text.Length, pair));
            x += text.Length + 1;
        }

        SetAttribute(Fg(Color.DarkGray));
        AddStr(0, 2, Line($"─ {Channels.Label(_session.Pair)} ", Viewport.Width));
    }

    /// <summary>
    /// 48V and PAD of the mic inputs, right-aligned on line 1 of every screen, whatever is routed:
    /// "48V Mic 1  PAD Mic 2", or a dim "48V off  PAD off". Returns the columns it took.
    /// </summary>
    private int DrawInputStatus(int width)
    {
        var mics = Channels.AllInputs.Where(Channels.IsMic).ToList();
        var model = _session.Model;
        Func<Input, string> label = width < 100 ? i => "M" + Channels.Label(i)[^1] : Channels.Label; // "M1" when narrow
        var phantom = mics.Where(model.GetPhantom).Select(label).ToList();
        var pad = mics.Where(model.GetPad).Select(label).ToList();
        var parts = new List<(string Text, Color Color)>
        {
            phantom.Count > 0 ? ("48V " + string.Join(",", phantom), Color.BrightRed) : ("48V off", Color.DarkGray),
            (width < 100 ? " " : "  ", Color.DarkGray),
            pad.Count > 0 ? ("PAD " + string.Join(",", pad), Color.BrightYellow) : ("PAD off", Color.DarkGray),
            (" ", Color.DarkGray),
        };

        var length = parts.Sum(p => p.Text.Length);
        var x = width - length;
        foreach (var (text, color) in parts)
        {
            SetAttribute(Fg(color));
            AddStr(x, 1, text);
            x += text.Length;
        }

        return length + 1;
    }

    private static string ShortLabel(OutputPair pair) => pair switch
    {
        OutputPair.Main => "Main",
        OutputPair.Phones => "Phones",
        OutputPair.Spdif => "S/PDIF",
        _ => Channels.Label(pair),
    };

    private void DrawRows(int width, int height)
    {
        _rowAtLine.Clear();
        _barX = 1 + MarkerWidth + NameWidth + KeyWidth + FlagWidth;
        _barWidth = Math.Max(10, width - _barX - 1 - LevelWidth - 2 - PanTrackWidth - 1 - PanTextWidth - 1);
        _panX = _barX + _barWidth + 1 + LevelWidth + 2;

        // Display lines: section headings and rows.
        var rows = _session.Rows;
        var lines = new List<(string? Heading, int Row)>();
        if (rows.Count == 1)
        {
            lines.Add(($"Nothing is routed to {Channels.Label(_session.Pair)}. Press + to add a source.", -2));
            lines.Add(("", -2));
        }

        string? section = null;
        for (var i = 0; i < rows.Count; i++)
        {
            var heading = rows[i].IsOutputLevel ? "OUTPUT" : rows[i].Source!.Value.Kind == SourceKind.Input ? "INPUTS" : "PLAYBACK";
            if (heading != section)
            {
                lines.Add((heading, -1));
                section = heading;
            }

            lines.Add((null, i));
        }

        var visible = height - TopLines - BottomLines;
        var selectedLine = lines.FindIndex(l => l.Row == _session.Selected);
        if (selectedLine - 1 < _scroll)
        {
            _scroll = Math.Max(0, selectedLine - 1); // keep the heading above the first row in view
        }
        else if (selectedLine >= _scroll + visible)
        {
            _scroll = selectedLine - visible + 1;
        }

        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, lines.Count - visible));
        for (var i = 0; i < visible && _scroll + i < lines.Count; i++)
        {
            var y = TopLines + i;
            var (heading, row) = lines[_scroll + i];
            if (heading is not null)
            {
                SetAttribute(Fg(row == -2 ? Color.Gray : Color.Cyan));
                AddStr(1, y, Fit(heading, width - 2));
                continue;
            }

            _rowAtLine[y] = row;
            DrawRow(rows[row], row == _session.Selected, y);
        }

        if (_scroll > 0)
        {
            SetAttribute(Fg(Color.DarkGray));
            AddStr(width - 2, TopLines, "▲");
        }

        if (_scroll + visible < lines.Count)
        {
            SetAttribute(Fg(Color.DarkGray));
            AddStr(width - 2, TopLines + visible - 1, "▼");
        }
    }

    private void DrawRow(MixerRow row, bool selected, int y)
    {
        string name, key, flags = "";
        double db;
        string levelText;
        double? pan = null;
        var flagAttr = Fg(Color.BrightYellow);

        if (row.Source is { } source)
        {
            var mix = _session.MixOf(source);
            name = source.Label;
            key = source.Key;
            db = mix.LevelDb;
            levelText = Levels.FormatDb(db);
            pan = double.IsNegativeInfinity(db) ? null : mix.Pan;
            var (left, right) = Channels.Outputs(_session.Pair);
            if (_session.Model.IsRouteBroken(source, left) || _session.Model.IsRouteBroken(source, right))
            {
                flags = "!";
                flagAttr = Fg(Color.BrightRed);
            }
            else if (_session.SoloedSource == source)
            {
                flags = "S";
            }
            else if (_session.IsMuted(source))
            {
                flags = "M";
            }
            else if (_session.IsHidden(source))
            {
                flags = "~";
                flagAttr = Fg(Color.DarkGray);
            }
        }
        else
        {
            var (left, right) = _session.OutputLevel;
            var (outLeft, outRight) = Channels.Outputs(_session.Pair);
            name = "Level";
            string leftName = Channels.Name(outLeft), rightName = Channels.Name(outRight);
            key = (leftName[..^1] == rightName[..^1] ? $"{leftName}/{rightName[^1]}" : $"{leftName}/{rightName}").ToLowerInvariant();
            if (left is null && right is null)
            {
                db = double.NegativeInfinity;
                levelText = "unknown";
            }
            else
            {
                db = Math.Max(left ?? double.NegativeInfinity, right ?? double.NegativeInfinity);
                levelText = Levels.FormatDb(db);
                if (left is null || right is null || Math.Abs(left.Value - right.Value) > 0.05)
                {
                    flags = "≠";
                }
            }
        }

        var silent = double.IsNegativeInfinity(db);
        SetAttribute(selected ? Fg(Color.BrightCyan) : Normal);
        AddStr(1, y, selected ? "▸ " : "  ");
        SetAttribute(selected ? Inverse : silent ? Fg(Color.Gray) : Normal);
        AddStr(1 + MarkerWidth, y, Fit(name, NameWidth - 1) + " ");
        SetAttribute(Fg(Color.DarkGray));
        AddStr(1 + MarkerWidth + NameWidth, y, Fit(key, KeyWidth));
        if (row.Source is { Kind: SourceKind.Input } input && Channels.IsMic(input.AsInput))
        {
            var tagX = 1 + MarkerWidth + NameWidth + key.Length + 1;
            if (_session.Model.GetPhantom(input.AsInput))
            {
                SetAttribute(Fg(Color.BrightRed));
                AddStr(tagX, y, "48V");
                tagX += 4;
            }

            if (_session.Model.GetPad(input.AsInput))
            {
                SetAttribute(Fg(Color.BrightYellow));
                AddStr(tagX, y, "PAD");
            }
        }
        SetAttribute(flagAttr);
        AddStr(1 + MarkerWidth + NameWidth + KeyWidth, y, Fit(flags, FlagWidth));

        DrawBar(db, y);

        SetAttribute(silent ? Fg(Color.DarkGray) : Normal);
        AddStr(_barX + _barWidth + 1, y, levelText.PadLeft(LevelWidth - 1));

        if (row.IsOutputLevel)
        {
            return;
        }

        if (pan is { } p)
        {
            var knob = (int)Math.Round((p - Levels.PanMin) / (Levels.PanMax - Levels.PanMin) * (PanTrackWidth - 3));
            var track = new StringBuilder("◀─────▶");
            track[1 + knob] = '●';
            SetAttribute(Fg(Color.Gray));
            AddStr(_panX, y, track.ToString());
            SetAttribute(Normal);
            AddStr(_panX + PanTrackWidth + 1, y, Levels.FormatPan(p).PadRight(PanTextWidth));
        }
        else
        {
            SetAttribute(Fg(Color.DarkGray));
            AddStr(_panX, y, "  off");
        }
    }

    private void DrawBar(double db, int y)
    {
        var filled = (int)Math.Round(Levels.FaderPosition(db) * _barWidth);
        var unityCell = (int)Math.Round(Levels.FaderPosition(0) * _barWidth) - 1;
        for (var i = 0; i < _barWidth; i++)
        {
            Move(_barX + i, y);
            if (i < filled)
            {
                var cellDb = Levels.FaderFloorDb + (i + 0.5) / _barWidth * (Levels.MaxDb - Levels.FaderFloorDb);
                SetAttribute(Fg(cellDb > 0 ? Color.BrightRed : cellDb > -6 ? Color.BrightYellow : Color.BrightGreen));
                AddStr("█");
            }
            else
            {
                SetAttribute(Fg(Color.DarkGray));
                AddStr(i == unityCell ? "┊" : "░");
            }
        }
    }

    private void DrawBottom(int width, int height)
    {
        var y = height - BottomLines;
        SetAttribute(Fg(Color.DarkGray));
        AddStr(0, y, new string('─', width));

        SetAttribute(Normal);
        AddStr(1, y + 1, Fit(SettingsLine(), width - 2));

        if (_session.Message is { } message)
        {
            SetAttribute(Fg(_session.MessageIsError ? Color.BrightRed : Color.BrightGreen));
            AddStr(1, y + 2, Fit(message, width - 2));
        }

        SetAttribute(Fg(Color.Gray));
        const string keys = "↑↓ row  ←→ level  ⇧←→ or , . pan  + add  x remove  m mute  s solo  Tab/1-6 mix  p presets  M R S screens  ? help  q quit";
        const string shortKeys = "←→ level  , . pan  + add  x remove  m mute  s solo  Tab mix  p presets  ? help";
        AddStr(1, y + 3, Fit(keys.Length <= width - 2 ? keys : shortKeys, width - 2));
    }

    private string SettingsLine()
    {
        var row = _session.CurrentRow;
        if (row.IsOutputLevel)
        {
            var (left, right) = _session.OutputLevel;
            return $"{Channels.Label(_session.Pair)} output level: L {Show(left)}, R {Show(right)}. Same setting as the front-panel knob; the last change wins.";

            static string Show(double? db) => db is null ? "unknown" : Levels.FormatDb(db.Value);
        }

        if (_session.SelectedInput is { } input)
        {
            var gain = _session.GainOf(input) is { } g ? Levels.FormatDb(g) : "unknown (front panel)";
            var model = _session.Model;
            return Channels.IsMic(input)
                ? $"{Channels.Label(input)}: gain {gain}   48V {OnOff(model.GetPhantom(input))}   PAD {OnOff(model.GetPad(input))}   [ ] gain  v 48V  a PAD"
                : $"{Channels.Label(input)}: gain {gain}   sens {(model.GetSensitivity(input) == LineSensitivity.Plus4dBu ? "+4 dBu" : "-10 dBV")}   [ ] gain  e sens";
        }

        var source = row.Source!.Value;
        var (outLeft, outRight) = Channels.Outputs(_session.Pair);
        return $"{source.Label} → {Channels.Label(_session.Pair)}: {Channels.Name(outLeft)} {Levels.FormatDb(_session.Model.GetRouteDb(source, outLeft))}, " +
            $"{Channels.Name(outRight)} {Levels.FormatDb(_session.Model.GetRouteDb(source, outRight))}";

        static string OnOff(bool on) => on ? "on" : "off";
    }

    private void DrawPresetPicker(int width, int height)
    {
        var names = _session.PresetNames();
        var lines = new List<string>();
        if (names.Count == 0)
        {
            lines.Add("No presets yet. Press n to save the mixer as one.");
        }

        _presetIndex = Math.Clamp(_presetIndex, 0, Math.Max(0, names.Count - 1));
        for (var i = 0; i < names.Count; i++)
        {
            var active = names[i] == _session.ActivePreset ? "  (active)" : "";
            lines.Add($"{(i == _presetIndex ? "▸ " : "  ")}{names[i]}{active}");
        }

        lines.Add("");
        lines.Add("Enter apply   s save over   n save as new   Esc close");
        DrawBox(width, height, "Presets", lines, highlight: names.Count == 0 ? -1 : _presetIndex);
    }

    private void DrawAddPicker(int width, int height)
    {
        var sources = _session.OffSources;
        var lines = new List<string>();
        _addIndex = Math.Clamp(_addIndex, 0, Math.Max(0, sources.Count - 1));
        if (sources.Count == 0)
        {
            lines.Add("Every source is in this mix already.");
        }

        foreach (var source in sources)
        {
            lines.Add($"{source.Label,-11} {source.Key}{(_session.IsHidden(source) ? "  ~" : "")}");
        }

        lines.Add("");
        lines.Add($"Enter add at {Levels.FormatDb(MixerSession.AddLevelDb)}   Esc close");
        DrawBox(width, height, $"Add to {Channels.Label(_session.Pair)}", lines, highlight: sources.Count == 0 ? -1 : _addIndex, scrollTo: _addIndex);
    }

    private void DrawBox(int width, int height, string title, IReadOnlyList<string> lines, int highlight = -1, int scrollTo = 0)
    {
        var inner = Math.Min(width - 6, Math.Max(title.Length + 4, lines.Max(l => l.Length)) + 2);
        var boxHeight = Math.Min(height - 2, lines.Count + 2);
        var x = (width - inner - 2) / 2;
        var y = (height - boxHeight) / 2;

        // Long lists scroll so that line scrollTo is in view; the last two lines (key help) stay.
        var room = boxHeight - 2;
        if (lines.Count > room && room > 3)
        {
            var listRoom = room - 2;
            var first = Math.Clamp(scrollTo - listRoom + 1, 0, lines.Count - 2 - listRoom);
            highlight -= first;
            lines = [.. lines.Skip(first).Take(listRoom), .. lines.TakeLast(2)];
        }

        SetAttribute(Fg(Color.BrightCyan));
        AddStr(x, y, "┌" + Line($"─ {title} ", inner) + "┐");
        for (var i = 0; i < boxHeight - 2; i++)
        {
            SetAttribute(Fg(Color.BrightCyan));
            AddStr(x, y + 1 + i, "│");
            SetAttribute(i == highlight ? Inverse : Normal);
            AddStr(x + 1, y + 1 + i, Fit(" " + lines[i], inner));
            SetAttribute(Fg(Color.BrightCyan));
            AddStr(x + 1 + inner, y + 1 + i, "│");
        }

        AddStr(x, y + boxHeight - 1, "└" + new string('─', inner) + "┘");
    }

    private static readonly string[] HelpLines =
    [
        "↑ ↓  k j        select a row",
        "← →  - =        level -1 / +1 dB (from off, the first step is -60 dB)",
        "PgDn PgUp       level -6 / +6 dB",
        "0               set the level to 0 dB",
        "⇧← ⇧→  , .      pan left / right",
        "c               pan to centre",
        "m               mute / unmute (remembers the level)",
        "s               solo: turn the other sources in this mix off / back on",
        "+               add a source to this mix",
        "x  Del          remove the source from this mix (+ brings it back",
        "                at the same level and pan)",
        "A               list every source, also those that are off in this mix",
        "Tab ⇧Tab 1-6    switch mix (output pair)",
        "[ ]             input gain down / up (Mic 1, Mic 2, Line 3, Line 4)",
        "v  a  e         48V, PAD (mics), sensitivity (lines)",
        "h  H            hide a channel from the add list / show hidden channels",
        "p               presets: apply, save",
        "M  R  S  D      screens: Mixer, Routing (virtual PipeWire",
        "                devices), Setup (hotplug), DSP (PC mode: EQ,",
        "                width, DIM …); or click them",
        "q  Ctrl+C       quit",
        "",
        "Mouse: click a tab, click or scroll on a bar or the pan.",
        "Output levels and input gains also change on the front panel,",
        "which Linux can't see: they show as unknown until set here.",
        "",
        "Any key closes this.",
    ];

    // Keys

    protected override bool OnKeyDown(Key key)
    {
        try
        {
            if (Unplugged && _mode != Mode.Confirm)
            {
                if (Char(key) is 'q' or 'Q')
                {
                    Quit();
                }

                return true;
            }

            if (_mode == Mode.Mixer && (Char(key) is 'M' or 'R' or 'S' || (Char(key) == 'D' && HasDsp)))
            {
                SwitchScreen(Char(key) switch { 'R' => Screen.Routing, 'S' => Screen.Setup, 'D' => Screen.Dsp, _ => Screen.Mixer });
                return true;
            }

            return _mode switch
            {
                Mode.Mixer => _screen switch
                {
                    Screen.Routing => RoutingKey(key),
                    Screen.Setup => SetupKey(key),
                    Screen.Dsp => DspKey(key),
                    _ => MixerKey(key),
                },
                Mode.EditDevice => EditDeviceKey(key),
                Mode.DescribeDevice => DescribeKey(key),
                Mode.ViewFile => FileViewKey(key),
                Mode.SettingValue => SettingValueKey(key),
                Mode.Presets => PresetKey(key),
                Mode.AddSource => AddKey(key),
                Mode.SaveName => SaveNameKey(key),
                Mode.Confirm => ConfirmKey(key),
                Mode.Help => CloseOverlay(),
                _ => false,
            };
        }
        catch (DeviceGoneException)
        {
            return true; // the redraw below shows that the Babyface is unplugged
        }
        finally
        {
            SetNeedsDraw();
        }
    }

    private bool CloseOverlay()
    {
        _mode = Mode.Mixer;
        return true;
    }

    private bool MixerKey(Key key)
    {
        _session.ClearMessage();
        var ch = Char(key);

        if (key == Key.CursorUp || ch == 'k')
        {
            _session.Selected--;
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _session.Selected++;
        }
        else if (key == Key.Home)
        {
            _session.Selected = 0;
        }
        else if (key == Key.End)
        {
            _session.Selected = _session.Rows.Count - 1;
        }
        else if (key == Key.CursorRight || ch == '=')
        {
            _session.ChangeLevel(MixerSession.LevelStep);
        }
        else if (key == Key.CursorLeft || ch == '-')
        {
            _session.ChangeLevel(-MixerSession.LevelStep);
        }
        else if (key == Key.PageUp)
        {
            _session.ChangeLevel(MixerSession.LevelBigStep);
        }
        else if (key == Key.PageDown)
        {
            _session.ChangeLevel(-MixerSession.LevelBigStep);
        }
        else if (ch == '0')
        {
            _session.SetLevel(0);
        }
        else if (key == Key.CursorRight.WithShift || ch is '.' or '>')
        {
            _session.ChangePan(MixerSession.PanStep);
        }
        else if (key == Key.CursorLeft.WithShift || ch is ',' or '<')
        {
            _session.ChangePan(-MixerSession.PanStep);
        }
        else if (ch == 'c')
        {
            _session.SetPan(0);
        }
        else if (ch == 'm')
        {
            _session.ToggleMute();
        }
        else if (ch == 'x' || key == Key.Delete)
        {
            _session.RemoveSource();
        }
        else if (ch == 's')
        {
            _session.ToggleSolo();
        }
        else if (key == Key.Tab)
        {
            SwitchPair(+1);
        }
        else if (key == Key.Tab.WithShift)
        {
            SwitchPair(-1);
        }
        else if (ch is >= '1' and <= '6')
        {
            var pairs = _session.VisiblePairs;
            if (ch - '1' < pairs.Count)
            {
                _session.Pair = pairs[ch - '1'];
            }
        }
        else if (ch == ']')
        {
            _session.ChangeGain(+1);
        }
        else if (ch == '[')
        {
            _session.ChangeGain(-1);
        }
        else if (ch == 'v')
        {
            AskPhantom();
        }
        else if (ch == 'a')
        {
            _session.TogglePad();
        }
        else if (ch == 'e')
        {
            _session.ToggleSensitivity();
        }
        else if (ch == 'h')
        {
            _session.ToggleHidden();
        }
        else if (ch == 'H')
        {
            _session.ToggleShowHidden();
        }
        else if (ch == '+')
        {
            _addIndex = 0;
            _mode = Mode.AddSource;
        }
        else if (ch == 'A')
        {
            _session.ToggleShowAll();
        }
        else if (ch == 'p')
        {
            var names = _session.PresetNames().ToList();
            _presetIndex = Math.Max(0, _session.ActivePreset is { } active ? names.IndexOf(active) : 0);
            _mode = Mode.Presets;
        }
        else if (ch == '?')
        {
            _mode = Mode.Help;
        }
        else if (ch == 'q' || key == Key.Esc)
        {
            Quit();
        }
        else
        {
            return false;
        }

        return true;
    }

    private void SwitchPair(int direction)
    {
        var pairs = _session.VisiblePairs;
        if (pairs.Count == 0)
        {
            return;
        }

        var index = pairs.ToList().IndexOf(_session.Pair);
        _session.Pair = pairs[((index < 0 ? 0 : index + direction) % pairs.Count + pairs.Count) % pairs.Count];
    }

    private void AskPhantom()
    {
        if (_session.SelectedInput is not { } input || !Channels.IsMic(input))
        {
            _session.TogglePhantom(); // reports why not
            return;
        }

        if (_session.Model.GetPhantom(input))
        {
            _session.TogglePhantom();
            return;
        }

        Confirm($"Turn 48V phantom power on for {Channels.Label(input)}? Only for condenser mics (and DI boxes that need it). " +
            "It can damage ribbon mics, and plugging cables in with 48V on can pop loudly.", _session.TogglePhantom);
    }

    private void Confirm(string text, Action action)
    {
        _confirmText = text;
        _confirmed = action;
        _mode = Mode.Confirm;
    }

    private bool ConfirmKey(Key key)
    {
        var ch = Char(key);
        if (ch is 'y' or 'Y' || key == Key.Enter)
        {
            _mode = Mode.Mixer;
            _confirmed?.Invoke();
        }
        else if (ch is 'n' or 'N' || key == Key.Esc)
        {
            _mode = Mode.Mixer;
            _session.ClearMessage();
        }

        return true;
    }

    private bool PresetKey(Key key)
    {
        var names = _session.PresetNames();
        var ch = Char(key);
        if (key == Key.Esc || ch is 'q' or 'p')
        {
            _mode = Mode.Mixer;
        }
        else if (key == Key.CursorUp || ch == 'k')
        {
            _presetIndex = Math.Max(0, _presetIndex - 1);
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _presetIndex = Math.Min(names.Count - 1, _presetIndex + 1);
        }
        else if (key == Key.Enter && names.Count > 0)
        {
            var name = names[_presetIndex];
            Confirm($"Apply preset \"{name}\"? It sets every route and input switch" +
                (_session.IsDirty ? ", and your unsaved changes are lost." : "."), () => _session.ApplyPreset(name));
        }
        else if (ch == 's' && names.Count > 0)
        {
            var name = names[_presetIndex];
            Confirm($"Save the mixer over preset \"{name}\"?", () => _session.SavePreset(name));
        }
        else if (ch == 'n')
        {
            _input = "";
            _mode = Mode.SaveName;
        }

        return true;
    }

    private bool AddKey(Key key)
    {
        var sources = _session.OffSources;
        var ch = Char(key);
        if (key == Key.Esc || ch is 'q' or '+')
        {
            _mode = Mode.Mixer;
        }
        else if (key == Key.CursorUp || ch == 'k')
        {
            _addIndex = Math.Max(0, _addIndex - 1);
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _addIndex = Math.Min(sources.Count - 1, _addIndex + 1);
        }
        else if (key == Key.Enter && sources.Count > 0)
        {
            _mode = Mode.Mixer;
            _session.ClearMessage();
            _session.AddSource(sources[_addIndex]);
        }

        return true;
    }

    private bool SaveNameKey(Key key)
    {
        if (key == Key.Esc)
        {
            _mode = Mode.Presets;
        }
        else if (key == Key.Enter)
        {
            if (_input.Length == 0)
            {
                return true;
            }

            var name = _input;
            if (_session.PresetNames().Contains(name))
            {
                Confirm($"Preset \"{name}\" exists. Save over it?", () => _session.SavePreset(name));
            }
            else
            {
                _mode = Mode.Mixer;
                _session.SavePreset(name);
            }
        }
        else if (key == Key.Backspace)
        {
            _input = _input.Length > 0 ? _input[..^1] : "";
        }
        else if (Char(key) is var ch and (>= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') && _input.Length < 64)
        {
            _input += ch;
        }
        else if (Char(key) is var upper and >= 'A' and <= 'Z' && _input.Length < 64)
        {
            _input += char.ToLowerInvariant(upper);
        }

        return true;
    }

    /// <summary>The character a key types, or '\0' for keys with Ctrl or Alt and keys that type nothing.</summary>
    private static char Char(Key key)
    {
        if (key.IsCtrl || key.IsAlt)
        {
            return '\0';
        }

        var rune = key.AsRune;
        return rune.Value is > 31 and < 0x10000 ? (char)rune.Value : '\0';
    }

    // Mouse

    protected override bool OnMouseEvent(Mouse mouse)
    {
        if (Unplugged)
        {
            return true;
        }

        try
        {
            return HandleMouse(mouse);
        }
        catch (DeviceGoneException)
        {
            SetNeedsDraw();
            return true;
        }
    }

    private bool HandleMouse(Mouse mouse)
    {
        if (_mode != Mode.Mixer || mouse.Position is not { } position)
        {
            return false;
        }

        var (x, y) = (position.X, position.Y);
        var clicked = mouse.Flags.HasFlag(MouseFlags.LeftButtonPressed) || mouse.Flags.HasFlag(MouseFlags.LeftButtonClicked);
        if (y == 0 && clicked)
        {
            foreach (var (tabX, tabWidth, screen) in _screenTabHits)
            {
                if (x >= tabX && x < tabX + tabWidth)
                {
                    SwitchScreen(screen);
                    SetNeedsDraw();
                    return true;
                }
            }
        }

        if (_screen != Screen.Mixer)
        {
            return false;
        }

        var wheel = mouse.Flags.HasFlag(MouseFlags.WheeledUp) ? 1 : mouse.Flags.HasFlag(MouseFlags.WheeledDown) ? -1 : 0;
        if (!clicked && wheel == 0)
        {
            return false;
        }

        _session.ClearMessage();
        if (y == 1 && clicked)
        {
            foreach (var (tabX, tabWidth, pair) in _tabHits)
            {
                if (x >= tabX && x < tabX + tabWidth)
                {
                    _session.Pair = pair;
                }
            }
        }
        else if (_rowAtLine.TryGetValue(y, out var row))
        {
            _session.Selected = row;
            var onBar = x >= _barX && x < _barX + _barWidth + LevelWidth;
            var onPan = x >= _panX && x < _panX + PanTrackWidth + PanTextWidth + 1;
            if (clicked && x >= _barX && x < _barX + _barWidth)
            {
                _session.SetLevel(Levels.FaderDb((x - _barX + 1.0) / _barWidth, _session.MaxDb));
            }
            else if (clicked && x >= _panX && x < _panX + PanTrackWidth)
            {
                var cell = Math.Clamp(x - _panX - 1, 0, PanTrackWidth - 3);
                _session.SetPan(Levels.PanMin + cell * (Levels.PanMax - Levels.PanMin) / (PanTrackWidth - 3));
            }
            else if (wheel != 0 && onBar)
            {
                _session.ChangeLevel(wheel * MixerSession.LevelStep);
            }
            else if (wheel != 0 && onPan)
            {
                _session.ChangePan(wheel * MixerSession.PanStep);
            }
        }
        else if (wheel != 0)
        {
            _session.Selected -= wheel;
        }

        SetNeedsDraw();
        return true;
    }

    // Text helpers

    private static string Fit(string text, int width) =>
        width <= 0 ? "" : text.Length <= width ? text.PadRight(width) : text[..Math.Max(0, width - 1)] + "…";

    private static string Line(string label, int width) =>
        label.Length >= width ? label[..width] : label + new string('─', width - label.Length);

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = new StringBuilder();
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                yield return line.ToString();
                line.Clear();
            }

            line.Append(line.Length > 0 ? " " : "").Append(word);
        }

        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }
}
