using System.Globalization;
using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;
using static Bbfmix.Core.Alsa.AlsaNative;

namespace Bbfmix.Core.Alsa;

/// <summary>
/// <see cref="IMixerBackend"/> for a real sound card, through alsa-lib's control API.
/// Only MIXER-interface controls are exposed. Reads return the kernel's cached values
/// (see docs/hardware.md: the Babyface can't report its state).
/// </summary>
public sealed class AlsaMixerBackend : IMixerBackend
{
    public const string DefaultCardNamePattern = "Babyface Pro";

    private readonly Lock _lock = new();
    private readonly string _device;
    private readonly Dictionary<string, (uint NumId, ControlInfo Info)> _byName;
    private readonly Dictionary<uint, string> _nameByNumId;
    private IntPtr _ctl;
    private IntPtr _value;
    private Thread? _monitorThread;
    private volatile bool _stopping;

    public string CardId { get; }

    public string CardName { get; }

    public string Instance { get; }

    public IReadOnlyList<ControlInfo> Controls { get; }

    public event EventHandler<ControlChangedEventArgs>? ControlChanged;

    public event EventHandler? Disconnected;

    private AlsaMixerBackend(int cardIndex, string device, string cardId, string cardName, IntPtr ctl)
    {
        _device = device;
        CardId = cardId;
        CardName = cardName;
        Instance = ReadInstance(cardIndex);
        _ctl = ctl;
        Check(snd_ctl_elem_value_malloc(out _value), "snd_ctl_elem_value_malloc");
        (_byName, _nameByNumId) = LoadControls(ctl);
        Controls = [.. _byName.Values.Select(v => v.Info).OrderBy(i => i.Name, StringComparer.Ordinal)];
    }

    /// <summary>A sound card ALSA knows about.</summary>
    public sealed record CardEntry(int Index, string Id, string Name);

    public static IReadOnlyList<CardEntry> ListCards()
    {
        var cards = new List<CardEntry>();
        var number = -1;
        while (snd_card_next(ref number) >= 0 && number >= 0)
        {
            if (snd_ctl_open(out var ctl, $"hw:{number}", 0) < 0)
            {
                continue;
            }

            try
            {
                var (id, name) = ReadCardInfo(ctl);
                cards.Add(new CardEntry(number, id, name));
            }
            catch (MixerException)
            {
                // A card we can't query is not one we can use; skip it.
            }
            finally
            {
                snd_ctl_close(ctl);
            }
        }

        return cards;
    }

    /// <summary>
    /// Opens a card. <paramref name="cardSpec"/> may be a card id (<c>Pro12345678</c>),
    /// <c>hw:N</c>, or a card number. With no spec, opens the first card whose name
    /// contains "Babyface Pro".
    /// </summary>
    public static AlsaMixerBackend Open(string? cardSpec = null)
    {
        var cards = ListCards();
        var card = FindCard(cards, cardSpec) ?? throw new MixerException(
            cardSpec is null
                ? $"No card named \"{DefaultCardNamePattern}\" found. Cards: {Describe(cards)}"
                : $"No card matches \"{cardSpec}\". Cards: {Describe(cards)}");

        var device = $"hw:{card.Index}";
        Check(snd_ctl_open(out var ctl, device, 0), $"Opening {device}");
        Log.Debug($"Opened {device}: {card.Id} ({card.Name})");
        try
        {
            return new AlsaMixerBackend(card.Index, device, card.Id, card.Name, ctl);
        }
        catch
        {
            snd_ctl_close(ctl);
            throw;
        }
    }

    internal static CardEntry? FindCard(IReadOnlyList<CardEntry> cards, string? spec)
    {
        if (spec is null)
        {
            return cards.FirstOrDefault(c => c.Name.Contains(DefaultCardNamePattern, StringComparison.OrdinalIgnoreCase));
        }

        var number = spec.StartsWith("hw:", StringComparison.OrdinalIgnoreCase) ? spec[3..] : spec;
        if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return cards.FirstOrDefault(c => c.Index == index);
        }

        return cards.FirstOrDefault(c => string.Equals(c.Id, spec, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Boot id plus the USB bus/device number (<c>/proc/asound/cardN/usbbus</c>, e.g. <c>001/007</c>).
    /// The device number is new on every plug-in, and the boot id on every boot.
    /// </summary>
    private static string ReadInstance(int cardIndex)
    {
        static string Read(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : "?";
        return $"{Read("/proc/sys/kernel/random/boot_id")}/{Read($"/proc/asound/card{cardIndex}/usbbus")}";
    }

    private static string Describe(IReadOnlyList<CardEntry> cards) =>
        cards.Count == 0 ? "none" : string.Join(", ", cards.Select(c => $"{c.Index}: {c.Id} ({c.Name})"));

    private static (string Id, string Name) ReadCardInfo(IntPtr ctl)
    {
        Check(snd_ctl_card_info_malloc(out var info), "snd_ctl_card_info_malloc");
        try
        {
            Check(snd_ctl_card_info(ctl, info), "snd_ctl_card_info");
            return (PtrToString(snd_ctl_card_info_get_id(info)) ?? "",
                    PtrToString(snd_ctl_card_info_get_name(info)) ?? "");
        }
        finally
        {
            snd_ctl_card_info_free(info);
        }
    }

    private static (Dictionary<string, (uint, ControlInfo)>, Dictionary<uint, string>) LoadControls(IntPtr ctl)
    {
        var byName = new Dictionary<string, (uint, ControlInfo)>(StringComparer.Ordinal);
        var nameByNumId = new Dictionary<uint, string>();

        Check(snd_ctl_elem_list_malloc(out var list), "snd_ctl_elem_list_malloc");
        Check(snd_ctl_elem_info_malloc(out var info), "snd_ctl_elem_info_malloc");
        try
        {
            Check(snd_ctl_elem_list(ctl, list), "snd_ctl_elem_list");
            var count = snd_ctl_elem_list_get_count(list);
            Check(snd_ctl_elem_list_alloc_space(list, count), "snd_ctl_elem_list_alloc_space");
            Check(snd_ctl_elem_list(ctl, list), "snd_ctl_elem_list");
            var used = snd_ctl_elem_list_get_used(list);

            for (uint i = 0; i < used; i++)
            {
                var numId = snd_ctl_elem_list_get_numid(list, i);
                snd_ctl_elem_info_set_numid(info, numId);
                if (snd_ctl_elem_info(ctl, info) < 0 || snd_ctl_elem_info_get_interface(info) != ElemIfaceMixer)
                {
                    continue;
                }

                var name = PtrToString(snd_ctl_elem_info_get_name(info)) ?? "";
                var control = ReadInfo(ctl, info, name);
                if (byName.TryAdd(name, (numId, control)))
                {
                    nameByNumId[numId] = name;
                }
            }
        }
        finally
        {
            snd_ctl_elem_list_free_space(list);
            snd_ctl_elem_list_free(list);
            snd_ctl_elem_info_free(info);
        }

        return (byName, nameByNumId);
    }

    private static ControlInfo ReadInfo(IntPtr ctl, IntPtr info, string name)
    {
        var writable = snd_ctl_elem_info_is_writable(info) != 0;
        switch (snd_ctl_elem_info_get_type(info))
        {
            case ElemTypeInteger:
                return new ControlInfo(name, ControlType.Integer,
                    snd_ctl_elem_info_get_min(info), snd_ctl_elem_info_get_max(info), [], writable);
            case ElemTypeBoolean:
                return new ControlInfo(name, ControlType.Boolean, 0, 1, [], writable);
            case ElemTypeEnumerated:
                var count = snd_ctl_elem_info_get_items(info);
                var items = new List<string>((int)count);
                for (uint item = 0; item < count; item++)
                {
                    snd_ctl_elem_info_set_item(info, item);
                    Check(snd_ctl_elem_info(ctl, info), $"Reading items of {name}");
                    items.Add(PtrToString(snd_ctl_elem_info_get_item_name(info)) ?? item.ToString(CultureInfo.InvariantCulture));
                }

                return new ControlInfo(name, ControlType.Enumerated, 0, count - 1, items, writable);
            default:
                return new ControlInfo(name, ControlType.Other, 0, 0, [], writable);
        }
    }

    public bool HasControl(string name) => _byName.ContainsKey(name);

    private (uint NumId, ControlInfo Info) Lookup(string name) =>
        _byName.TryGetValue(name, out var entry) ? entry : throw new MixerException($"Unknown control \"{name}\"");

    public long Read(string name)
    {
        var (numId, info) = Lookup(name);
        lock (_lock)
        {
            ThrowIfDisposed();
            snd_ctl_elem_value_set_numid(_value, numId);
            Check(snd_ctl_elem_read(_ctl, _value), $"Reading {name}");
            return info.Type switch
            {
                ControlType.Integer => snd_ctl_elem_value_get_integer(_value, 0),
                ControlType.Boolean => snd_ctl_elem_value_get_boolean(_value, 0),
                ControlType.Enumerated => snd_ctl_elem_value_get_enumerated(_value, 0),
                _ => throw new MixerException($"Control \"{name}\" has a type bbfmix can't read"),
            };
        }
    }

    public void Write(string name, long value)
    {
        var (numId, info) = Lookup(name);
        if (!info.IsWritable)
        {
            throw new MixerException($"Control \"{name}\" is read-only");
        }

        if (value < info.Min || value > info.Max)
        {
            throw new MixerException($"Value {value} is out of range for \"{name}\" ({info.Min}..{info.Max})");
        }

        lock (_lock)
        {
            ThrowIfDisposed();
            snd_ctl_elem_value_set_numid(_value, numId);
            long? before = snd_ctl_elem_read(_ctl, _value) < 0 ? null : info.Type switch
            {
                ControlType.Integer => snd_ctl_elem_value_get_integer(_value, 0),
                ControlType.Boolean => snd_ctl_elem_value_get_boolean(_value, 0),
                ControlType.Enumerated => snd_ctl_elem_value_get_enumerated(_value, 0),
                _ => null,
            };
            snd_ctl_elem_value_set_numid(_value, numId);
            switch (info.Type)
            {
                case ControlType.Integer:
                    snd_ctl_elem_value_set_integer(_value, 0, value);
                    break;
                case ControlType.Boolean:
                    snd_ctl_elem_value_set_boolean(_value, 0, value);
                    break;
                case ControlType.Enumerated:
                    snd_ctl_elem_value_set_enumerated(_value, 0, (uint)value);
                    break;
                default:
                    throw new MixerException($"Control \"{name}\" has a type bbfmix can't write");
            }

            Check(snd_ctl_elem_write(_ctl, _value), $"Writing {name}");
            Log.DeviceWrite(name, before, value);
        }
    }

    public void StartMonitoring()
    {
        lock (_lock)
        {
            ThrowIfDisposed();
            if (_monitorThread is not null)
            {
                return;
            }

            // A second handle: alsa-lib handles are not thread-safe, and this one is
            // read from the monitor thread only.
            Check(snd_ctl_open(out var events, _device, SndCtlNonblock), $"Opening {_device} for events");
            try
            {
                Check(snd_ctl_subscribe_events(events, 1), "snd_ctl_subscribe_events");
            }
            catch
            {
                snd_ctl_close(events);
                throw;
            }

            _monitorThread = new Thread(() => MonitorLoop(events))
            {
                IsBackground = true,
                Name = "bbfmix ALSA events",
            };
            _monitorThread.Start();
        }
    }

    private void MonitorLoop(IntPtr events)
    {
        Check(snd_ctl_event_malloc(out var ev), "snd_ctl_event_malloc");
        try
        {
            while (!_stopping)
            {
                var waited = snd_ctl_wait(events, 200);
                if (waited == -EINTR)
                {
                    continue;
                }

                if (waited < 0)
                {
                    // The card is gone (unplugged): the handle reports an error at once from now
                    // on, so stop instead of spinning.
                    Log.Info($"{CardName} went away ({AlsaNative.ErrorText(waited)})");
                    Disconnected?.Invoke(this, EventArgs.Empty);
                    return;
                }

                if (waited == 0)
                {
                    continue;
                }

                int read;
                while (!_stopping && (read = snd_ctl_read(events, ev)) != 0)
                {
                    if (read < 0)
                    {
                        if (read == -AlsaNative.ENODEV)
                        {
                            Log.Info($"{CardName} went away ({AlsaNative.ErrorText(read)})");
                            Disconnected?.Invoke(this, EventArgs.Empty);
                            return;
                        }

                        break;
                    }

                    if (snd_ctl_event_get_type(ev) != EventElem)
                    {
                        continue;
                    }

                    var mask = snd_ctl_event_elem_get_mask(ev);
                    if (mask == EventMaskRemove || (mask & EventMaskValue) == 0)
                    {
                        continue;
                    }

                    if (_nameByNumId.TryGetValue(snd_ctl_event_elem_get_numid(ev), out var name))
                    {
                        ControlChanged?.Invoke(this, new ControlChangedEventArgs(name));
                    }
                }
            }
        }
        finally
        {
            snd_ctl_event_free(ev);
            snd_ctl_close(events);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_ctl == IntPtr.Zero, this);

    public void Dispose()
    {
        _stopping = true;
        _monitorThread?.Join();
        lock (_lock)
        {
            if (_ctl == IntPtr.Zero)
            {
                return;
            }

            snd_ctl_elem_value_free(_value);
            snd_ctl_close(_ctl);
            _value = IntPtr.Zero;
            _ctl = IntPtr.Zero;
        }
    }
}
