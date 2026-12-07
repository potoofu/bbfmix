using System.Text;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Config;
using Tomlyn.Model;

namespace Bbfmix.Core.Presets;

/// <summary>Reads and writes presets as TOML. The format is documented in the header of every written file.</summary>
public static class PresetToml
{
    public static string Write(Preset preset)
    {
        var text = new StringBuilder();
        text.AppendLine("""
            # bbfmix preset. Edit freely; "bbfmix preset diff <name>" shows what applying it would change.
            #
            # A preset describes the whole mixer:
            # - Routes not listed under [mixes.<output pair>] are off.
            # - Inputs not listed under [inputs.<input>] get 48V off, PAD off, -10 dBV.
            # - Input gains and output levels can also be changed on the front panel (the last change
            #   wins), so they are only set when listed: "gain = ..." under an input, and
            #   [output_levels]. Otherwise the front-panel setting is kept.
            #
            # Levels are in dB (0 = unity, up to +6). Pan is -100 (left) .. 0 .. 100 (right).
            # Output pairs: main, phones, spdif, adat34, adat56, adat78.
            # Sources: inputs an1, an2, in3, in4, as1, as2, adat3 .. adat8; playback pcm-an1 .. pcm-adat8.
            # In PC mode: an1 .. in4, and the stereo pairs as12, adat34 .. adat78, pcm-an12 .. pcm-adat78,
            # whose pan is a balance.
            """);
        text.AppendLine();

        if (preset.Description is not null)
        {
            text.AppendLine($"description = {TomlText.Quote(preset.Description)}");
        }

        text.AppendLine($"mode = {TomlText.Quote(preset.Mode == DeviceMode.Pro ? "pc" : "class-compliant")}  # the USB mode it was saved in");
        text.AppendLine($"pan_law = {TomlText.Quote(BbfmixConfig.FormatPanLaw(preset.PanLaw))}");
        text.AppendLine();

        text.AppendLine("[device]");
        text.AppendLine($"clock = {TomlText.Quote(preset.Device.Clock == ClockSource.Internal ? "internal" : "autosync")}");
        text.AppendLine($"spdif_optical = {TomlText.Bool(preset.Device.SpdifOptical)}");
        text.AppendLine($"spdif_pro = {TomlText.Bool(preset.Device.SpdifPro)}");
        text.AppendLine($"spdif_emphasis = {TomlText.Bool(preset.Device.SpdifEmphasis)}");

        foreach (var input in Preset.ConfigurableInputs)
        {
            if (!preset.Inputs.TryGetValue(input, out var settings))
            {
                continue;
            }

            text.AppendLine();
            text.AppendLine($"[inputs.{Channels.Key(input)}]  # {Channels.Label(input)}");
            text.AppendLine(settings.GainDb is { } gain
                ? $"gain = {TomlText.Number(gain)}"
                : "# gain = 0.0  # not set by this preset: the front-panel gain is kept. Uncomment to set it.");
            if (Channels.IsMic(input))
            {
                text.AppendLine($"phantom = {TomlText.Bool(settings.Phantom == true)}");
                text.AppendLine($"pad = {TomlText.Bool(settings.Pad == true)}");
            }
            else
            {
                text.AppendLine($"sens = {TomlText.Quote(settings.Sensitivity switch
                {
                    LineSensitivity.Plus4dBu => "+4dbu",
                    LineSensitivity.Boost => "boost",
                    _ => "-10dbv",
                })}");
            }
        }

        foreach (var pair in Channels.AllPairs)
        {
            if (!preset.Mixes.TryGetValue(pair, out var mix) || mix.Count == 0)
            {
                continue;
            }

            text.AppendLine();
            text.AppendLine($"[mixes.{Channels.Key(pair)}]  # {Channels.Label(pair)}");
            foreach (var source in Channels.AllSources.Concat(Channels.AllStereoSources).Where(mix.ContainsKey))
            {
                var m = mix[source];
                var level = double.IsNegativeInfinity(m.LevelDb) ? "\"off\"" : TomlText.Number(m.LevelDb);
                text.AppendLine($"{source.Key} = {{ level = {level}, pan = {TomlText.Number(m.Pan)} }}  # {source.Label}");
            }
        }

        if (preset.Settings.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("# Settings of this USB mode that differ from the driver's defaults (EQ, width, DIM …).");
            text.AppendLine("[settings]");
            foreach (var (key, value) in preset.Settings.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                text.AppendLine($"{key} = {TomlText.Quote(value)}");
            }
        }

        if (preset.OutputLevels.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("[output_levels]");
            foreach (var (output, db) in preset.OutputLevels.OrderBy(kv => kv.Key))
            {
                text.AppendLine($"{Channels.Key(output)} = {TomlText.Number(db)}");
            }
        }

        return text.ToString();
    }

    public static Preset Parse(string text, string source)
    {
        var r = new TomlReader(source);
        var root = r.Parse(text);
        r.OnlyKeys(root, "the top level", "description", "mode", "pan_law", "device", "inputs", "mixes", "output_levels", "settings");

        var panLawText = r.String(root, "pan_law", "the top level");
        var panLaw = panLawText is null
            ? PanLaw.ConstantPower
            : BbfmixConfig.ParsePanLaw(panLawText) ?? throw r.Error($"has an unknown pan_law \"{panLawText}\".");

        var mode = r.String(root, "mode", "the top level")?.ToLowerInvariant() switch
        {
            null or "class-compliant" or "cc" => DeviceMode.ClassCompliant,
            "pc" => DeviceMode.Pro,
            var other => throw r.Error($"has an unknown mode \"{other}\". Use \"class-compliant\" or \"pc\"."),
        };

        return new Preset
        {
            Description = r.String(root, "description", "the top level"),
            Mode = mode,
            PanLaw = panLaw,
            Device = ParseDevice(r, r.Table(root, "device", "the top level")),
            Inputs = ParseInputs(r, r.Table(root, "inputs", "the top level")),
            Mixes = ParseMixes(r, r.Table(root, "mixes", "the top level")),
            OutputLevels = ParseOutputLevels(r, r.Table(root, "output_levels", "the top level")),
            Settings = ParseSettings(r, r.Table(root, "settings", "the top level")),
        };
    }

    private static DeviceSettings ParseDevice(TomlReader r, TomlTable? table)
    {
        if (table is null)
        {
            return new DeviceSettings();
        }

        const string where = "[device]";
        r.OnlyKeys(table, where, "clock", "spdif_optical", "spdif_pro", "spdif_emphasis");
        var clock = r.String(table, "clock", where)?.ToLowerInvariant() switch
        {
            null or "autosync" => ClockSource.AutoSync,
            "internal" => ClockSource.Internal,
            var other => throw r.Error($"has an unknown clock \"{other}\" in {where}. Use \"autosync\" or \"internal\"."),
        };

        return new DeviceSettings(
            clock,
            r.Bool(table, "spdif_optical", where) ?? false,
            r.Bool(table, "spdif_pro", where) ?? false,
            r.Bool(table, "spdif_emphasis", where) ?? false);
    }

    private static Dictionary<Input, InputSettings> ParseInputs(TomlReader r, TomlTable? table)
    {
        var inputs = new Dictionary<Input, InputSettings>();
        if (table is null)
        {
            return inputs;
        }

        foreach (var key in table.Keys)
        {
            if (!Channels.TryParseInput(key, out var input) || !Channels.HasGain(input))
            {
                throw r.Error($"has [inputs.{key}], but only an1, an2, in3 and in4 have settings.");
            }

            var where = $"[inputs.{key}]";
            var settings = r.Table(table, key, "[inputs]")!;
            var gain = r.Number(settings, "gain", where);
            var max = Channels.IsMic(input) ? Levels.MicGainMax : Levels.LineGainMax / 2.0;
            if (gain is < 0 || gain > max)
            {
                throw r.Error($"has gain {gain} in {where}; it must be 0..{max}.");
            }

            if (Channels.IsMic(input))
            {
                r.OnlyKeys(settings, where, "gain", "phantom", "pad");
                inputs[input] = new InputSettings(gain, Phantom: r.Bool(settings, "phantom", where) ?? false, Pad: r.Bool(settings, "pad", where) ?? false);
            }
            else
            {
                r.OnlyKeys(settings, where, "gain", "sens");
                var sens = r.String(settings, "sens", where)?.ToLowerInvariant() switch
                {
                    null or "-10dbv" => LineSensitivity.Minus10dBV,
                    "+4dbu" => LineSensitivity.Plus4dBu,
                    "boost" => LineSensitivity.Boost,
                    var other => throw r.Error($"has an unknown sens \"{other}\" in {where}. Use \"-10dbv\", \"+4dbu\" or (PC mode) \"boost\"."),
                };
                inputs[input] = new InputSettings(gain, Sensitivity: sens);
            }
        }

        return inputs;
    }

    private static Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>> ParseMixes(TomlReader r, TomlTable? table)
    {
        var mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>();
        if (table is null)
        {
            return mixes;
        }

        foreach (var key in table.Keys)
        {
            if (!Channels.TryParseOutputTarget(key, out var target) || !target.IsPair)
            {
                throw r.Error($"has [mixes.{key}], but mixes are per output pair: main, phones, spdif, adat34, adat56, adat78.");
            }

            var pair = Channels.PairOf(target.Left);
            if (mixes.ContainsKey(pair))
            {
                throw r.Error($"lists the {Channels.Label(pair)} mix twice.");
            }

            var where = $"[mixes.{key}]";
            var entries = r.Table(table, key, "[mixes]")!;
            var mix = new Dictionary<Source, Mix>();
            foreach (var sourceKey in entries.Keys)
            {
                if (!Channels.TryParseSource(sourceKey, out var source))
                {
                    throw r.Error($"has an unknown source \"{sourceKey}\" in {where}.");
                }

                if (mix.ContainsKey(source))
                {
                    throw r.Error($"lists {source.Key} twice in {where}.");
                }

                var entryWhere = $"{where} {sourceKey}";
                var entry = r.Table(entries, sourceKey, where)!;
                r.OnlyKeys(entry, entryWhere, "level", "pan");
                var level = entry.TryGetValue("level", out var levelValue) && levelValue is string s && s == "off"
                    ? double.NegativeInfinity
                    : r.Number(entry, "level", entryWhere) ?? throw r.Error($"needs a level in {entryWhere}.");
                if (level > Levels.MaxDb + 0.01)
                {
                    throw r.Error($"has level {level} in {entryWhere}; the maximum is +6 dB.");
                }

                var pan = r.Number(entry, "pan", entryWhere) ?? 0;
                if (pan < Levels.PanMin || pan > Levels.PanMax)
                {
                    throw r.Error($"has pan {pan} in {entryWhere}; it must be -100..100.");
                }

                mix[source] = new Mix(level, pan);
            }

            mixes[pair] = mix;
        }

        return mixes;
    }

    private static Dictionary<Output, double> ParseOutputLevels(TomlReader r, TomlTable? table)
    {
        var levels = new Dictionary<Output, double>();
        if (table is null)
        {
            return levels;
        }

        foreach (var key in table.Keys)
        {
            if (!Channels.TryParseOutputTarget(key, out var target))
            {
                throw r.Error($"has an unknown output \"{key}\" in [output_levels].");
            }

            var db = r.Number(table, key, "[output_levels]")!.Value;
            if (db > Levels.MaxDb + 0.01)
            {
                throw r.Error($"has level {db} for {key} in [output_levels]; the maximum is +6 dB.");
            }

            foreach (var output in target.All)
            {
                levels[output] = db;
            }
        }

        return levels;
    }

    // The values are checked when the preset is used: only the device knows its settings.
    private static Dictionary<string, string> ParseSettings(TomlReader r, TomlTable? table)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in table ?? new TomlTable())
        {
            settings[key] = value switch
            {
                string text => text,
                bool on => on ? "on" : "off",
                long or double => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!,
                _ => throw r.Error($"has a value for {key} in [settings] that is not text, a number or true/false."),
            };
        }

        return settings;
    }
}
