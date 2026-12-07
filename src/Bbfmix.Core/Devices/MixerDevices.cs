using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Devices.Pro;
using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Devices;

/// <summary>
/// Picks the device for a card. The only place outside a mode's own folder that knows the modes'
/// implementations (see the architecture test).
/// </summary>
public static class MixerDevices
{
    /// <summary>
    /// The device for an opened card, by its controls: the PC-mode driver has output masters named
    /// "AN1/2 Playback Volume", the kernel's class-compliant mode has none of that name.
    /// </summary>
    public static IMixerDevice For(IMixerBackend backend)
    {
        var mode = ModeOf(backend);
        Log.Debug($"{backend.CardName} [{backend.CardId}] is in {SettingNames.Label(mode)}");
        return mode == DeviceMode.Pro ? new ProDevice(backend) : new ClassCompliantDevice(backend);
    }

    public static DeviceMode ModeOf(IMixerBackend backend) =>
        backend.HasControl(ProControls.Master(OutputPair.Main)) ? DeviceMode.Pro : DeviceMode.ClassCompliant;

    /// <summary>
    /// A simulated Babyface for <c>--fake</c>. In class-compliant mode its state is kept in
    /// <paramref name="stateFile"/> if given; in PC mode it starts as the driver does on every run.
    /// </summary>
    public static IMixerBackend CreateFake(DeviceMode mode = DeviceMode.ClassCompliant, string? stateFile = null) =>
        mode == DeviceMode.Pro ? ProDevice.CreateFake(stateFile) : new FakeMixerBackend(stateFile);

    /// <summary>True for a simulated Babyface (from <see cref="CreateFake"/>).</summary>
    public static bool IsFake(IMixerBackend backend) =>
        (backend is ReconnectingBackend reconnecting ? reconnecting.Current : backend) is FakeMixerBackend or TableMixerBackend;
}
