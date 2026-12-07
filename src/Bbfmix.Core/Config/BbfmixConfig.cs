using System.Text;
using Bbfmix.Core.Devices;
using Bbfmix.Core.PipeWire;

namespace Bbfmix.Core.Config;

/// <summary>Settings from <c>~/.config/bbfmix/config.toml</c>. Every key is optional.</summary>
public sealed record BbfmixConfig
{
    public PanLaw PanLaw { get; init; } = PanLaw.ConstantPower;

    /// <summary>The preset applied on plug-in in class-compliant mode (<c>preset apply --active</c>). Set by <c>preset apply</c>.</summary>
    public string? ActivePreset { get; init; }

    /// <summary>The same for PC mode: each mode keeps its own, so switching modes doesn't carry one over.</summary>
    public string? ActivePresetPc { get; init; }

    public string? ActivePresetFor(DeviceMode mode) => mode == DeviceMode.Pro ? ActivePresetPc : ActivePreset;

    public BbfmixConfig WithActivePreset(DeviceMode mode, string? name) =>
        mode == DeviceMode.Pro ? this with { ActivePresetPc = name } : this with { ActivePreset = name };

    /// <summary>Channel keys the TUI hides (for example <c>adat3</c>, <c>pcm-adat5</c>). Used from M3 on.</summary>
    public IReadOnlyList<string> Hidden { get; init; } = [];

    /// <summary>The virtual PipeWire devices bbfmix generates (M4).</summary>
    public PipeWireProfile PipeWire { get; init; } = new();

    public static BbfmixConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return new BbfmixConfig();
        }

        var reader = new TomlReader(path);
        var table = reader.Parse(File.ReadAllText(path));
        reader.OnlyKeys(table, "the top level", "pan_law", "active_preset", "active_preset_pc", "hidden", "pipewire");

        var panLaw = reader.String(table, "pan_law", "the top level");
        var active = reader.String(table, "active_preset", "the top level");
        if (active is not null && !Presets.PresetStore.IsValidName(active))
        {
            throw reader.Error($"has an invalid active_preset \"{active}\".");
        }

        var activePc = reader.String(table, "active_preset_pc", "the top level");
        if (activePc is not null && !Presets.PresetStore.IsValidName(activePc))
        {
            throw reader.Error($"has an invalid active_preset_pc \"{activePc}\".");
        }

        return new BbfmixConfig
        {
            PanLaw = panLaw is null ? PanLaw.ConstantPower : ParsePanLaw(panLaw) ?? throw reader.Error(
                $"has an unknown pan_law \"{panLaw}\". Use \"constant-power\" or \"balance\"."),
            ActivePreset = active,
            ActivePresetPc = activePc,
            Hidden = reader.StringList(table, "hidden", "the top level"),
            PipeWire = PipeWireProfile.Parse(reader, reader.Table(table, "pipewire", "the top level")),
        };
    }

    public void Save(string path) => BbfmixPaths.WriteAtomically(path, ToToml());

    public string ToToml()
    {
        var text = new StringBuilder();
        text.AppendLine("# bbfmix settings. See docs/SPEC.md for what each key does.");
        text.AppendLine();
        text.AppendLine("# How pan spreads a mono source over a stereo pair: \"constant-power\" (-3 dB per side at centre)");
        text.AppendLine("# or \"balance\" (0 dB per side at centre).");
        text.AppendLine($"pan_law = {TomlText.Quote(FormatPanLaw(PanLaw))}");
        text.AppendLine();
        text.AppendLine("# Applied when the Babyface is plugged in. \"bbfmix preset apply <name>\" sets it, for the");
        text.AppendLine("# USB mode the Babyface is in: active_preset for class-compliant mode, active_preset_pc for PC mode.");
        text.AppendLine(ActivePreset is null ? "# active_preset = \"\"" : $"active_preset = {TomlText.Quote(ActivePreset)}");
        text.AppendLine(ActivePresetPc is null ? "# active_preset_pc = \"\"" : $"active_preset_pc = {TomlText.Quote(ActivePresetPc)}");
        text.AppendLine();
        text.AppendLine("# Channels the interactive mixer hides, e.g. [\"adat3\", \"adat4\", \"pcm-adat3\"].");
        text.AppendLine($"hidden = [{string.Join(", ", Hidden.Select(TomlText.Quote))}]");
        text.AppendLine();
        PipeWire.AppendToml(text);
        return text.ToString();
    }

    public static PanLaw? ParsePanLaw(string text) => text.ToLowerInvariant() switch
    {
        "constant-power" => PanLaw.ConstantPower,
        "balance" => PanLaw.Balance,
        _ => null,
    };

    public static string FormatPanLaw(PanLaw law) => law == PanLaw.Balance ? "balance" : "constant-power";
}
