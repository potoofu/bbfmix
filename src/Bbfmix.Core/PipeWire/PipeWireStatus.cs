namespace Bbfmix.Core.PipeWire;

/// <summary>How a status line reads: fine, a problem, or something optional that is missing.</summary>
public enum StatusLevel
{
    Ok,
    Problem,
    Optional,
}

public readonly record struct StatusLine(string Text, StatusLevel Level);

/// <summary>The PipeWire setup in words, for <c>bbfmix pw status</c> and the Setup screen.</summary>
public static class PipeWireStatus
{
    public static IReadOnlyList<StatusLine> Lines(PipeWireSetup setup)
    {
        var lines = new List<StatusLine>();
        if (!setup.IsRunning)
        {
            lines.Add(new($"PipeWire         ⚠ {setup.PipeWireProblem}", StatusLevel.Problem));
            lines.Add(new("                   The mixer works without it; virtual devices need PipeWire.", StatusLevel.Optional));
        }
        else
        {
            lines.Add(new("PipeWire         ● running", StatusLevel.Ok));
            lines.Add(setup.SessionManager is { } manager
                ? new($"Session manager  ● {manager}: connects the virtual devices and keeps the defaults", StatusLevel.Ok)
                : new("Session manager  ⚠ none running: virtual devices won't be connected. Install and start WirePlumber.", StatusLevel.Problem));
        }

        lines.Add(setup.CanRestart
            ? new($"systemd          ● {string.Join(", ", setup.Services.Select(s => s.Replace(".service", "")))}: bbfmix can restart PipeWire", StatusLevel.Ok)
            : new("systemd          ○ PipeWire isn't a systemd user service: restart it yourself, then \"bbfmix pw defaults\"", StatusLevel.Optional));
        lines.Add(setup.PulseServer
            ? new("PulseAudio apps  ● a PulseAudio server (pipewire-pulse) is there for them", StatusLevel.Ok)
            : new("PulseAudio apps  ○ no PulseAudio server: apps like Firefox or Discord get no sound (bbfmix doesn't need it)", StatusLevel.Optional));
        lines.Add(setup.JackLayer
            ? new("JACK apps        ● pipewire-jack is installed", StatusLevel.Ok)
            : new("JACK apps        ○ pipewire-jack not installed: only matters for JACK apps (bbfmix doesn't need it)", StatusLevel.Optional));
        return lines;
    }
}
