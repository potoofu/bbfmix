using Bbfmix.Core.Devices;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;

namespace Bbfmix.Tui;

/// <summary>
/// The DSP screen: the mode's own settings (PC mode's EQ, low cut, trim, width, DIM, mono,
/// loopback), one per line under its group. Only there when the mode has such settings.
/// </summary>
internal sealed partial class MixerView
{
    private int _dspIndex;
    private int _dspScroll;

    private bool HasDsp => _session.Model.Settings.Count > 0;

    private IReadOnlyList<DeviceSetting> DspSettings => _session.Model.Settings;

    private void DrawDsp(int width, int height)
    {
        var settings = DspSettings;
        _dspIndex = Math.Clamp(_dspIndex, 0, settings.Count - 1);

        // Lines: a heading per group, then its settings. Remember the selected line to scroll to it.
        var lines = new List<(string Text, Color Color, bool Selected)>();
        var selectedLine = 0;
        string? group = null;
        var labelWidth = settings.Max(s => s.Label.Length) + 2;
        for (var i = 0; i < settings.Count; i++)
        {
            var setting = settings[i];
            if (setting.Group != group)
            {
                if (group is not null)
                {
                    lines.Add(("", Color.White, false));
                }

                group = setting.Group;
                lines.Add((group.ToUpperInvariant(), Color.BrightCyan, false));
            }

            var raw = _session.Model.GetSetting(setting);
            var label = (setting.Label + (setting.Unverified ? " *" : "")).PadRight(labelWidth);
            var value = setting.Format(raw).PadRight(14);
            if (i == _dspIndex)
            {
                selectedLine = lines.Count;
            }

            lines.Add(($"  {label}{value}{setting.Key}", raw == setting.Default ? Color.Gray : Color.White, i == _dspIndex));
        }

        var top = TopLines;
        var room = height - top - BottomLines;
        if (selectedLine < _dspScroll)
        {
            _dspScroll = Math.Max(0, selectedLine - 1); // keep the group heading in view
        }
        else if (selectedLine >= _dspScroll + room)
        {
            _dspScroll = selectedLine - room + 1;
        }

        _dspScroll = Math.Clamp(_dspScroll, 0, Math.Max(0, lines.Count - room));
        for (var i = 0; i < room && _dspScroll + i < lines.Count; i++)
        {
            var (text, color, selected) = lines[_dspScroll + i];
            SetAttribute(selected ? Inverse : Fg(color));
            AddStr(1, top + i, Fit(text, width - 2));
        }

        SetAttribute(Fg(Color.DarkGray));
        if (_dspScroll > 0)
        {
            AddStr(width - 2, top, "▲");
        }

        if (_dspScroll + room < lines.Count)
        {
            AddStr(width - 2, top + room - 1, "▼");
        }

        var y = height - BottomLines;
        AddStr(0, y, new string('─', width));
        if (_session.Message is { } message)
        {
            SetAttribute(Fg(_session.MessageIsError ? Color.BrightRed : Color.BrightGreen));
            AddStr(1, y + 1, Fit(message, width - 2));
        }

        SetAttribute(Fg(Color.DarkGray));
        AddStr(1, y + 2, Fit("Grey: the driver's default.  * what the value means is the driver's, not checked on the unit yet.", width - 2));
        SetAttribute(Fg(Color.Gray));
        AddStr(1, y + 3, Fit("↑↓ select  ← → change  PgUp PgDn big steps  Enter toggle  0 default  M R S D screens  ? help  q quit", width - 2));
    }

    private bool DspKey(Key key)
    {
        _session.ClearMessage();
        var ch = Char(key);
        var settings = DspSettings;
        var setting = settings[Math.Clamp(_dspIndex, 0, settings.Count - 1)];
        var raw = _session.Model.GetSetting(setting);

        if (key == Key.CursorUp || ch == 'k')
        {
            _dspIndex = Math.Max(0, _dspIndex - 1);
        }
        else if (key == Key.CursorDown || ch == 'j')
        {
            _dspIndex = Math.Min(settings.Count - 1, _dspIndex + 1);
        }
        else if (key == Key.CursorRight || ch == '=' || ch == '.')
        {
            _session.SetSetting(setting, setting.Stepped(raw, 1));
        }
        else if (key == Key.CursorLeft || ch == '-' || ch == ',')
        {
            _session.SetSetting(setting, setting.Stepped(raw, -1));
        }
        else if (key == Key.PageUp)
        {
            _session.SetSetting(setting, setting.Stepped(raw, 1, big: true));
        }
        else if (key == Key.PageDown)
        {
            _session.SetSetting(setting, setting.Stepped(raw, -1, big: true));
        }
        else if (key == Key.Enter || ch == ' ')
        {
            if (setting.Kind != SettingKind.Number)
            {
                _session.SetSetting(setting, setting.Stepped(raw, 1));
            }
        }
        else if (ch == '0')
        {
            _session.SetSetting(setting, setting.Default);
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
