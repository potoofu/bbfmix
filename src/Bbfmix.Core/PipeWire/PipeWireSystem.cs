using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.PipeWire;

/// <summary>Thrown when PipeWire can't be asked or the Babyface isn't set up in it as needed.</summary>
public sealed class PipeWireException(string message) : Exception(message);

/// <summary>
/// What bbfmix needs from the running PipeWire, and where its config lives. Reads the graph with
/// <c>pw-dump</c>; the parsing is separate so it can be tested.
/// </summary>
public static partial class PipeWireSystem
{
    /// <summary><c>$XDG_CONFIG_HOME/pipewire/pipewire.conf.d</c>.</summary>
    public static string ConfigDir
    {
        get
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config))
            {
                config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            }

            return Path.Combine(config, "pipewire", "pipewire.conf.d");
        }
    }

    public static string ConfigFile => Path.Combine(ConfigDir, PipeWireConfig.FileName);

    /// <summary>Finds the Babyface's nodes in the running PipeWire.</summary>
    public static BabyfaceNodes FindBabyface() => FindBabyface(RunPwDump());

    /// <summary>The names of all nodes in <c>pw-dump</c> output.</summary>
    public static IReadOnlySet<string> RunningNodeNames(string pwDumpJson) =>
        NodeIds(pwDumpJson).Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>The id of each node in <c>pw-dump</c> output, by node name.</summary>
    public static IReadOnlyDictionary<string, int> NodeIds(string pwDumpJson)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(pwDumpJson);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Node"
                && item.TryGetProperty("info", out var info) && info.TryGetProperty("props", out var props)
                && props.TryGetProperty("node.name", out var name) && name.GetString() is { } nodeName
                && item.TryGetProperty("id", out var id) && id.TryGetInt32(out var nodeId))
            {
                ids[nodeName] = nodeId;
            }
        }

        return ids;
    }

    /// <summary>
    /// The names of a node's input ports in <c>pw-dump</c> output, by channel (AUX0 …). The name is
    /// <c>playback_AUX2</c>, or <c>playback_PH3</c> with the PC-mode driver's WirePlumber rule
    /// (<c>node.channel-names</c>), which leaves the channel as it is.
    /// </summary>
    public static IReadOnlyDictionary<string, string> InputPortNames(string pwDumpJson, string nodeName)
    {
        var ports = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!NodeIds(pwDumpJson).TryGetValue(nodeName, out var node))
        {
            return ports;
        }

        using var doc = JsonDocument.Parse(pwDumpJson);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Port"
                && item.TryGetProperty("info", out var info) && info.TryGetProperty("props", out var props)
                && props.TryGetProperty("node.id", out var id) && id.TryGetInt32(out var nodeId) && nodeId == node
                && props.TryGetProperty("port.direction", out var direction) && direction.GetString() == "in"
                && props.TryGetProperty("audio.channel", out var channel) && channel.GetString() is { } channelName
                && props.TryGetProperty("port.name", out var name) && name.GetString() is { } portName)
            {
                ports[channelName] = portName;
            }
        }

        return ports;
    }

    /// <summary>
    /// Finds the Babyface's playback and capture nodes in <c>pw-dump</c> output. They must be in the
    /// "Pro Audio" profile, where the 12 channels are AUX0 .. AUX11; other profiles have fewer and
    /// differently named channels.
    /// </summary>
    public static BabyfaceNodes FindBabyface(string pwDumpJson)
    {
        var names = new List<string>();
        using (var doc = JsonDocument.Parse(pwDumpJson))
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Node"
                    && item.TryGetProperty("info", out var info) && info.TryGetProperty("props", out var props)
                    && props.TryGetProperty("node.name", out var name) && name.GetString() is { } nodeName
                    && BabyfacePattern().IsMatch(nodeName))
                {
                    names.Add(nodeName);
                }
            }
        }

        if (names.Count == 0)
        {
            throw new PipeWireException("The Babyface Pro isn't in PipeWire: it is unplugged, or PipeWire is still starting.");
        }

        var playback = names.FirstOrDefault(n => n.StartsWith("alsa_output.", StringComparison.Ordinal) && n.Contains(".pro-output-", StringComparison.Ordinal));
        var capture = names.FirstOrDefault(n => n.StartsWith("alsa_input.", StringComparison.Ordinal) && n.Contains(".pro-input-", StringComparison.Ordinal));
        if (playback is null || capture is null)
        {
            throw new PipeWireException(
                $"The Babyface is not in the \"Pro Audio\" profile (found {string.Join(", ", names)}). " +
                "bbfmix needs it for the AUX0 .. AUX11 channels: pick \"Pro Audio\" for the Babyface in pavucontrol, or run " +
                "\"wpctl set-profile <device id> <pro-audio profile index>\".");
        }

        return new BabyfaceNodes(playback, capture);
    }

    [GeneratedRegex(@"^alsa_(output|input)\.usb-RME_Babyface_Pro")]
    private static partial Regex BabyfacePattern();

    internal static string RunPwDump()
    {
        Log.Debug("run: pw-dump");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("pw-dump")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            }) ?? throw new PipeWireException("Could not start pw-dump.");
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill();
                throw new PipeWireException("pw-dump did not answer within 10 seconds. Is PipeWire running?");
            }

            if (process.ExitCode != 0)
            {
                throw new PipeWireException($"pw-dump failed: {process.StandardError.ReadToEnd().Trim()}");
            }

            return output.Result;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new PipeWireException("pw-dump was not found. Is PipeWire installed?");
        }
    }

    /// <summary>
    /// Node names that another file in <paramref name="configDir"/> also creates. PipeWire would
    /// make both, so the old file has to go first (during the migration from hand-written files).
    /// </summary>
    public static IReadOnlyList<(string File, string NodeName)> Conflicts(string configDir, IEnumerable<string> nodeNames)
    {
        if (!Directory.Exists(configDir))
        {
            return [];
        }

        var wanted = nodeNames.ToHashSet(StringComparer.Ordinal);
        var conflicts = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(configDir, "*.conf").Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(file) == PipeWireConfig.FileName)
            {
                continue;
            }

            foreach (var line in File.ReadLines(file))
            {
                var code = line.Split('#', 2)[0];
                var match = NodeNameLine().Match(code);
                if (match.Success && wanted.Contains(match.Groups[1].Value))
                {
                    conflicts.Add((Path.GetFileName(file), match.Groups[1].Value));
                }
            }
        }

        return conflicts;
    }

    [GeneratedRegex("""node\.name\s*[=:]\s*"?([A-Za-z0-9_.\-]+)"?""")]
    private static partial Regex NodeNameLine();

    /// <summary>Every node name a profile creates, for <see cref="Conflicts"/>.</summary>
    public static IEnumerable<string> NodeNames(PipeWireProfile profile) =>
        profile.Sinks.Select(s => s.NodeName).Concat(profile.Sources.SelectMany(s => new[] { s.NodeName, s.MixerNodeName }));
}
