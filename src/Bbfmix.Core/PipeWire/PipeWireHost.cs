using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.PipeWire;

/// <summary>The running PipeWire and the system around it, as bbfmix needs them. Faked in tests.</summary>
public interface IPipeWireHost
{
    /// <summary>The <c>pipewire.conf.d</c> folder.</summary>
    string ConfigDir { get; }

    /// <summary><c>pw-dump</c> output.</summary>
    string Dump();

    /// <summary>
    /// The PipeWire systemd user units that are loaded and running, of
    /// <see cref="PipeWireSetup.KnownServices"/>, in that order. Empty without systemd.
    /// </summary>
    IReadOnlyList<string> RunningServices();

    /// <summary>A PulseAudio server (normally pipewire-pulse) is listening for apps.</summary>
    bool HasPulseServer();

    /// <summary>pipewire-jack is installed (its <c>pw-jack</c> wrapper is on the path).</summary>
    bool HasJackLayer();

    /// <summary>Restarts these systemd user units. Interrupts all audio briefly.</summary>
    void Restart(IReadOnlyList<string> services);

    /// <summary>
    /// Sets the configured default sink or source in PipeWire's "default" metadata, as
    /// <c>wpctl set-default</c> and pavucontrol do; the session manager follows and saves it.
    /// </summary>
    void SetDefault(bool isSink, string nodeName);

    /// <summary>Waits a little, while PipeWire starts up.</summary>
    void Pause();
}

/// <summary>
/// What of PipeWire is there, and so which of bbfmix's PipeWire features can work. bbfmix needs
/// PipeWire and a session manager (WirePlumber) for its virtual devices; systemd only for
/// restarting PipeWire. The PulseAudio and JACK layers are only for apps, never for bbfmix.
/// </summary>
public sealed partial record PipeWireSetup(
    string? PipeWireProblem,
    string? SessionManager,
    IReadOnlyList<string> Services,
    bool PulseServer,
    bool JackLayer)
{
    /// <summary>The units bbfmix restarts when they run, in this order.</summary>
    public static readonly IReadOnlyList<string> KnownServices = ["pipewire.service", "wireplumber.service", "pipewire-pulse.service"];

    public bool IsRunning => PipeWireProblem is null;

    /// <summary>The generated devices get created and connected: PipeWire loads them, the session manager links them.</summary>
    public bool CanUseDevices => IsRunning && SessionManager is not null;

    public bool CanRestart => Services.Contains("pipewire.service");

    public bool CanSetDefaults => CanUseDevices;

    /// <summary>Why the virtual devices won't work, or null.</summary>
    public string? DevicesProblem =>
        PipeWireProblem
        ?? (SessionManager is null
            ? "No PipeWire session manager is running (WirePlumber), so nothing would connect the virtual devices."
            : null);

    /// <summary>Why bbfmix can't restart PipeWire, or null.</summary>
    public string? RestartProblem =>
        CanRestart ? null
        : "PipeWire doesn't run as a systemd user service here. Restart it the way your system does, then set the defaults (\"bbfmix pw defaults\", or D on the Routing screen).";

    /// <summary>Asks the system. Takes <c>pw-dump</c> output when the caller already has it.</summary>
    public static PipeWireSetup Detect(IPipeWireHost host, string? dump = null)
    {
        string? problem = null;
        string? manager = null;
        try
        {
            dump ??= host.Dump();
            manager = SessionManagerIn(dump);
        }
        catch (Exception ex) when (ex is PipeWireException or IOException or JsonException)
        {
            problem = ex.Message;
        }

        return new PipeWireSetup(problem, manager, host.RunningServices(), host.HasPulseServer(), host.HasJackLayer());
    }

    /// <summary>The session manager connected to PipeWire, from its client in <c>pw-dump</c> output.</summary>
    public static string? SessionManagerIn(string pwDumpJson)
    {
        using var doc = JsonDocument.Parse(pwDumpJson);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Client"
                && item.TryGetProperty("info", out var info) && info.TryGetProperty("props", out var props))
            {
                var binary = props.TryGetProperty("application.process.binary", out var b) ? b.GetString() : null;
                var name = props.TryGetProperty("application.name", out var n) ? n.GetString() : null;
                if (binary == "wireplumber" || name?.StartsWith("WirePlumber", StringComparison.Ordinal) == true)
                {
                    return "WirePlumber";
                }

                if (binary == "pipewire-media-session")
                {
                    return "pipewire-media-session";
                }
            }
        }

        return null;
    }
}

public sealed class SystemPipeWireHost : IPipeWireHost
{
    public string ConfigDir => PipeWireSystem.ConfigDir;

    public string Dump() => PipeWireSystem.RunPwDump();

    public IReadOnlyList<string> RunningServices()
    {
        try
        {
            var result = SystemCommands.Run("systemctl", ["--user", "show", "-p", "LoadState,ActiveState", .. PipeWireSetup.KnownServices]);
            return result.Ok ? ParseRunningServices(result.Output) : [];
        }
        catch (IOException)
        {
            return []; // no systemctl
        }
    }

    /// <summary>
    /// Reads <c>systemctl --user show -p LoadState,ActiveState</c> for <see cref="PipeWireSetup.KnownServices"/>:
    /// one block of KEY=value lines per unit, in order, separated by empty lines.
    /// </summary>
    internal static IReadOnlyList<string> ParseRunningServices(string output)
    {
        var blocks = output.Replace("\r", "").Trim().Split("\n\n");
        var running = new List<string>();
        for (var i = 0; i < PipeWireSetup.KnownServices.Count && i < blocks.Length; i++)
        {
            var values = blocks[i].Split('\n')
                .Select(line => line.Split('=', 2))
                .Where(kv => kv.Length == 2)
                .ToDictionary(kv => kv[0].Trim(), kv => kv[1].Trim());
            if (values.GetValueOrDefault("LoadState") == "loaded"
                && values.GetValueOrDefault("ActiveState") is "active" or "activating" or "reloading")
            {
                running.Add(PipeWireSetup.KnownServices[i]);
            }
        }

        return running;
    }

    public bool HasPulseServer()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var server = Environment.GetEnvironmentVariable("PULSE_SERVER");
        return !string.IsNullOrEmpty(server)
            || (!string.IsNullOrEmpty(runtime) && Path.Exists(Path.Combine(runtime, "pulse", "native"))); // a socket, not a file
    }

    public bool HasJackLayer() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, "pw-jack")));

    public void Restart(IReadOnlyList<string> services)
    {
        Log.Info($"Restarting {string.Join(", ", services)}");
        var result = SystemCommands.Run("systemctl", ["--user", "restart", .. services]);
        if (!result.Ok)
        {
            throw new IOException($"Restarting PipeWire failed: {result.Error.Trim()}");
        }
    }

    public void SetDefault(bool isSink, string nodeName)
    {
        var key = isSink ? "default.configured.audio.sink" : "default.configured.audio.source";
        var value = JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = nodeName });
        Log.Info($"Setting {key} to {nodeName}");
        var result = SystemCommands.Run("pw-metadata", "-n", "default", "0", key, value, "Spa:String:JSON");
        if (!result.Ok)
        {
            throw new IOException($"Setting the default with pw-metadata failed: {(result.Error + result.Output).Trim()}");
        }
    }

    public void Pause() => Thread.Sleep(500);
}

/// <summary>
/// Makes the profile's default sink and source the defaults. Needed because
/// <c>priority.session</c> only counts until a user has picked a default: WirePlumber's saved
/// choice wins over it, and when the saved device is gone it falls back to an older saved one
/// rather than to the highest priority (seen on hardware, see hardware.md).
/// </summary>
public static class PipeWireDefaults
{
    /// <summary>How often to look for the nodes after a restart, <see cref="IPipeWireHost.Pause"/> apart.</summary>
    public const int Attempts = 20;

    /// <summary>
    /// Waits for the default devices' nodes (they appear a moment after a restart), then sets them.
    /// Returns a sentence for the user ("" when the profile has no defaults). Throws
    /// <see cref="IOException"/> when a node doesn't appear or setting it fails.
    /// </summary>
    /// <summary>
    /// Waits, after a restart, until PipeWire has the Babyface's own nodes: WirePlumber adds them
    /// a moment after the virtual devices, which PipeWire creates straight away. False if they
    /// don't come (the Babyface is unplugged).
    /// </summary>
    public static bool WaitForBabyface(IPipeWireHost host)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            try
            {
                PipeWireSystem.FindBabyface(host.Dump());
                return true;
            }
            catch (Exception ex) when (ex is PipeWireException or IOException or JsonException)
            {
                // Not there yet.
            }

            host.Pause();
        }

        return false;
    }

    public static string Apply(IPipeWireHost host, PipeWireProfile profile)
    {
        var wanted = new List<(string NodeName, string Description, bool IsSink)>();
        if (profile.Sinks.FirstOrDefault(s => s.IsDefault) is { } sink)
        {
            wanted.Add((sink.NodeName, sink.Description, true));
        }

        if (profile.Sources.FirstOrDefault(s => s.IsDefault) is { } source)
        {
            wanted.Add((source.NodeName, source.Description, false));
        }

        if (wanted.Count == 0)
        {
            return "";
        }

        IReadOnlySet<string> running = new HashSet<string>();
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            try
            {
                running = PipeWireSystem.RunningNodeNames(host.Dump());
            }
            catch (Exception ex) when (ex is PipeWireException or IOException or JsonException)
            {
                // PipeWire is still starting.
            }

            if (wanted.All(w => running.Contains(w.NodeName)))
            {
                break;
            }

            host.Pause();
        }

        var missing = wanted.Where(w => !running.Contains(w.NodeName)).Select(w => w.NodeName).ToList();
        if (missing.Count > 0)
        {
            throw new IOException($"{string.Join(" and ", missing)} did not show up in PipeWire, so the default was not set. Is the Babyface plugged in?");
        }

        foreach (var (nodeName, _, isSink) in wanted)
        {
            host.SetDefault(isSink, nodeName);
        }

        return string.Join(" ", wanted.Select(w => $"\"{w.Description}\" is the default {(w.IsSink ? "output" : "input")}."));
    }
}

/// <summary>
/// For <c>--fake</c>: a Babyface, WirePlumber and systemd that are always there, a config folder in
/// bbfmix's state folder instead of the real one, and a restart that does nothing.
/// </summary>
public sealed partial class FakePipeWireHost(string configDir) : IPipeWireHost
{
    public string ConfigDir { get; } = configDir;

    /// <summary>The fake Babyface, plus the nodes the generated file creates, as if PipeWire had loaded it.</summary>
    public string Dump()
    {
        var names = new List<string>
        {
            "alsa_output.usb-RME_Babyface_Pro_fake-00.pro-output-0",
            "alsa_input.usb-RME_Babyface_Pro_fake-00.pro-input-0",
        };
        var file = Path.Combine(ConfigDir, PipeWireConfig.FileName);
        if (File.Exists(file))
        {
            names.AddRange(FakeNodeName().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value));
        }

        var nodes = names.Select((n, i) =>
            $$"""{"id": {{i + 10}}, "type": "PipeWire:Interface:Node", "info": {"props": {"node.name": "{{n}}"} } }""");
        const string wirePlumber = """{"id": 1, "type": "PipeWire:Interface:Client", "info": {"props": {"application.name": "WirePlumber", "application.process.binary": "wireplumber"} } }""";
        return "[" + string.Join(",", [wirePlumber, .. nodes]) + "]";
    }

    public IReadOnlyList<string> RunningServices() => PipeWireSetup.KnownServices;

    public bool HasPulseServer() => true;

    public bool HasJackLayer() => false;

    public void Restart(IReadOnlyList<string> services)
    {
    }

    public void SetDefault(bool isSink, string nodeName)
    {
    }

    public void Pause()
    {
    }

    [GeneratedRegex(@"node\.name\s*=\s*""([^""]+)""")]
    private static partial Regex FakeNodeName();
}
