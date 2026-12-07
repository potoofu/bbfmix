using System.Text.Json;
using System.Globalization;
using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Mixer;

/// <summary>
/// In-memory <see cref="IMixerBackend"/> built from a control table recorded on a real card (the
/// format of <c>Devices/Pro/pc-mode-controls.txt</c>: <c>iface|name|index|type|count|min|max|enum
/// items|access|dB scale|value on load</c>, <c>#</c> for comments). Controls have several values
/// and the same name at different indexes, as on the device. Writing the same values again is not
/// a change; every real change raises <see cref="ControlChanged"/> once monitoring has started.
/// </summary>
public sealed class TableMixerBackend : IMixerBackend
{
    private readonly Lock _lock = new();
    private readonly Dictionary<ControlId, ControlInfo> _controls = [];
    private readonly Dictionary<ControlId, long[]> _values = [];
    private readonly Dictionary<ControlId, long[]> _defaults = [];
    private readonly string? _statePath;
    private bool _monitoring;
    private bool _gone;

    /// <param name="statePath">Where the values are kept between runs (those that differ from the
    /// table's); null to start from the table every time.</param>
    public TableMixerBackend(string table, string cardId, string cardName, string? statePath = null)
    {
        _statePath = statePath;
        CardId = cardId;
        CardName = cardName;
        var controls = new List<ControlInfo>();
        foreach (var line in table.Split('\n'))
        {
            var row = line.TrimEnd('\r');
            if (row.Length == 0 || row.StartsWith('#'))
            {
                continue;
            }

            var f = row.Split('|');
            if (f.Length != 11)
            {
                throw new FormatException($"Control table row has {f.Length} fields, not 11: {row}");
            }

            if (f[0] != "MIXER")
            {
                continue;
            }

            var type = f[3] switch
            {
                "BOOLEAN" => ControlType.Boolean,
                "ENUMERATED" => ControlType.Enumerated,
                _ => ControlType.Integer,
            };
            var items = f[7].Length == 0 ? [] : f[7].Split(';');
            var count = Number(f[4]);
            var (min, max) = type switch
            {
                ControlType.Boolean => (0L, 1L),
                ControlType.Enumerated => (0L, items.Length - 1L),
                _ => (Number(f[5]), Number(f[6])),
            };
            var info = new ControlInfo(f[1], type, min, max, items, IsWritable: f[8].Contains('w'), Index: (int)Number(f[2]), Count: (int)count);
            controls.Add(info);
            _controls[info.Id] = info;
            _values[info.Id] = [.. f[10].Split(',').Select(v => v switch { "on" => 1L, "off" => 0L, _ => Number(v) })];
            if (_values[info.Id].Length != count)
            {
                throw new FormatException($"\"{info.Id}\" has {count} values but the table gives {_values[info.Id].Length}");
            }
        }

        Controls = controls;
        foreach (var (id, values) in _values)
        {
            _defaults[id] = [.. values];
        }

        Load();
    }

    private static string StateKey(ControlId id) => $"{id.Name}|{id.Index}";

    private void Load()
    {
        if (_statePath is null || !File.Exists(_statePath))
        {
            return;
        }

        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, long[]>>(File.ReadAllText(_statePath)) ?? [];
            foreach (var (id, values) in _values)
            {
                if (saved.TryGetValue(StateKey(id), out var v) && v.Length == values.Length)
                {
                    _values[id] = v;
                }
            }
        }
        catch (JsonException)
        {
            // A broken state file: start from the table.
        }
    }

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
            json = JsonSerializer.Serialize(
                _values.Where(kv => !kv.Value.SequenceEqual(_defaults[kv.Key])).ToDictionary(kv => StateKey(kv.Key), kv => kv.Value),
                new JsonSerializerOptions { WriteIndented = true });
        }

        var temp = _statePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _statePath, overwrite: true);
    }

    public string CardId { get; }

    public string CardName { get; }

    /// <summary>The fake is never unplugged, unless a test calls <see cref="Unplug"/>.</summary>
    public string Instance => "fake";

    public IReadOnlyList<ControlInfo> Controls { get; }

    public event EventHandler<ControlChangedEventArgs>? ControlChanged;

    public event EventHandler? Disconnected;

    /// <summary>For tests: behaves like an unplugged card from now on.</summary>
    public void Unplug()
    {
        _gone = true;
        Disconnected?.Invoke(this, EventArgs.Empty);
    }

    public bool HasControl(ControlId id) => _controls.ContainsKey(id);

    public long Read(ControlId id) => ReadValues(id)[0];

    public IReadOnlyList<long> ReadValues(ControlId id)
    {
        Check(id);
        lock (_lock)
        {
            return [.. _values[id]];
        }
    }

    public void Write(ControlId id, long value)
    {
        Check(id);
        WriteValues(id, Enumerable.Repeat(value, _controls[id].Count).ToArray());
    }

    public void WriteValues(ControlId id, IReadOnlyList<long> values)
    {
        var info = Check(id);
        if (values.Count != info.Count)
        {
            throw new MixerException($"\"{id}\" has {info.Count} values, not {values.Count}");
        }

        if (!info.IsWritable)
        {
            throw new MixerException($"\"{id}\" is read-only");
        }

        foreach (var value in values.Where(v => v < info.Min || v > info.Max))
        {
            throw new MixerException($"Value {value} is out of range for \"{id}\" ({info.Min}..{info.Max})");
        }

        bool changed;
        lock (_lock)
        {
            var current = _values[id];
            changed = !current.SequenceEqual(values);
            for (var i = 0; i < current.Length; i++)
            {
                if (current[i] != values[i])
                {
                    Log.DeviceWrite($"{id}[{i}] (fake)", current[i], values[i]);
                }
            }

            _values[id] = [.. values];
        }

        if (changed && _monitoring)
        {
            ControlChanged?.Invoke(this, new ControlChangedEventArgs(id));
        }
    }

    public void StartMonitoring() => _monitoring = true;

    public void Dispose() => Save();

    private ControlInfo Check(ControlId id)
    {
        if (_gone)
        {
            throw new DeviceGoneException("The fake Babyface is unplugged.");
        }

        return _controls.TryGetValue(id, out var info) ? info : throw new MixerException($"Unknown control \"{id}\"");
    }

    private static long Number(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
}
