using System.Text.RegularExpressions;
using Bbfmix.Core.Config;

namespace Bbfmix.Core.Presets;

/// <summary>Presets on disk: one <c>&lt;name&gt;.toml</c> per preset in the presets folder.</summary>
public sealed partial class PresetStore(string directory)
{
    public string Directory { get; } = directory;

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex NamePattern();

    /// <summary>Lower-case letters, digits, <c>-</c> and <c>_</c>, starting with a letter or digit.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    public string PathOf(string name)
    {
        if (!IsValidName(name))
        {
            throw new ConfigException($"\"{name}\" is not a valid preset name. Use lower-case letters, digits, - and _.");
        }

        return Path.Combine(Directory, name + ".toml");
    }

    public bool Exists(string name) => File.Exists(PathOf(name));

    public IReadOnlyList<string> List() => System.IO.Directory.Exists(Directory)
        ? [.. System.IO.Directory.EnumerateFiles(Directory, "*.toml")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .Where(IsValidName)
            .Order(StringComparer.Ordinal)]
        : [];

    public Preset Load(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path))
        {
            var known = List();
            throw new ConfigException(known.Count == 0
                ? $"There is no preset \"{name}\" (no presets saved yet; \"bbfmix preset save <name>\" saves one)."
                : $"There is no preset \"{name}\". Presets: {string.Join(", ", known)}.");
        }

        return PresetToml.Parse(File.ReadAllText(path), path);
    }

    public string Save(string name, Preset preset)
    {
        var path = PathOf(name);
        BbfmixPaths.WriteAtomically(path, PresetToml.Write(preset));
        return path;
    }
}
