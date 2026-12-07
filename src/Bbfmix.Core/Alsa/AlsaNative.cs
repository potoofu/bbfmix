using System.Runtime.InteropServices;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Alsa;

/// <summary>
/// P/Invoke bindings for the parts of the ALSA control API (alsa-lib, <c>control.h</c>)
/// that bbfmix needs. All opaque structs are allocated with the library's own
/// <c>*_malloc</c> functions, so no struct layouts are duplicated here.
/// C <c>long</c> is 64-bit on the Linux targets we support, so it maps to <see cref="long"/>.
/// </summary>
internal static partial class AlsaNative
{
    private const string Lib = "libasound.so.2";

    public const int SndCtlNonblock = 0x0001;

    // snd_ctl_elem_type_t
    public const int ElemTypeBoolean = 1;
    public const int ElemTypeInteger = 2;
    public const int ElemTypeEnumerated = 3;

    // snd_ctl_event_type_t and event masks
    public const int EventElem = 0;
    public const uint EventMaskRemove = 0xFFFFFFFF;
    public const uint EventMaskValue = 1 << 0;

    // snd_ctl_elem_iface_t
    public const int ElemIfaceMixer = 2;

    public const int EAGAIN = 11;

    // Cards
    [LibraryImport(Lib)]
    public static partial int snd_card_next(ref int card);

    [LibraryImport(Lib)]
    public static partial IntPtr snd_strerror(int errnum);

    // Control handle
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int snd_ctl_open(out IntPtr ctl, string name, int mode);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_close(IntPtr ctl);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_wait(IntPtr ctl, int timeoutMs);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_subscribe_events(IntPtr ctl, int subscribe);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_read(IntPtr ctl, IntPtr ev);

    // Card info
    [LibraryImport(Lib)]
    public static partial int snd_ctl_card_info_malloc(out IntPtr info);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_card_info_free(IntPtr info);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_card_info(IntPtr ctl, IntPtr info);

    [LibraryImport(Lib)]
    public static partial IntPtr snd_ctl_card_info_get_id(IntPtr info);

    [LibraryImport(Lib)]
    public static partial IntPtr snd_ctl_card_info_get_name(IntPtr info);

    // Element list
    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_list_malloc(out IntPtr list);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_list_free(IntPtr list);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_list(IntPtr ctl, IntPtr list);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_list_get_count(IntPtr list);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_list_alloc_space(IntPtr list, uint entries);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_list_free_space(IntPtr list);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_list_get_used(IntPtr list);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_list_get_numid(IntPtr list, uint idx);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_list_get_index(IntPtr list, uint idx);

    // Element info
    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_info_malloc(out IntPtr info);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_info_free(IntPtr info);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_info_set_numid(IntPtr info, uint numid);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_info(IntPtr ctl, IntPtr info);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_info_get_type(IntPtr info);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_info_get_interface(IntPtr info);

    [LibraryImport(Lib)]
    public static partial IntPtr snd_ctl_elem_info_get_name(IntPtr info);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_info_get_count(IntPtr info);

    [LibraryImport(Lib)]
    public static partial long snd_ctl_elem_info_get_min(IntPtr info);

    [LibraryImport(Lib)]
    public static partial long snd_ctl_elem_info_get_max(IntPtr info);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_info_get_items(IntPtr info);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_info_set_item(IntPtr info, uint item);

    [LibraryImport(Lib)]
    public static partial IntPtr snd_ctl_elem_info_get_item_name(IntPtr info);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_info_is_writable(IntPtr info);

    // Element value
    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_value_malloc(out IntPtr value);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_value_free(IntPtr value);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_value_set_numid(IntPtr value, uint numid);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_read(IntPtr ctl, IntPtr value);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_write(IntPtr ctl, IntPtr value);

    [LibraryImport(Lib)]
    public static partial long snd_ctl_elem_value_get_integer(IntPtr value, uint idx);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_value_set_integer(IntPtr value, uint idx, long val);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_elem_value_get_boolean(IntPtr value, uint idx);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_value_set_boolean(IntPtr value, uint idx, long val);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_elem_value_get_enumerated(IntPtr value, uint idx);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_elem_value_set_enumerated(IntPtr value, uint idx, uint val);

    // Events
    [LibraryImport(Lib)]
    public static partial int snd_ctl_event_malloc(out IntPtr ev);

    [LibraryImport(Lib)]
    public static partial void snd_ctl_event_free(IntPtr ev);

    [LibraryImport(Lib)]
    public static partial int snd_ctl_event_get_type(IntPtr ev);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_event_elem_get_mask(IntPtr ev);

    [LibraryImport(Lib)]
    public static partial uint snd_ctl_event_elem_get_numid(IntPtr ev);

    public static string? PtrToString(IntPtr ptr) =>
        ptr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(ptr);

    public static string ErrorText(int err) =>
        PtrToString(snd_strerror(err)) ?? $"error {err}";

    /// <summary>"No such device": what ALSA answers once a USB card is unplugged.</summary>
    public const int ENODEV = 19;

    public const int EINTR = 4;

    /// <summary>Throws <see cref="MixerException"/> (<see cref="DeviceGoneException"/> for an unplugged card) when an alsa-lib call returned a negative error code.</summary>
    public static int Check(int result, string what)
    {
        if (result == -ENODEV)
        {
            throw new DeviceGoneException($"{what} failed: the Babyface is unplugged ({ErrorText(result)}).");
        }

        if (result < 0)
        {
            throw new MixerException($"{what} failed: {ErrorText(result)} ({result})");
        }

        return result;
    }
}
