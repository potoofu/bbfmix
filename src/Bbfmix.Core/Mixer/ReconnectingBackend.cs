using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Mixer;

/// <summary>
/// The device the interactive mixer works with, which survives an unplug. It passes everything to
/// the current backend; when that one goes away, <see cref="IsConnected"/> turns false and reads and
/// writes throw <see cref="DeviceGoneException"/> until <see cref="Replace"/> hands it a backend for
/// the device plugged back in. Everything built on top of it (model, sessions, unsaved edits) stays.
/// </summary>
public sealed class ReconnectingBackend : IMixerBackend
{
    private readonly Lock _lock = new();
    private IMixerBackend _current;
    private volatile bool _connected = true;
    private bool _monitoring;

    public ReconnectingBackend(IMixerBackend backend)
    {
        _current = backend;
        Attach(backend);
    }

    /// <summary>False from the moment the device goes away until <see cref="Replace"/>.</summary>
    public bool IsConnected => _connected;

    /// <summary>The backend in use, for code that has to know which kind it is.</summary>
    public IMixerBackend Current => _current;

    public string CardId => _current.CardId;

    public string CardName => _current.CardName;

    public string Instance => _current.Instance;

    public IReadOnlyList<ControlInfo> Controls => _current.Controls;

    public event EventHandler<ControlChangedEventArgs>? ControlChanged;

    public event EventHandler? Disconnected;

    public bool HasControl(ControlId id) => _current.HasControl(id);

    public long Read(ControlId id) => Guard(backend => backend.Read(id));

    public IReadOnlyList<long> ReadValues(ControlId id) => Guard(backend => backend.ReadValues(id));

    public void Write(ControlId id, long value) => Guard(backend =>
    {
        backend.Write(id, value);
        return 0;
    });

    public void WriteValues(ControlId id, IReadOnlyList<long> values) => Guard(backend =>
    {
        backend.WriteValues(id, values);
        return 0;
    });

    /// <summary>Runs <paramref name="action"/> on the current backend, noting it gone if it turns out unplugged.</summary>
    private T Guard<T>(Func<IMixerBackend, T> action)
    {
        var backend = Connected();
        try
        {
            return action(backend);
        }
        catch (DeviceGoneException)
        {
            Lost(backend);
            throw;
        }
    }

    public void StartMonitoring()
    {
        lock (_lock)
        {
            _monitoring = true;
            _current.StartMonitoring();
        }
    }

    /// <summary>Switches to <paramref name="fresh"/>, a backend for the device plugged back in, and closes the old one.</summary>
    public void Replace(IMixerBackend fresh)
    {
        IMixerBackend old;
        lock (_lock)
        {
            old = _current;
            Detach(old);
            _current = fresh;
            Attach(fresh);
            if (_monitoring)
            {
                fresh.StartMonitoring();
            }

            _connected = true;
        }

        old.Dispose();
        Log.Info($"{fresh.CardName} is back");
    }

    public void Dispose()
    {
        lock (_lock)
        {
            Detach(_current);
            _current.Dispose();
        }
    }

    private IMixerBackend Connected() =>
        _connected ? _current : throw new DeviceGoneException($"{_current.CardName} is unplugged.");

    private void Attach(IMixerBackend backend)
    {
        backend.ControlChanged += OnControlChanged;
        backend.Disconnected += OnDisconnected;
    }

    private void Detach(IMixerBackend backend)
    {
        backend.ControlChanged -= OnControlChanged;
        backend.Disconnected -= OnDisconnected;
    }

    private void OnControlChanged(object? sender, ControlChangedEventArgs e) => ControlChanged?.Invoke(this, e);

    private void OnDisconnected(object? sender, EventArgs e) => Lost((IMixerBackend)sender!);

    /// <summary>Marks the device gone, once, if <paramref name="backend"/> is still the current one.</summary>
    private void Lost(IMixerBackend backend)
    {
        lock (_lock)
        {
            if (!_connected || !ReferenceEquals(backend, _current))
            {
                return;
            }

            _connected = false;
        }

        Log.Info($"{backend.CardName} was unplugged");
        Disconnected?.Invoke(this, EventArgs.Empty);
    }
}
