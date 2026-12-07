using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Session;

namespace Bbfmix.Core.Tests;

public sealed class ReconnectingBackendTests
{
    private const string Route = "PCM-AN2-PH3 Playback Volume";

    [Fact]
    public void Unplugging_is_reported_once_and_reads_fail_until_a_new_backend_comes()
    {
        var first = new FakeMixerBackend();
        using var device = new ReconnectingBackend(first);
        var disconnects = 0;
        device.Disconnected += (_, _) => disconnects++;

        first.Unplug();
        Assert.False(device.IsConnected);
        Assert.Equal(1, disconnects);
        Assert.Throws<DeviceGoneException>(() => device.Read(Route));
        Assert.Throws<DeviceGoneException>(() => device.Write(Route, 2));
        Assert.Equal(1, disconnects);

        var second = new FakeMixerBackend();
        second.Write(Route, 32768);
        device.Replace(second);
        Assert.True(device.IsConnected);
        Assert.Equal(32768, device.Read(Route));
    }

    [Fact]
    public void A_failed_read_marks_the_device_gone_even_before_the_event()
    {
        var gone = new GoneOnRead();
        using var device = new ReconnectingBackend(gone);
        var disconnects = 0;
        device.Disconnected += (_, _) => disconnects++;

        Assert.Throws<DeviceGoneException>(() => device.Read(Route));
        Assert.False(device.IsConnected);
        Assert.Equal(1, disconnects);
    }

    [Fact]
    public void Changes_from_the_new_backend_are_passed_on_and_the_old_one_is_ignored()
    {
        var first = new FakeMixerBackend();
        using var device = new ReconnectingBackend(first);
        device.StartMonitoring();
        var changed = new List<string>();
        device.ControlChanged += (_, e) => changed.Add(e.Name);

        first.Unplug();
        var second = new FakeMixerBackend();
        device.Replace(second);
        second.Write(Route, 2); // monitoring was started on the new backend too
        first.Unplug();          // a late event from the old one changes nothing

        Assert.Equal([Route], changed);
        Assert.True(device.IsConnected);
    }

    [Fact]
    public void After_a_replug_the_session_forgets_its_solos_instead_of_writing_them_back()
    {
        var first = new FakeMixerBackend();
        using var device = new ReconnectingBackend(first);
        var model = new ClassCompliantDevice(device);
        model.SetMix(Source.FromPlayback(Output.AN2), OutputPair.Phones, new Mix(0, 0), PanLaw.ConstantPower);
        model.SetMix(Source.FromPlayback(Output.PH4), OutputPair.Phones, new Mix(0, 0), PanLaw.ConstantPower);
        var dir = Directory.CreateTempSubdirectory("bbfmix-test-");
        using var session = new MixerSession(model, new SessionOptions
        {
            PanLaw = PanLaw.ConstantPower,
            Presets = new PresetStore(Path.Combine(dir.FullName, "presets")),
            SyncFile = Path.Combine(dir.FullName, "sync.json"),
        });
        session.Pair = OutputPair.Phones;
        session.Select(Source.FromPlayback(Output.AN2));
        session.ToggleSolo();
        Assert.NotNull(session.SoloedSource);

        first.Unplug();
        var second = new FakeMixerBackend(); // a replugged Babyface: the mixer was reset
        device.Replace(second);
        session.Replugged();
        session.EndSolos();

        Assert.Null(session.SoloedSource);
        var untouched = new FakeMixerBackend(); // nothing was written back to the new device
        Assert.All(second.Controls, c => Assert.Equal(untouched.Read(c.Name), second.Read(c.Name)));
        dir.Delete(recursive: true);
    }

    /// <summary>A backend whose device vanished without an event yet: the first read finds out.</summary>
    private sealed class GoneOnRead : IMixerBackend
    {
        public string CardId => "Gone";

        public string CardName => "Babyface Pro (gone)";

        public string Instance => "gone";

        public IReadOnlyList<ControlInfo> Controls => ControlNames.AllDefinitions;

        public event EventHandler<ControlChangedEventArgs>? ControlChanged { add { } remove { } }

        public event EventHandler? Disconnected { add { } remove { } }

        public bool HasControl(ControlId id) => true;

        public long Read(ControlId id) => throw new DeviceGoneException("gone");

        public void Write(ControlId id, long value) => throw new DeviceGoneException("gone");

        public IReadOnlyList<long> ReadValues(ControlId id) => throw new DeviceGoneException("gone");

        public void WriteValues(ControlId id, IReadOnlyList<long> values) => throw new DeviceGoneException("gone");

        public void StartMonitoring()
        {
        }

        public void Dispose()
        {
        }
    }
}
