using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Tests;

public class FakeMixerBackendTests
{
    private const string Route = "PCM-PH3-PH3 Playback Volume";

    [Fact]
    public void Starts_at_zero_like_the_kernel_cache()
    {
        using var backend = new FakeMixerBackend();
        Assert.Equal(314, backend.Controls.Count);
        Assert.All(backend.Controls.Where(c => !c.Name.StartsWith("Main-Out ")), c => Assert.Equal(0, backend.Read(c.Name)));
        Assert.All(backend.Controls.Where(c => c.Name.StartsWith("Main-Out ")), c => Assert.Equal(1, backend.Read(c.Name)));
    }

    [Fact]
    public void Main_out_has_the_kernel_bit_quirk()
    {
        // Seen on the real device: write 16384 → reads 16385; writing 16385 then is no change;
        // a fresh control reads 1, so writing 1 is no change but writing 0 is.
        using var backend = new FakeMixerBackend();
        var changes = new List<string>();
        backend.ControlChanged += (_, e) => changes.Add(e.Name);
        backend.StartMonitoring();

        backend.Write("Main-Out ADAT3", 1);
        Assert.Empty(changes);

        backend.Write("Main-Out ADAT3", 0);
        Assert.Single(changes);
        Assert.Equal(1, backend.Read("Main-Out ADAT3"));

        backend.Write("Main-Out ADAT3", 16384);
        Assert.Equal(16385, backend.Read("Main-Out ADAT3"));
        backend.Write("Main-Out ADAT3", 16385);
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void Raises_events_only_for_real_changes_after_monitoring_starts()
    {
        using var backend = new FakeMixerBackend();
        var changes = new List<string>();
        backend.ControlChanged += (_, e) => changes.Add(e.Name);

        backend.Write(Route, 100);
        Assert.Empty(changes);

        backend.StartMonitoring();
        backend.Write(Route, 200);
        backend.Write(Route, 200);
        backend.Write("Mic-AN1 48V", 1);

        Assert.Equal([Route, "Mic-AN1 48V"], changes);
    }

    [Fact]
    public void Rejects_unknown_controls_and_out_of_range_values()
    {
        using var backend = new FakeMixerBackend();
        Assert.Throws<MixerException>(() => backend.Read("Nope"));
        Assert.Throws<MixerException>(() => backend.Write("Nope", 1));
        Assert.Throws<MixerException>(() => backend.Write(Route, 65537));
        Assert.Throws<MixerException>(() => backend.Write("Mic-AN1 Gain", 66));
        Assert.Throws<MixerException>(() => backend.Write("Line-IN3 Sens.", 2));
    }

    [Fact]
    public void Keeps_state_in_a_file()
    {
        var dir = Directory.CreateTempSubdirectory("bbfmix-test-");
        try
        {
            var path = Path.Combine(dir.FullName, "sub", "state.json");
            using (var backend = new FakeMixerBackend(path))
            {
                backend.Write(Route, 32768);
                backend.Write("Sample Clock Source", 1);
            }

            using var reloaded = new FakeMixerBackend(path);
            Assert.Equal(32768, reloaded.Read(Route));
            Assert.Equal(1, reloaded.Read("Sample Clock Source"));
            Assert.Equal(0, reloaded.Read("Mic-AN1 Gain"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_control_is_its_name_and_index()
    {
        ControlId plain = "Main-Out AN1";
        Assert.Equal(new ControlId("Main-Out AN1", 0), plain);
        Assert.Equal("Main-Out AN1", plain.ToString());
        Assert.Equal("AN1 Playback Volume #14", new ControlId("AN1 Playback Volume", 14).ToString());

        var backend = new FakeMixerBackend();
        Assert.True(backend.HasControl("Main-Out AN1"));
        Assert.False(backend.HasControl(new ControlId("Main-Out AN1", 1)));
        Assert.Throws<MixerException>(() => backend.Read(new ControlId("Main-Out AN1", 1)));
    }

    [Fact]
    public void Values_are_read_and_written_as_a_list()
    {
        var backend = new FakeMixerBackend();
        const string route = "PCM-AN2-PH3 Playback Volume";
        backend.WriteValues(route, [32768]);
        Assert.Equal([32768L], backend.ReadValues(route));
        Assert.Throws<MixerException>(() => backend.WriteValues(route, [1, 2]));
    }
}
