namespace Bbfmix.Core.Mixer;

public enum ControlType
{
    Integer,
    Boolean,
    Enumerated,
    Other,
}

/// <summary>
/// Identifies an ALSA control: its name and index. Names alone are not unique on every card
/// (the PC-mode driver names all its matrix points and masters "… Playback Volume" and tells
/// them apart by index). A plain name means index 0.
/// </summary>
public readonly record struct ControlId(string Name, int Index = 0)
{
    public static implicit operator ControlId(string name) => new(name);

    public override string ToString() => Index == 0 ? Name : $"{Name} #{Index}";
}

/// <summary>Description of one ALSA control as the card reports it.</summary>
/// <param name="Name">The ALSA control name, for example <c>PCM-AN2-PH3 Playback Volume</c>.</param>
/// <param name="Min">Minimum for integer controls; 0 for booleans and enums.</param>
/// <param name="Max">Maximum for integer controls; 1 for booleans; item count − 1 for enums.</param>
/// <param name="Items">Item names for enumerated controls, empty otherwise.</param>
/// <param name="Index">The control's index; with the name it identifies the control.</param>
/// <param name="Count">How many values the control holds (2 for a left/right pair).</param>
public sealed record ControlInfo(
    string Name,
    ControlType Type,
    long Min,
    long Max,
    IReadOnlyList<string> Items,
    bool IsWritable = true,
    int Index = 0,
    int Count = 1)
{
    public ControlId Id => new(Name, Index);
}

/// <summary>Raised when a control's value changed, whoever changed it.</summary>
public sealed class ControlChangedEventArgs(ControlId id) : EventArgs
{
    public ControlId Id { get; } = id;

    public string Name => Id.Name;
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

    bool HasControl(ControlId id);

    /// <summary>The control's first value (its only one, for most controls).</summary>
    long Read(ControlId id);

    /// <summary>Sets every value of the control to <paramref name="value"/>.</summary>
    void Write(ControlId id, long value);

    /// <summary>All of the control's values, for example left and right.</summary>
    IReadOnlyList<long> ReadValues(ControlId id);

    /// <summary>Sets all of the control's values in one write; <paramref name="values"/> has one per value.</summary>
    void WriteValues(ControlId id, IReadOnlyList<long> values);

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
