using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;

namespace Bbfmix.Core.Tests;

public class ChannelsTests
{
    [Theory]
    [InlineData("an1", Input.AN1)]
    [InlineData("MIC1", Input.AN1)]
    [InlineData("xlr2", Input.AN2)]
    [InlineData("in4", Input.IN4)]
    [InlineData("line3", Input.IN3)]
    [InlineData("as2", Input.AS2)]
    [InlineData("adat7", Input.ADAT7)]
    public void Parses_inputs(string text, Input expected)
    {
        Assert.True(Channels.TryParseInput(text, out var input));
        Assert.Equal(expected, input);
    }

    [Fact]
    public void The_pc_mode_drivers_names_of_the_line_inputs_are_accepted_but_not_as_outputs()
    {
        Assert.True(Channels.TryParseSource("AN3", out var source));
        Assert.Equal(Source.FromInput(Input.IN3), source);
        Assert.Equal("in3", source.Key);
        Assert.True(Channels.TryParseInput("an4", out var input));
        Assert.Equal(Input.IN4, input);
        Assert.False(Channels.TryParseSource("pcm-an3", out _));
        Assert.False(Channels.TryParseOutput("an3", out _));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("ph3")]
    [InlineData("")]
    [InlineData("mic3")]
    public void Rejects_bad_inputs(string text) => Assert.False(Channels.TryParseInput(text, out _));

    [Fact]
    public void Parses_pairs_and_single_outputs()
    {
        Assert.True(Channels.TryParseOutputTarget("phones", out var phones));
        Assert.Equal(new OutputTarget(Output.PH3, Output.PH4), phones);

        Assert.True(Channels.TryParseOutputTarget("ADAT7/8", out var adat));
        Assert.Equal(new OutputTarget(Output.ADAT7, Output.ADAT8), adat);

        Assert.True(Channels.TryParseOutputTarget("ph4", out var ph4));
        Assert.Equal(OutputTarget.Single(Output.PH4), ph4);
        Assert.False(ph4.IsPair);

        Assert.False(Channels.TryParseOutputTarget("in3", out _));
        Assert.False(Channels.TryParseOutputTarget("0", out _));
    }

    [Fact]
    public void Parses_sources()
    {
        Assert.True(Channels.TryParseSource("in4", out var in4));
        Assert.Equal(Source.FromInput(Input.IN4), in4);

        Assert.True(Channels.TryParseSource("pcm-ph3", out var pcm));
        Assert.Equal(Source.FromPlayback(Output.PH3), pcm);

        Assert.True(Channels.TryParseSource("PCM:an2", out var pcm2));
        Assert.Equal(Source.FromPlayback(Output.AN2), pcm2);

        Assert.False(Channels.TryParseSource("pcm-in3", out _));
        Assert.False(Channels.TryParseSource("ph3", out _));
    }

    [Fact]
    public void Pairs_map_to_their_outputs()
    {
        Assert.Equal((Output.AN1, Output.AN2), Channels.Outputs(OutputPair.Main));
        Assert.Equal((Output.PH3, Output.PH4), Channels.Outputs(OutputPair.Phones));
        Assert.Equal((Output.ADAT7, Output.ADAT8), Channels.Outputs(OutputPair.Adat78));
        Assert.Equal(OutputPair.Spdif, Channels.PairOf(Output.AS2));
    }

    [Fact]
    public void Source_keys_round_trip()
    {
        foreach (var source in Channels.AllSources)
        {
            Assert.True(Channels.TryParseSource(source.Key, out var parsed));
            Assert.Equal(source, parsed);
        }

        Assert.Equal(24, Channels.AllSources.Count);
    }
}
