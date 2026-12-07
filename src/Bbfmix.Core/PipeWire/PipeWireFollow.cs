using System.Text.Json;
using Bbfmix.Core.Config;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.PipeWire;

/// <summary>What <see cref="PipeWireFollow.Run"/> did.</summary>
public enum FollowOutcome
{
    /// <summary>No file written by bbfmix, so nothing to follow.</summary>
    NoFile,

    /// <summary>The Babyface isn't in PipeWire (unplugged, still starting, or not in "Pro Audio").</summary>
    NoBabyface,

    /// <summary>The file already targets the Babyface's nodes.</summary>
    UpToDate,

    /// <summary>The file was rewritten for the new nodes and PipeWire restarted.</summary>
    Restarted,

    /// <summary>The file was rewritten, but PipeWire can't be restarted from here.</summary>
    WrittenOnly,
}

public sealed record FollowResult(FollowOutcome Outcome, string Message);

/// <summary>
/// Keeps the generated file on the Babyface's nodes when the unit comes back in the other USB
/// mode, whose nodes have other names (<c>-00</c> and <c>-05</c>). Only the node names change:
/// the rest of the file stays as it was written, even if the profile in config.toml was edited
/// since. Then PipeWire is restarted so it loads the file. The hotplug service runs this.
/// </summary>
public static class PipeWireFollow
{
    public static FollowResult Run(IPipeWireHost host, PipeWireProfile profile)
    {
        var path = Path.Combine(host.ConfigDir, PipeWireConfig.FileName);
        var text = File.Exists(path) ? File.ReadAllText(path) : null;
        if (text is null || PipeWireConfig.TargetsOf(text) is not { } old)
        {
            return new(FollowOutcome.NoFile, $"No {PipeWireConfig.FileName} written by bbfmix; nothing to do.");
        }

        // WirePlumber adds the Babyface's nodes a moment after the card appears.
        PipeWireDefaults.WaitForBabyface(host);
        BabyfaceNodes nodes;
        try
        {
            nodes = PipeWireSystem.FindBabyface(host.Dump());
        }
        catch (Exception ex) when (ex is PipeWireException or IOException or JsonException)
        {
            return new(FollowOutcome.NoBabyface, ex.Message);
        }

        if (nodes == old)
        {
            return new(FollowOutcome.UpToDate, $"{PipeWireConfig.FileName} targets the Babyface's nodes; nothing to do.");
        }

        BbfmixPaths.WriteAtomically(path, PipeWireConfig.Retarget(text, old, nodes));
        Log.Info($"Retargeted {path} from {old.Playback} to {nodes.Playback}");
        var written = $"Rewrote {PipeWireConfig.FileName} for {nodes.Playback} (was {old.Playback}).";

        var setup = PipeWireSetup.Detect(host);
        if (setup.RestartProblem is { } problem)
        {
            return new(FollowOutcome.WrittenOnly, $"{written} {problem}");
        }

        host.Restart(setup.Services);
        PipeWireDefaults.WaitForBabyface(host);
        var defaults = "";
        if (setup.CanSetDefaults)
        {
            try
            {
                defaults = " " + PipeWireDefaults.Apply(host, profile);
            }
            catch (IOException ex)
            {
                defaults = " The default devices were not set: " + ex.Message;
            }
        }

        return new(FollowOutcome.Restarted, $"{written} Restarted PipeWire.{defaults}".TrimEnd());
    }
}
