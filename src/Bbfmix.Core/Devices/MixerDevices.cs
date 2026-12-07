using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Devices;

/// <summary>
/// Picks the device for a card. The only place outside a mode's own folder that knows the modes'
/// implementations (see the architecture test).
/// </summary>
public static class MixerDevices
{
    /// <summary>The device for an opened card.</summary>
    public static IMixerDevice For(IMixerBackend backend) => new ClassCompliantDevice(backend);

    /// <summary>A simulated Babyface for <c>--fake</c>, kept in <paramref name="stateFile"/> if given.</summary>
    public static IMixerBackend CreateFake(string? stateFile = null) => new FakeMixerBackend(stateFile);

    /// <summary>True for a simulated Babyface (from <see cref="CreateFake"/>).</summary>
    public static bool IsFake(IMixerBackend backend) =>
        (backend is ReconnectingBackend reconnecting ? reconnecting.Current : backend) is FakeMixerBackend;
}
