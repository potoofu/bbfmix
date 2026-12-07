using Bbfmix.Core.Devices;

namespace Bbfmix.Core.Presets;

/// <summary>One control a preset would change.</summary>
/// <param name="IsAudible">False for changes nobody can hear: volume differences under 0.05 dB,
/// or between two values that are both below <see cref="Levels.SilentBelowDb"/>.</param>
/// <param name="IsBroken">The driver can't change this route until the Babyface is replugged,
/// so applying skips it (see <see cref="IMixerDevice.IsRouteBroken"/>).</param>
public sealed record ControlChange(string Control, long Current, long Target, bool IsAudible, bool IsBroken = false)
{
    /// <summary>The current value in words, such as "-12.0 dB" or "on".</summary>
    public string CurrentText { get; init; } = "";

    /// <summary>The preset's value in words.</summary>
    public string TargetText { get; init; } = "";
}

/// <summary>Result of <see cref="IMixerDevice.Apply"/>.</summary>
/// <param name="Skipped">Routes that need a change but were left alone because the driver can't change them right now.</param>
public sealed record ApplyResult(int Written, IReadOnlyList<string> Skipped);
