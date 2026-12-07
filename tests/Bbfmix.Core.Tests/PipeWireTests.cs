using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Config;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Text;

namespace Bbfmix.Core.Tests;

public sealed class PipeWireTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bbfmix-pw-");

    public void Dispose() => _dir.Delete(recursive: true);

    private static readonly BabyfaceNodes Nodes = new(
        "alsa_output.usb-RME_Babyface_Pro__0000-00.pro-output-0",
        "alsa_input.usb-RME_Babyface_Pro__0000-00.pro-input-0");

    // The user's hand-written setup from docs/hardware.md, as a profile.
    private const string UserProfile = """
        [[pipewire.sink]]
        name = "desktop"
        description = "Desktop"
        playback = ["pcm-an2", "pcm-ph4"]
        inputs = ["in4"]
        default = true
        node_name = "default_stereo_sink"

        [[pipewire.source]]
        name = "mic"
        description = "Virtual Microphone"
        inputs = ["an1", "in4"]
        node_name = "virtual_mic_source"
        mixer_node_name = "virtual_mic_sink"
        """;

    private BbfmixConfig Load(string toml)
    {
        var path = Path.Combine(_dir.FullName, "config.toml");
        File.WriteAllText(path, toml);
        return BbfmixConfig.Load(path);
    }

    [Fact]
    public void Profile_is_read_from_config()
    {
        var profile = Load(UserProfile).PipeWire;

        var sink = Assert.Single(profile.Sinks);
        Assert.Equal("default_stereo_sink", sink.NodeName);
        Assert.Equal([Output.AN2, Output.PH4], sink.Playback);
        Assert.Equal([new InputFeed(Input.IN4)], sink.Inputs);
        Assert.True(sink.IsDefault);

        var source = Assert.Single(profile.Sources);
        Assert.Equal("virtual_mic_source", source.NodeName);
        Assert.Equal("virtual_mic_sink", source.MixerNodeName);
        Assert.Equal([new InputFeed(Input.AN1), new InputFeed(Input.IN4)], source.Inputs);
    }

    [Fact]
    public void Profile_survives_a_config_round_trip()
    {
        var config = Load(UserProfile + "\n" + """
            [[pipewire.sink]]
            name = "spdif"
            playback = ["pcm-as1", "pcm-as2"]
            inputs = ["as1/as2"]
            """);
        var path = Path.Combine(_dir.FullName, "again.toml");
        config.Save(path);
        Assert.Equal(config.PipeWire.Sinks, BbfmixConfig.Load(path).PipeWire.Sinks, new SinkComparer());
        Assert.Equal(config.PipeWire.Sources.Select(s => s.Inputs.Count), BbfmixConfig.Load(path).PipeWire.Sources.Select(s => s.Inputs.Count));
    }

    private sealed class SinkComparer : IEqualityComparer<VirtualSink>
    {
        public bool Equals(VirtualSink? a, VirtualSink? b) =>
            a!.Name == b!.Name && a.Description == b.Description && a.Playback.SequenceEqual(b.Playback)
            && a.Inputs.SequenceEqual(b.Inputs) && a.IsDefault == b.IsDefault && a.NodeName == b.NodeName;

        public int GetHashCode(VirtualSink s) => s.Name.GetHashCode(StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[[pipewire.sink]]\nname = \"a\"\nplayback = []", "one or two playback channels")]
    [InlineData("[[pipewire.sink]]\nname = \"a\"\nplayback = [\"an1\"]", "playback channels such as")]
    [InlineData("[[pipewire.sink]]\nname = \"a\"\nplayback = [\"pcm-an1\", \"pcm-an1\"]", "both sides")]
    [InlineData("[[pipewire.sink]]\nname = \"A B\"\nplayback = [\"pcm-an1\"]", "not valid")]
    [InlineData("[[pipewire.source]]\nname = \"m\"\ninputs = []", "no inputs")]
    [InlineData("[[pipewire.source]]\nname = \"m\"\ninputs = [\"pcm-an1\"]", "inputs such as")]
    [InlineData("[[pipewire.source]]\nname = \"m\"\ninputs = [\"in4\", \"in3/in4\"]", "twice")]
    [InlineData("[[pipewire.sink]]\nname = \"a\"\nplayback = [\"pcm-an1\"]\ndefault = true\n[[pipewire.sink]]\nname = \"b\"\nplayback = [\"pcm-an2\"]\ndefault = true", "More than one sink")]
    [InlineData("[[pipewire.sink]]\nname = \"a\"\nplayback = [\"pcm-an1\"]\n[[pipewire.source]]\nname = \"a\"\ninputs = [\"an1\"]", "used twice")]
    [InlineData("[[pipewire.sink]]\nname = \"a\"\nplayback = [\"pcm-an1\"]\ncolour = \"red\"", "unknown key")]
    public void Bad_profiles_are_rejected_with_a_reason(string toml, string expected)
    {
        var ex = Assert.Throws<ConfigException>(() => Load(toml));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Generated_config_routes_sinks_to_aux_channels_and_feeds_inputs()
    {
        var generated = PipeWireConfig.Generate(Load(UserProfile).PipeWire, Nodes);
        var text = System.Text.RegularExpressions.Regex.Replace(generated, " +", " "); // without the alignment

        Assert.StartsWith(PipeWireConfig.Header, generated);
        Assert.Equal(5, Count(text, "libpipewire-module-loopback")); // sink, IN4 into it, source, AN1 and IN4 into it
        Assert.Contains("node.name = \"default_stereo_sink\"", text);
        Assert.Contains("audio.position = [ AUX1 AUX3 ]", text); // PCM AN2, PCM PH4
        Assert.Contains($"target.object = \"{Nodes.Playback}\"", text);
        Assert.Contains("priority.session = 3000", text);
        Assert.Contains("audio.position = [ AUX3 ]", text); // IN4
        Assert.Contains("audio.position = [ AUX0 ]", text); // AN1
        Assert.Contains("target.object = \"virtual_mic_sink\"", text);
        Assert.Contains("media.class = \"Audio/Source\"", text);
        Assert.DoesNotContain("12345678", text);

        // The four streams to and from the Babyface (sink out, three feeds) wait for its nodes
        // instead of falling back to the default devices; the ones between bbfmix's own nodes don't.
        Assert.Equal(4, Count(text, "node.dont-fallback = true"));
        Assert.Equal(4, Count(text, "node.linger = true"));
        Assert.Matches(@"target\.object = ""alsa_input[^""]+""\s+node\.dont-fallback = true\s+node\.linger = true", text);
    }

    [Fact]
    public void The_file_tells_which_nodes_it_targets()
    {
        var pc = new BabyfaceNodes(
            "alsa_output.usb-RME_Babyface_Pro__0000-05.pro-output-0",
            "alsa_input.usb-RME_Babyface_Pro__0000-05.pro-input-0");
        var text = PipeWireConfig.Generate(Load(UserProfile).PipeWire, pc);

        Assert.Equal(pc, PipeWireConfig.TargetsOf(text));
        Assert.Equal(pc, PipeWireConfig.TargetsOf(text.ReplaceLineEndings("\r\n")));
        Assert.Null(PipeWireConfig.TargetsOf("context.modules = []"));
    }

    private static int Count(string text, string what) => text.Split(what).Length - 1;

    [Fact]
    public void A_stereo_feed_keeps_left_and_right()
    {
        var profile = new PipeWireProfile
        {
            Sources = [new VirtualSource("spdif", "S/PDIF in", [new InputFeed(Input.AS1, Input.AS2)])],
        };
        var text = PipeWireConfig.Generate(profile, Nodes);
        Assert.Contains("[ AUX4 AUX5 ]", text);
        Assert.Matches(@"target\.object\s+= ""bbfmix\.spdif\.mixer""\s+audio\.position\s+= \[ FL FR \]", text); // the feed keeps left and right
        Assert.Contains("bbfmix.spdif.as1-as2", text);
    }

    [Fact]
    public void A_mono_sink_uses_one_channel()
    {
        var profile = new PipeWireProfile { Sinks = [new VirtualSink("talk", "Talkback", [Output.ADAT3], [])] };
        var text = PipeWireConfig.Generate(profile, Nodes);
        Assert.Contains("[ MONO ]", text);
        Assert.Contains("[ AUX6 ]", text);
        Assert.Contains("\"bbfmix.talk\"", text);
    }

    [Fact]
    public void Babyface_nodes_are_found_in_pro_audio()
    {
        var json = Dump(
            ("alsa_output.usb-RME_Babyface_Pro__0000-00.pro-output-0", "PipeWire:Interface:Node"),
            ("alsa_input.usb-RME_Babyface_Pro__0000-00.pro-input-0", "PipeWire:Interface:Node"),
            ("alsa_output.pci-0000_00_1f.3.analog-stereo", "PipeWire:Interface:Node"));
        Assert.Equal(Nodes, PipeWireSystem.FindBabyface(json));
    }

    [Fact]
    public void Other_profiles_and_a_missing_babyface_are_explained()
    {
        var other = Dump(("alsa_output.usb-RME_Babyface_Pro__0000-00.analog-stereo", "PipeWire:Interface:Node"));
        Assert.Contains("Pro Audio", Assert.Throws<PipeWireException>(() => PipeWireSystem.FindBabyface(other)).Message);
        Assert.Contains("unplugged", Assert.Throws<PipeWireException>(() => PipeWireSystem.FindBabyface("[]")).Message);
    }

    private static string Dump(params (string Name, string Type)[] nodes) =>
        "[" + string.Join(",", nodes.Select((n, i) =>
            $$$"""{"id": {{{i}}}, "type": "{{{n.Type}}}", "info": {"props": {"node.name": "{{{n.Name}}}"} } }""")) + "]";

    [Fact]
    public void Conflicting_node_names_in_other_files_are_found()
    {
        File.WriteAllText(Path.Combine(_dir.FullName, "10-default-sink.conf"), """
            capture.props = {
              node.name        = "default_stereo_sink"
              # node.name = "virtual_mic_sink"
            }
            """);
        File.WriteAllText(Path.Combine(_dir.FullName, PipeWireConfig.FileName), "node.name = \"default_stereo_sink\"");

        var conflicts = PipeWireSystem.Conflicts(_dir.FullName, PipeWireSystem.NodeNames(Load(UserProfile).PipeWire));
        Assert.Equal([("10-default-sink.conf", "default_stereo_sink")], conflicts);
    }

    [Fact]
    public void Line_diff_shows_changes_with_context()
    {
        var diff = LineDiff.Compare("a\nb\nc\nd\ne\nf\ng\nh\ni\n", "a\nb\nC\nd\ne\nf\ng\nh\ni\nj\n");
        Assert.Equal([" a", " b", "-c", "+C", " d", " e", " …", " h", " i", "+j"], LineDiff.Format(diff));
        Assert.All(LineDiff.Compare("x\n", "x\n"), l => Assert.Equal(' ', l.Kind));
        Assert.Equal(["+x"], LineDiff.Format(LineDiff.Compare("", "x")));
    }
}
