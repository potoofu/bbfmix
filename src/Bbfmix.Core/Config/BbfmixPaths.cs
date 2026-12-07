using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Config;

/// <summary>Where bbfmix keeps its files. Follows the XDG base directory spec.</summary>
public sealed record BbfmixPaths(string ConfigDir, string StateDir)
{
    public string ConfigFile => Path.Combine(ConfigDir, "config.toml");

    public string PresetsDir => Path.Combine(ConfigDir, "presets");

    public string SyncFile => Path.Combine(StateDir, "sync.json");

    /// <summary>The simulated mixer's own sync record, so <c>--fake</c> never touches the real one.</summary>
    public string FakeSyncFile => Path.Combine(StateDir, "fake-sync.json");

    public string FakeMixerFile => Path.Combine(StateDir, "fake-mixer.json");

    /// <summary>The simulated Babyface in PC mode (<c>--fake-pc</c>): controls that differ from the driver's defaults.</summary>
    public string FakePcMixerFile => Path.Combine(StateDir, "fake-mixer-pc.json");

    /// <summary><c>$XDG_CONFIG_HOME/bbfmix</c> and <c>$XDG_STATE_HOME/bbfmix</c>, with the usual fallbacks.</summary>
    public static BbfmixPaths FromEnvironment()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new BbfmixPaths(
            Path.Combine(Xdg("XDG_CONFIG_HOME", Path.Combine(home, ".config")), "bbfmix"),
            Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(home, ".local", "state")), "bbfmix"));

        static string Xdg(string variable, string fallback)
        {
            var value = Environment.GetEnvironmentVariable(variable);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }
    }

    /// <summary>Writes a file atomically: to a temporary file first, then renamed over the target.</summary>
    public static void WriteAtomically(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, contents);
        File.Move(temp, path, overwrite: true);
        Log.Info($"Wrote {path}");
    }
}
