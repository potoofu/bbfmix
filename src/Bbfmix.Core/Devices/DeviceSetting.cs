using System.Globalization;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Devices;

public enum SettingKind
{
    /// <summary>On or off.</summary>
    Switch,

    /// <summary>One of <see cref="DeviceSetting.Items"/>.</summary>
    Choice,

    /// <summary>A number from <see cref="DeviceSetting.Min"/> to <see cref="DeviceSetting.Max"/> (raw), shown scaled.</summary>
    Number,
}

/// <summary>
/// A setting that only some modes have, such as PC mode's EQ, width or DIM: one control with one
/// value. The mode's device lists them (<see cref="IMixerDevice.Settings"/>); everything else
/// (commands, presets, the interactive mixer) handles them through this description alone.
/// </summary>
/// <param name="Key">The name in commands and preset files, such as <c>an1-eq1-gain</c> or <c>dim</c>.</param>
/// <param name="Group">Where the setting is listed, such as "AN1 Mic 1" or "Monitor".</param>
/// <param name="Label">The setting in words within its group, such as "EQ band 1 gain".</param>
/// <param name="Default">The raw value the driver starts with. A preset that doesn't list the setting sets this.</param>
public sealed record DeviceSetting(string Key, string Group, string Label, SettingKind Kind, ControlId Control, long Default)
{
    /// <summary>Raw range, for numbers.</summary>
    public long Min { get; init; }

    public long Max { get; init; } = 1;

    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>A raw step is this much of <see cref="Unit"/>: 0.1 for gains in tenths of a dB.</summary>
    public double Scale { get; init; } = 1;

    /// <summary>"dB", "Hz", "%", or empty.</summary>
    public string Unit { get; init; } = "";

    /// <summary>Show a + before positive values (gains, trims).</summary>
    public bool Signed { get; init; }

    /// <summary>Raw steps for ← → and for Shift (or PgUp/PgDn).</summary>
    public long Step { get; init; } = 1;

    public long BigStep { get; init; } = 10;

    /// <summary>Frequencies: step by fractions of an octave instead of fixed amounts.</summary>
    public bool Octaves { get; init; }

    /// <summary>True when the meaning of the raw value is the driver's, not confirmed on the unit.</summary>
    public bool Unverified { get; init; }

    /// <summary>
    /// False for something that describes the unit as it is now rather than how it should be set up:
    /// presets neither save it nor change it.
    /// </summary>
    public bool InPresets { get; init; } = true;

    /// <summary>How to find the right value, when the label can't say it; otherwise empty.</summary>
    public string Hint { get; init; } = "";

    private int Decimals => Scale >= 1 ? 0 : (int)Math.Ceiling(-Math.Log10(Scale) - 1e-9);

    /// <summary>The value in words: "on", "Bell", "+3.0 dB", "1200 Hz".</summary>
    public string Format(long raw) => Kind switch
    {
        SettingKind.Switch => raw != 0 ? "on" : "off",
        SettingKind.Choice => raw >= 0 && raw < Items.Count ? Items[(int)raw] : raw.ToString(CultureInfo.InvariantCulture),
        _ => FormatNumber(raw),
    };

    private string FormatNumber(long raw)
    {
        var value = raw * Scale;
        var text = value.ToString("F" + Decimals, CultureInfo.InvariantCulture);
        if (Signed && value > 0)
        {
            text = "+" + text;
        }

        return Unit.Length == 0 ? text : Unit == "%" ? text + "%" : $"{text} {Unit}";
    }

    /// <summary>
    /// Reads a value as a user or a preset file writes it: on/off (also true/false, 1/0), an item
    /// (case and spaces ignored), or a number with or without its unit ("3", "+3 dB", "1.2k", "80hz").
    /// </summary>
    public bool TryParse(string text, out long raw)
    {
        raw = 0;
        var compact = new string([.. text.Where(c => !char.IsWhiteSpace(c))]).ToLowerInvariant();
        switch (Kind)
        {
            case SettingKind.Switch:
                raw = compact is "on" or "true" or "1" or "yes" ? 1 : 0;
                return compact is "on" or "true" or "1" or "yes" or "off" or "false" or "0" or "no";

            case SettingKind.Choice:
                for (var i = 0; i < Items.Count; i++)
                {
                    if (new string([.. Items[i].Where(c => !char.IsWhiteSpace(c))]).Equals(compact, StringComparison.OrdinalIgnoreCase))
                    {
                        raw = i;
                        return true;
                    }
                }

                return false;
        }

        var unit = Unit.ToLowerInvariant();
        if (unit.Length > 0 && compact.EndsWith(unit, StringComparison.Ordinal))
        {
            compact = compact[..^unit.Length];
        }

        var factor = 1.0;
        if (unit == "hz" && compact.EndsWith('k'))
        {
            (compact, factor) = (compact[..^1], 1000);
        }

        if (!double.TryParse(compact, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
        {
            return false;
        }

        raw = (long)Math.Round(value * factor / Scale, MidpointRounding.AwayFromZero);
        return raw >= Min && raw <= Max;
    }

    /// <summary>What the value can be, for error messages: "on or off", "-65 dB to +6 dB".</summary>
    public string Range => Kind switch
    {
        SettingKind.Switch => "on or off",
        SettingKind.Choice => string.Join(", ", Items),
        _ => $"{Format(Min)} to {Format(Max)}",
    };

    /// <summary>The value one step up or down (<paramref name="direction"/> ±1): toggles, cycles, or steps.</summary>
    public long Stepped(long raw, int direction, bool big = false)
    {
        switch (Kind)
        {
            case SettingKind.Switch:
                return raw != 0 ? 0 : 1;
            case SettingKind.Choice:
                return Items.Count == 0 ? raw : ((raw + direction) % Items.Count + Items.Count) % Items.Count;
        }

        long next;
        if (Octaves)
        {
            // A twelfth of an octave, or a third with big steps; up from 0 starts at 20 Hz.
            var factor = Math.Pow(2, big ? 1.0 / 3 : 1.0 / 12);
            const long lowest = 20;
            next = direction > 0
                ? raw < lowest ? lowest : Math.Max(raw + 1, (long)Math.Round(raw * factor))
                : raw <= lowest ? Min : Math.Min(raw - 1, (long)Math.Round(raw / factor));
            if (direction < 0 && raw > lowest && next < lowest)
            {
                next = lowest;
            }
        }
        else
        {
            next = raw + direction * (big ? BigStep : Step);
        }

        return Math.Clamp(next, Min, Max);
    }
}
