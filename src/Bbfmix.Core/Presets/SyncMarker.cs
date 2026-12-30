using System.Text.Json;
using Bbfmix.Core.Config;
using Bbfmix.Core.Devices;

namespace Bbfmix.Core.Presets;

/// <summary>
/// Remembers which preset was last applied to which plugged-in device. If the device is still
/// the same instance (same boot, not unplugged since), the mixer state is known: it is that
/// preset plus whatever bbfmix changed since. Front-panel changes are known only in PC mode, whose
/// driver follows the panel.
/// </summary>
public sealed record SyncMarker(string CardId, string Instance, string Preset, DateTimeOffset AppliedAt)
{
    public static SyncMarker? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SyncMarker>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return null; // A broken marker only means "unknown"; it is rewritten on the next apply.
        }
    }

    public void Save(string path) =>
        BbfmixPaths.WriteAtomically(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

public enum SyncState
{
    /// <summary>A preset was applied to this very device instance; values match the device.</summary>
    Known,

    /// <summary>Nothing applied since the device was plugged in (or since boot); values are the kernel's guesses.</summary>
    Unknown,
}

public sealed record SyncStatus(SyncState State, string Explanation)
{
    public static SyncStatus Of(SyncMarker? marker, string cardId, string instance, DeviceMode mode)
    {
        if (marker is null)
        {
            return new SyncStatus(SyncState.Unknown, "no preset applied yet: values are the kernel's cache, which may not match the device");
        }

        if (marker.CardId != cardId || marker.Instance != instance)
        {
            return new SyncStatus(SyncState.Unknown,
                $"the Babyface was replugged or the computer restarted since preset \"{marker.Preset}\" was applied: values may not match the device");
        }

        return new SyncStatus(SyncState.Known,
            $"in sync since preset \"{marker.Preset}\" was applied at {marker.AppliedAt.ToLocalTime():yyyy-MM-dd HH:mm} " +
            (mode == DeviceMode.Pro ? "(volume and gain changes on the front panel show here too)" : "(front-panel changes can't be seen)"));
    }
}
