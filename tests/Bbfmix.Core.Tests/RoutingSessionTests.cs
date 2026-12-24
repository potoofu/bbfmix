using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Config;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Session;

namespace Bbfmix.Core.Tests;

public sealed class RoutingSessionTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bbfmix-routing-");
    private readonly FakeMixerBackend _backend = new();
    private readonly ClassCompliantDevice _model;
    private readonly FakeHost _host;

    public RoutingSessionTests()
    {
        _model = new ClassCompliantDevice(_backend);
        _host = new FakeHost(Path.Combine(_dir.FullName, "pipewire.conf.d"));
        Directory.CreateDirectory(_host.ConfigDir);
    }

    public void Dispose()
    {
        _backend.Dispose();
        _dir.Delete(recursive: true);
    }

    private string ConfigFile => Path.Combine(_dir.FullName, "config.toml");

    private sealed class FakeHost(string configDir) : IPipeWireHost
    {
        public string ConfigDir { get; } = configDir;

        public List<string> Nodes { get; } =
        [
            "alsa_output.usb-RME_Babyface_Pro__0000-00.pro-output-0",
            "alsa_input.usb-RME_Babyface_Pro__0000-00.pro-input-0",
        ];

        public bool WirePlumber { get; set; } = true;

        /// <summary>Ports as (index in <see cref="Nodes"/>, direction, channel, name).</summary>
        public List<(int Node, string Direction, string Channel, string Name)> Ports { get; } = [];

        /// <summary>Leaves the Babyface's nodes out of the dump until this many pauses have passed, as WirePlumber adds them late.</summary>
        public int BabyfaceAfterPauses { get; set; }

        public List<string> Services { get; set; } = [.. PipeWireSetup.KnownServices];

        public int Restarts { get; private set; }

        public List<string> Restarted { get; } = [];

        public int Pauses { get; private set; }

        public List<string> Defaults { get; } = [];

        public void SetDefault(bool isSink, string nodeName) => Defaults.Add($"{(isSink ? "sink" : "source")}:{nodeName}");

        public void Pause() => Pauses++;

        public string Dump() => "[" + string.Join(",", Nodes.Where(n => Pauses >= BabyfaceAfterPauses || !n.StartsWith("alsa_", StringComparison.Ordinal)).Select((n, i) =>
            $$$"""{"id": {{{i}}}, "type": "PipeWire:Interface:Node", "info": {"props": {"node.name": "{{{n}}}"} } }""")
            .Concat(Ports.Select((p, i) =>
            $$$"""{"id": {{{200 + i}}}, "type": "PipeWire:Interface:Port", "info": {"props": {"node.id": {{{p.Node}}}, "port.direction": "{{{p.Direction}}}", "audio.channel": "{{{p.Channel}}}", "port.name": "{{{p.Name}}}"} } }"""))
            .Concat(WirePlumber ? ["""{"id": 99, "type": "PipeWire:Interface:Client", "info": {"props": {"application.name": "WirePlumber", "application.process.binary": "wireplumber"} } }"""] : [])) + "]";

        public IReadOnlyList<string> RunningServices() => Services;

        public bool HasPulseServer() => false;

        public bool HasJackLayer() => false;

        public void Restart(IReadOnlyList<string> services)
        {
            Restarts++;
            Restarted.AddRange(services);
        }
    }

    private RoutingSession NewSession()
    {
        var session = new RoutingSession(_model, PanLaw.ConstantPower, ConfigFile, _host);
        session.Refresh();
        return session;
    }

    [Fact]
    public void A_new_sink_takes_a_free_playback_pair_and_writes_the_file()
    {
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            """);
        var session = NewSession();
        Assert.Equal(GeneratedFileState.Missing, session.FileState);

        session.AddSink();
        Assert.True(session.IsChanged);
        Assert.Equal([Output.AS1, Output.AS2], session.CurrentSink!.Playback); // AN1/2 and PH3/4 are half used

        Assert.True(session.Write());
        Assert.False(session.IsChanged);
        Assert.Equal(GeneratedFileState.UpToDate, session.FileState);
        Assert.Equal(2, BbfmixConfig.Load(ConfigFile).PipeWire.Sinks.Count);
        Assert.Contains("[ AUX4 AUX5 ]", File.ReadAllText(session.FilePath));
    }

    [Fact]
    public void Editing_a_sink()
    {
        var session = NewSession();
        session.AddSink();
        session.SetDescription("Music");
        session.CyclePlayback(0, -1);
        session.CyclePlayback(1, +1);
        session.ToggleInput(new InputFeed(Input.IN4));
        session.ToggleDefault();

        var sink = session.CurrentSink!;
        Assert.Equal("Music", sink.Description);
        Assert.Equal("output", sink.Name); // the name stays: node names don't change under apps
        Assert.Equal([Output.ADAT8, Output.PH3], sink.Playback); // left AN1 -1 wraps to ADAT8; right AN2 +1 is PH3
        Assert.Equal([new InputFeed(Input.IN4)], sink.Inputs);
        Assert.True(sink.IsDefault);
    }

    [Fact]
    public void The_right_side_can_be_none_for_a_mono_sink()
    {
        var session = NewSession();
        session.AddSink(); // AN1 / AN2
        for (var i = 0; i < 11; i++)
        {
            session.CyclePlayback(1, +1); // AN2 → … → ADAT8 → none
        }

        Assert.Equal([Output.AN1], session.CurrentSink!.Playback);
    }

    [Fact]
    public void A_channel_used_twice_is_a_problem_before_writing()
    {
        var session = NewSession();
        session.AddSink(); // AN1 / AN2
        Assert.Empty(session.Problems);
        session.CyclePlayback(1, -1); // right: AN1 as well
        Assert.NotEmpty(session.Problems);
        Assert.Equal(GeneratedFileState.Unknown, session.FileState);
    }

    [Fact]
    public void A_mono_input_and_a_pair_with_it_replace_each_other()
    {
        var session = NewSession();
        session.AddSource(); // Mic 1
        session.ToggleInput(new InputFeed(Input.AS1));
        session.ToggleInput(new InputFeed(Input.AS1, Input.AS2));
        Assert.Equal([new InputFeed(Input.AN1), new InputFeed(Input.AS1, Input.AS2)], session.CurrentSource!.Inputs);

        session.ToggleInput(new InputFeed(Input.AN1));
        Assert.Equal([new InputFeed(Input.AS1, Input.AS2)], session.CurrentSource!.Inputs);
    }

    [Fact]
    public void Only_one_default_per_kind()
    {
        var session = NewSession();
        session.AddSink();
        session.ToggleDefault();
        session.AddSink();
        session.ToggleDefault();
        Assert.Equal([false, true], session.Profile.Sinks.Select(s => s.IsDefault));
    }

    [Fact]
    public void Writing_refuses_while_an_old_file_creates_the_same_node()
    {
        File.WriteAllText(Path.Combine(_host.ConfigDir, "10-default-sink.conf"), "node.name = \"default_stereo_sink\"");
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            node_name = "default_stereo_sink"
            """);
        var session = NewSession();
        Assert.Single(session.Conflicts);
        Assert.False(session.Write());
        Assert.Contains("10-default-sink.conf", session.Message);
        Assert.False(File.Exists(session.FilePath));
    }

    [Fact]
    public void Writing_refuses_an_invalid_profile_and_a_missing_babyface()
    {
        var session = NewSession();
        session.AddSource();
        session.ToggleInput(new InputFeed(Input.AN1)); // no inputs left
        Assert.False(session.Write());
        Assert.Contains("no inputs", session.Message);

        session.ToggleInput(new InputFeed(Input.AN2));
        _host.Nodes.Clear();
        Assert.False(session.Write());
        Assert.Contains("unplugged", session.Message);
    }

    [Fact]
    public void Running_devices_are_seen()
    {
        var session = NewSession();
        session.AddSink();
        session.Write();
        Assert.False(session.IsRunning(session.CurrentSink!));
        _host.Nodes.Add("bbfmix.output");
        session.Refresh();
        Assert.True(session.IsRunning(session.CurrentSink!));
    }

    [Fact]
    public void The_mixer_chain_shows_where_a_sink_ends_up()
    {
        _model.SetMix(Source.FromPlayback(Output.AN2), OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            """);
        var session = NewSession();
        var chain = session.MixerChain(session.CurrentSink!);
        Assert.Equal("PCM AN2 (AUX1) → Phones 0.0 dB L100", chain[0]);
        Assert.Equal("PCM PH4 (AUX3) → not routed in the mixer", chain[1]);

        // With the ports there, their names: numbered, or after the channels with the PC-mode driver's
        // WirePlumber rule. Monitor ports and other nodes' ports carry the same channels.
        _host.Ports.AddRange([(0, "in", "AUX1", "playback_AUX1"), (0, "in", "AUX3", "playback_PH4"), (0, "out", "AUX3", "monitor_PH4"), (1, "in", "AUX1", "other")]);
        session.Refresh();
        chain = session.MixerChain(session.CurrentSink!);
        Assert.StartsWith("PCM AN2 (playback_AUX1) → ", chain[0]);
        Assert.StartsWith("PCM PH4 (playback_PH4) → ", chain[1]);

        _host.Nodes.Clear();
        session.Refresh();
        Assert.StartsWith("PCM PH4 (AUX3) → ", session.MixerChain(session.CurrentSink!)[1]);
    }

    [Fact]
    public void Revert_and_restart()
    {
        var session = NewSession();
        session.AddSink();
        session.Revert();
        Assert.Empty(session.Profile.Sinks);
        Assert.False(session.IsChanged);
        session.RestartPipeWire();
        Assert.Equal(1, _host.Restarts);
    }

    [Fact]
    public void A_restart_makes_the_profiles_defaults_the_defaults()
    {
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            default = true

            [[pipewire.sink]]
            name = "music"
            playback = ["pcm-as1", "pcm-as2"]

            [[pipewire.source]]
            name = "mic"
            description = "Microphone"
            inputs = ["an1"]
            default = true
            """);
        _host.Nodes.AddRange(["bbfmix.music", "bbfmix.desktop", "bbfmix.mic"]);
        var session = NewSession();

        session.RestartPipeWire();
        Assert.Equal(["sink:bbfmix.desktop", "source:bbfmix.mic"], _host.Defaults);
        Assert.False(session.MessageIsError);
        Assert.Contains("\"Microphone\" is the default input", session.Message);
    }

    [Fact]
    public void A_default_that_does_not_show_up_is_reported_after_waiting()
    {
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            default = true
            """);
        var session = NewSession();

        session.RestartPipeWire();
        Assert.Equal(1, _host.Restarts);
        Assert.Empty(_host.Defaults);
        Assert.Equal(PipeWireDefaults.Attempts, _host.Pauses);
        Assert.True(session.MessageIsError);
        Assert.Contains("bbfmix.desktop did not show up", session.Message);
    }

    [Fact]
    public void A_restart_waits_for_the_babyface_before_it_refreshes()
    {
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            """);
        var session = NewSession();
        _host.BabyfaceAfterPauses = 3;

        session.RestartPipeWire();
        Assert.Equal(3, _host.Pauses);
        Assert.NotNull(session.Nodes);
        Assert.Null(session.NodesProblem);
        Assert.False(session.MessageIsError);
    }

    [Fact]
    public void Unsaved_edits_do_not_change_the_defaults()
    {
        var session = NewSession();
        session.AddSink();
        session.ToggleDefault(); // not written
        _host.Nodes.Add("bbfmix.output");

        session.RestartPipeWire();
        Assert.Empty(_host.Defaults);
        Assert.Equal("PipeWire restarted.", session.Message);
    }

    private void WriteDefaultSink() => File.WriteAllText(ConfigFile, """
        [[pipewire.sink]]
        name = "desktop"
        playback = ["pcm-an2", "pcm-ph4"]
        default = true
        """);

    [Fact]
    public void Only_the_services_that_run_are_restarted()
    {
        _host.Services = ["pipewire.service", "wireplumber.service"]; // no pipewire-pulse
        var session = NewSession();
        session.RestartPipeWire();
        Assert.Equal(["pipewire.service", "wireplumber.service"], _host.Restarted);
        Assert.False(session.MessageIsError);
    }

    [Fact]
    public void Without_systemd_there_is_no_restart_but_the_defaults_can_be_set()
    {
        WriteDefaultSink();
        _host.Services = [];
        _host.Nodes.Add("bbfmix.desktop");
        var session = NewSession();
        Assert.False(session.Setup.CanRestart);
        Assert.True(session.Setup.CanSetDefaults);

        session.RestartPipeWire();
        Assert.Equal(0, _host.Restarts);
        Assert.True(session.MessageIsError);
        Assert.Contains("pw defaults", session.Message);

        session.SetDefaults();
        Assert.Equal(["sink:bbfmix.desktop"], _host.Defaults);
        Assert.False(session.MessageIsError);
    }

    [Fact]
    public void Without_a_session_manager_defaults_are_not_set()
    {
        WriteDefaultSink();
        _host.WirePlumber = false;
        _host.Nodes.Add("bbfmix.desktop");
        var session = NewSession();
        Assert.False(session.Setup.CanUseDevices);
        Assert.Contains("session manager", session.Setup.DevicesProblem);

        session.SetDefaults();
        Assert.Empty(_host.Defaults);
        Assert.True(session.MessageIsError);

        session.RestartPipeWire(); // still restarts: that is systemd's job
        Assert.Equal(1, _host.Restarts);
        Assert.Empty(_host.Defaults);
    }

    [Fact]
    public void Without_pipewire_nothing_works_and_it_says_why()
    {
        var setup = PipeWireSetup.Detect(new BrokenHost());
        Assert.False(setup.IsRunning);
        Assert.False(setup.CanUseDevices);
        Assert.Contains("pw-dump was not found", setup.DevicesProblem);
    }

    [Fact]
    public void Running_services_are_read_from_systemctl_show()
    {
        const string output = "ActiveState=active\nLoadState=loaded\n\nLoadState=loaded\nActiveState=failed\n\nLoadState=not-found\nActiveState=inactive\n";
        Assert.Equal(["pipewire.service"], SystemPipeWireHost.ParseRunningServices(output));
        Assert.Empty(SystemPipeWireHost.ParseRunningServices(""));
    }

    private sealed class BrokenHost : IPipeWireHost
    {
        public string ConfigDir => "/nonexistent";

        public string Dump() => throw new PipeWireException("pw-dump was not found. Is PipeWire installed?");

        public IReadOnlyList<string> RunningServices() => [];

        public bool HasPulseServer() => true; // plain PulseAudio

        public bool HasJackLayer() => false;

        public void Restart(IReadOnlyList<string> services) => throw new InvalidOperationException();

        public void SetDefault(bool isSink, string nodeName) => throw new InvalidOperationException();

        public void Pause()
        {
        }
    }

    [Fact]
    public void The_mixer_and_the_routing_screen_keep_each_others_config()
    {
        var mixer = new MixerSession(_model, new SessionOptions
        {
            PanLaw = PanLaw.ConstantPower,
            Presets = new PresetStore(Path.Combine(_dir.FullName, "presets")),
            SyncFile = Path.Combine(_dir.FullName, "sync.json"),
            ConfigFile = ConfigFile,
        });
        var routing = NewSession();

        routing.AddSink();
        routing.Write();
        mixer.Select(Source.FromInput(Input.ADAT3));
        mixer.ToggleHidden(); // saves config.toml after the routing screen did

        var config = BbfmixConfig.Load(ConfigFile);
        Assert.Single(config.PipeWire.Sinks);
        Assert.Equal(["adat3"], config.Hidden);
    }

    [Fact]
    public void After_a_mode_switch_the_file_targets_the_other_nodes_until_written_again()
    {
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            """);
        var session = NewSession();
        session.Write();
        Assert.Equal(GeneratedFileState.UpToDate, session.FileState);

        // In PC mode the Babyface's nodes end in -05 instead of -00.
        SwitchToPcMode();
        session.Refresh();
        Assert.Equal(GeneratedFileState.OtherNodes, session.FileState);
        Assert.EndsWith("-00.pro-output-0", session.FileNodes!.Playback);

        session.Write();
        Assert.Equal(GeneratedFileState.UpToDate, session.FileState);
        Assert.Contains("-05.pro-output-0", File.ReadAllText(session.FilePath));
    }

    private void SwitchToPcMode()
    {
        _host.Nodes.RemoveAll(n => n.StartsWith("alsa_", StringComparison.Ordinal));
        _host.Nodes.AddRange([
            "alsa_output.usb-RME_Babyface_Pro__0000-05.pro-output-0",
            "alsa_input.usb-RME_Babyface_Pro__0000-05.pro-input-0",
        ]);
    }

    [Fact]
    public void Follow_moves_the_file_to_the_new_modes_nodes_and_restarts_pipewire()
    {
        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            inputs = ["in4"]
            """);
        var session = NewSession();
        session.Write();
        var written = File.ReadAllText(session.FilePath);

        // Nothing to do while the file targets the nodes in PipeWire.
        Assert.Equal(FollowOutcome.UpToDate, PipeWireFollow.Run(_host, session.Profile).Outcome);
        Assert.Equal(0, _host.Restarts);

        // The profile was edited since: following the mode must not write that too.
        File.WriteAllText(ConfigFile, "");
        SwitchToPcMode();
        var follow = PipeWireFollow.Run(_host, new PipeWireProfile());
        Assert.Equal(FollowOutcome.Restarted, follow.Outcome);
        Assert.Equal(1, _host.Restarts);
        var after = File.ReadAllText(session.FilePath);
        Assert.Equal(written.Replace("-00.pro-", "-05.pro-", StringComparison.Ordinal), after);
        Assert.Equal("alsa_input.usb-RME_Babyface_Pro__0000-05.pro-input-0", PipeWireConfig.TargetsOf(after)!.Capture);

        Assert.Equal(FollowOutcome.UpToDate, PipeWireFollow.Run(_host, new PipeWireProfile()).Outcome);
    }

    [Fact]
    public void Follow_does_nothing_without_a_generated_file_or_a_babyface()
    {
        Assert.Equal(FollowOutcome.NoFile, PipeWireFollow.Run(_host, new PipeWireProfile()).Outcome);

        File.WriteAllText(ConfigFile, """
            [[pipewire.sink]]
            name = "desktop"
            playback = ["pcm-an2", "pcm-ph4"]
            """);
        NewSession().Write();
        _host.Nodes.RemoveAll(n => n.StartsWith("alsa_", StringComparison.Ordinal));
        Assert.Equal(FollowOutcome.NoBabyface, PipeWireFollow.Run(_host, new PipeWireProfile()).Outcome);
        Assert.Equal(0, _host.Restarts);
    }
}
