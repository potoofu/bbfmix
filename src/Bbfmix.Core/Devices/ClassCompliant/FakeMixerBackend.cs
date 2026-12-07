using System.Text.Json;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Devices.ClassCompliant;

/// <summary>
/// In-memory <see cref="IMixerBackend"/> with exactly the Babyface Pro's controls.
/// Behaves like the kernel driver: every value starts at 0, writing the same value again
/// is not a change, and every real change raises <see cref="ControlChanged"/> once
/// monitoring has started. It also has the kernel's address bug: once an odd value has been
/// written to a volume control, it reads back with bit 0 set (<c>Main-Out</c> controls always
/// do). Can optionally keep its state in a JSON file between runs.
/// </summary>
public sealed class FakeMixerBackend : IMixerBackend
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ControlInfo> _controls;
    private readonly Dictionary<string, long> _values;
    private readonly HashSet<string> _bit9 = new(StringComparer.Ordinal);
    private readonly string? _statePath;
    private bool _monitoring;

    public string CardId => "Fake";

    public string CardName => "Babyface Pro (fake)";

    /// <summary>The fake is never unplugged.</summary>
    public string Instance => "fake";

    public IReadOnlyList<ControlInfo> Controls { get; }

    public event EventHandler<ControlChangedEventArgs>? ControlChanged;

    public event EventHandler? Disconnected;

    private bool _gone;

    /// <summary>For tests: behaves like an unplugged card from now on.</summary>
    public void Unplug()
    {
        _gone = true;
        Disconnected?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfGone()
    {
        if (_gone)
        {
            throw new DeviceGoneException("The fake Babyface is unplugged.");
        }
    }

    /// <param name="statePath">If set, values are loaded from and saved to this file.</param>
    public FakeMixerBackend(string? statePath = null)
    {
        Controls = ControlNames.AllDefinitions;
        _controls = Controls.ToDictionary(c => c.Name, StringComparer.Ordinal);
        _values = Controls.ToDictionary(c => c.Name, _ => 0L, StringComparer.Ordinal);
        _statePath = statePath;

        if (statePath is not null && File.Exists(statePath))
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(statePath)) ?? [];
            foreach (var (name, value) in saved)
            {
                if (_controls.TryGetValue(name, out var info) && value >= info.Min && value <= info.Max)
                {
                    _values[name] = value;
                }
            }
        }
    }

    // The class-compliant controls all have index 0 and one value.
    public bool HasControl(ControlId id) => id.Index == 0 && _controls.ContainsKey(id.Name);

    public IReadOnlyList<long> ReadValues(ControlId id) => [Read(id)];

    public void WriteValues(ControlId id, IReadOnlyList<long> values)
    {
        if (values.Count != 1)
        {
            throw new MixerException($"\"{id}\" has 1 value, not {values.Count}");
        }

        Write(id, values[0]);
    }

    public long Read(ControlId id)
    {
        var name = Known(id);
        ThrowIfGone();
        lock (_lock)
        {
            return _values.TryGetValue(name, out var value) ? Cached(name, value) : throw new MixerException($"Unknown control \"{name}\"");
        }
    }

    public void Write(ControlId id, long value)
    {
        var name = Known(id);
        ThrowIfGone();
        var info = _controls[name];

        if (value < info.Min || value > info.Max)
        {
            throw new MixerException($"Value {value} is out of range for \"{name}\" ({info.Min}..{info.Max})");
        }

        bool changed;
        lock (_lock)
        {
            Log.DeviceWrite(name + " (fake)", Cached(name, _values[name]), value);
            changed = Cached(name, _values[name]) != value;
            if (changed)
            {
                _values[name] = value;
                if (ControlNames.KindOf(name) == ValueKind.Volume && (value & 1) != 0)
                {
                    _bit9.Add(name); // the kernel keeps it in the control's address from now on
                }
            }
        }

        if (changed && _monitoring)
        {
            ControlChanged?.Invoke(this, new ControlChangedEventArgs(name));
        }
    }

    public void StartMonitoring() => _monitoring = true;

    private string Known(ControlId id) =>
        HasControl(id) ? id.Name : throw new MixerException($"Unknown control \"{id}\"");

    // The kernel stores volume values next to the device address, and the value's bit 0 shares
    // a bit with the address's bit 9. Main-Out addresses have it set from the start; other volume
    // controls get it on their first odd write. Reads (and the "did it change" check) see value | bit.
    private long Cached(string name, long value) =>
        ControlNames.IsOutputLevel(name) || _bit9.Contains(name) ? value | 1 : value;

    public void Save()
    {
        if (_statePath is null)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
        string json;
        lock (_lock)
        {
            json = JsonSerializer.Serialize(_values.Where(kv => kv.Value != 0).ToDictionary(), new JsonSerializerOptions { WriteIndented = true });
        }

        var temp = _statePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _statePath, overwrite: true);
    }

    public void Dispose() => Save();
}
