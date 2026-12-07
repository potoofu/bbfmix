using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Devices.Pro;
using Bbfmix.Core.Commands;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Tests;

public class SetRequestTests
{
    private static SetRequest Parse(string words, string? pan = null)
    {
        var request = SetRequest.Parse(words.Split(' '), pan, out var error);
        Assert.True(request is not null, error);
        return request;
    }

    private static string ParseError(string words, string? pan = null)
    {
        var request = SetRequest.Parse(words.Split(' '), pan, out var error);
        Assert.Null(request);
        Assert.NotNull(error);
        return error;
    }

    [Fact]
    public void Route_to_a_pair_with_pan()
    {
        var request = Assert.IsType<RouteSet>(Parse("phones in4 -12", "l30"));
        Assert.Equal(Source.FromInput(Input.IN4), request.Source);
        Assert.Equal(OutputTarget.Pair(OutputPair.Phones), request.Target);
        Assert.Equal(-12, request.LevelDb);
        Assert.Equal(-30, request.Pan);
        Assert.False(request.IsBoost);
    }

    [Fact]
    public void Route_to_a_single_output()
    {
        var request = Assert.IsType<RouteSet>(Parse("ph3 pcm-an2 0"));
        Assert.Equal(OutputTarget.Single(Output.PH3), request.Target);
        Assert.Equal(Source.FromPlayback(Output.AN2), request.Source);
    }

    [Fact]
    public void Levels_above_zero_are_boosts() => Assert.True(Parse("main mic1 +2").IsBoost);

    [Fact]
    public void Other_forms()
    {
        Assert.Equal(new OutputLevelSet(OutputTarget.Pair(OutputPair.Main), -6), Parse("main level -6"));
        Assert.Equal(new GainSet(Input.AN1, 30), Parse("mic1 gain 30"));
        Assert.Equal(new PhantomSet(Input.AN2, true), Parse("an2 48v on"));
        Assert.Equal(new PadSet(Input.AN1, false), Parse("an1 pad off"));
        Assert.Equal(new SensitivitySet(Input.IN4, LineSensitivity.Plus4dBu), Parse("in4 sens +4dbu"));
        Assert.Equal(new ClockSet(ClockSource.Internal), Parse("clock internal"));
        Assert.Equal(new SwitchSet("spdif-optical", DeviceSwitch.SpdifOptical, true), Parse("spdif-optical on"));
    }

    [Theory]
    [InlineData("phones", null, "2 or 3 words")]
    [InlineData("phones nothing -3", null, "Unknown source")]
    [InlineData("speakers in4 -3", null, "Unknown output")]
    [InlineData("phones in4 loud", null, "Invalid level")]
    [InlineData("ph3 in4 -3", "20", "needs an output pair")]
    [InlineData("phones in4 -3", "200", "Invalid pan")]
    [InlineData("as1 gain 3", null, "has no gain")]
    [InlineData("in3 48v on", null, "has no 48V")]
    [InlineData("an1 sens +4dbu", null, "no sensitivity")]
    [InlineData("an1 48v maybe", null, "on or off")]
    [InlineData("clock fast", null, "autosync or internal")]
    [InlineData("mic1 gain 30", "10", "--pan only applies")]
    [InlineData("clock internal", "10", "--pan only applies")]
    public void Reports_errors(string words, string? pan, string expected) =>
        Assert.Contains(expected, ParseError(words, pan));

    [Fact]
    public void Apply_changes_the_mixer()
    {
        using var backend = new FakeMixerBackend();
        var model = new ClassCompliantDevice(backend);

        Parse("phones pcm-ph3 0", "l100").Apply(model, PanLaw.ConstantPower);
        Parse("phones level -6.0206").Apply(model, PanLaw.ConstantPower);
        Parse("in4 gain 9").Apply(model, PanLaw.ConstantPower);

        Assert.Equal(32768, backend.Read("PCM-PH3-PH3 Playback Volume"));
        Assert.Equal(0, backend.Read("PCM-PH3-PH4 Playback Volume"));
        Assert.Equal(16384, model.GetOutputLevelRaw(Output.PH3));
        Assert.Equal(16384, model.GetOutputLevelRaw(Output.PH4));
        Assert.Equal(18, backend.Read("Line-IN4 Gain"));
    }

    [Fact]
    public void Each_mode_resolves_the_source_its_own_way()
    {
        var pc = new ProDevice(ProDevice.CreateFake());
        var cc = new ClassCompliantDevice(new FakeMixerBackend());

        var route = Assert.IsType<RouteSet>(Parse("phones pcm-ph3 -6").For(pc));
        Assert.Equal(Source.StereoPlayback(Output.PH3), route.Source);
        Assert.Equal(Source.FromPlayback(Output.PH3), Assert.IsType<RouteSet>(Parse("phones pcm-ph3 -6").For(cc)).Source);

        Assert.Equal(Source.StereoInput(Input.AS1), Assert.IsType<RouteSet>(Parse("main as1/2 -6").For(pc)).Source);
        Assert.Contains("no source as12", Assert.Throws<MixerException>(() => Parse("main as12 -6").For(cc)).Message);
        Assert.Contains("no source as1 ", Assert.Throws<MixerException>(() => Parse("main as1 -6").For(pc)).Message);
    }

    [Fact]
    public void Boost_is_parsed_but_only_pc_mode_has_it()
    {
        Assert.Equal(new SensitivitySet(Input.IN3, LineSensitivity.Boost), Parse("in3 sens boost"));
        Assert.Throws<MixerException>(() => Parse("in3 sens boost").Apply(new ClassCompliantDevice(new FakeMixerBackend()), PanLaw.ConstantPower));
    }
}
