namespace Bbfmix.Core.Mixer;

public enum ControlType
{
    Integer,
    Boolean,
    Enumerated,
    Other,
}

/// <summary>Description of one ALSA control as the card reports it.</summary>
/// <param name="Name">The ALSA control name, for example <c>PCM-AN2-PH3 Playback Volume</c>.</param>
/// <param name="Min">Minimum for integer controls; 0 for booleans and enums.</param>
/// <param name="Max">Maximum for integer controls; 1 for booleans; item count − 1 for enums.</param>
/// <param name="Items">Item names for enumerated controls, empty otherwise.</param>
public sealed record ControlInfo(
    string Name,
    ControlType Type,
    long Min,
    long Max,
    IReadOnlyList<string> Items,
    bool IsWritable = true);

/// <summary>Raised when a control's value changed, whoever changed it.</summary>
public sealed class ControlChangedEventArgs(string name) : EventArgs
{
    public string Name { get; } = name;
}

/// <summary>
/// Raw access to a sound card's controls. Values are plain numbers: the integer for
/// integer controls, 0/1 for booleans, and the item index for enums.
/// </summary>
public interface IMixerBackend : IDisposable
{
    /// <summary>Short card id, for example <c>Pro12345678</c>.</summary>
    string CardId { get; }

    /// <summary>Human-readable card name, for example <c>Babyface Pro (12345678)</c>.</summary>
    string CardName { get; }

    /// <summary>
    /// Identifies this plug-in of the device: changes when it is unplugged and plugged back in,
    /// and on every boot. Used to tell whether an applied preset still holds.
    /// </summary>
    string Instance { get; }

    IReadOnlyList<ControlInfo> Controls { get; }

    bool HasControl(string name);

    long Read(string name);

    void Write(string name, long value);

    /// <summary>
    /// Raised for every change, including this backend's own writes. May be raised on a
    /// background thread; UI code must marshal to its own thread.
    /// Only raised after <see cref="StartMonitoring"/> has been called.
    /// </summary>
    event EventHandler<ControlChangedEventArgs>? ControlChanged;

    void StartMonitoring();

    /// <summary>
    /// Raised once when the device goes away (unplugged). From then on reads and writes throw
    /// <see cref="DeviceGoneException"/>. May be raised on a background thread.
    /// </summary>
    event EventHandler? Disconnected;
}

public class MixerException(string message) : Exception(message);

/// <summary>The device is gone (unplugged): ALSA answers "No such device".</summary>
public sealed class DeviceGoneException(string message) : MixerException(message);
