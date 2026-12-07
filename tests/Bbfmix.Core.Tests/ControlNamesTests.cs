using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Tests;

public class ControlNamesTests
{
    private sealed record FixtureControl(string Name, ControlType Type, long Min, long Max, string[] Items);

    /// <summary>The control list captured from a real Babyface Pro FS.</summary>
    private static List<FixtureControl> LoadFixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "babyface-controls.txt");
        return [.. File.ReadAllLines(path)
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('|'))
            .Select(p => new FixtureControl(
                p[1],
                p[2] switch { "INTEGER" => ControlType.Integer, "BOOLEAN" => ControlType.Boolean, "ENUMERATED" => ControlType.Enumerated, _ => ControlType.Other },
                p[4] == "" ? 0 : long.Parse(p[4]),
                p[5] == "" ? (p[2] == "ENUMERATED" ? p[6].Split(',').Length - 1 : 1) : long.Parse(p[5]),
                p[6] == "" ? [] : p[6].Split(',')))];
    }

    [Fact]
    public void Definitions_match_the_real_device_exactly()
    {
        var fixture = LoadFixture().ToDictionary(c => c.Name);
        var defined = ControlNames.AllDefinitions.ToDictionary(c => c.Name);

        Assert.Equal(314, fixture.Count);
        Assert.Empty(fixture.Keys.Except(defined.Keys));
        Assert.Empty(defined.Keys.Except(fixture.Keys));

        foreach (var (name, expected) in fixture)
        {
            var actual = defined[name];
            Assert.Equal(expected.Type, actual.Type);
            Assert.Equal(expected.Min, actual.Min);
            Assert.Equal(expected.Max, actual.Max);
            Assert.Equal(expected.Items, actual.Items);
        }
    }

    [Theory]
    [InlineData(SourceKind.Input, (int)Input.IN4, Output.PH3, "Line-IN4-PH3 Playback Volume")]
    [InlineData(SourceKind.Input, (int)Input.AN1, Output.AN2, "Mic-AN1-AN2 Playback Volume")]
    [InlineData(SourceKind.Input, (int)Input.ADAT8, Output.ADAT3, "Line-ADAT8-ADAT3 Playback Volume")]
    [InlineData(SourceKind.Playback, (int)Output.AN2, Output.PH3, "PCM-AN2-PH3 Playback Volume")]
    [InlineData(SourceKind.Playback, (int)Output.PH4, Output.PH4, "PCM-PH4-PH4 Playback Volume")]
    public void Route_names_follow_the_kernel(SourceKind kind, int index, Output output, string expected)
    {
        Assert.Equal(expected, ControlNames.Route(new Source(kind, index), output));
    }

    [Fact]
    public void Input_setting_names()
    {
        Assert.Equal("Mic-AN2 Gain", ControlNames.Gain(Input.AN2));
        Assert.Equal("Line-IN3 Gain", ControlNames.Gain(Input.IN3));
        Assert.Null(ControlNames.Gain(Input.AS1));
        Assert.Equal("Mic-AN1 48V", ControlNames.Phantom(Input.AN1));
        Assert.Null(ControlNames.Phantom(Input.IN3));
        Assert.Equal("Mic-AN2 PAD", ControlNames.Pad(Input.AN2));
        Assert.Equal("Line-IN4 Sens.", ControlNames.Sensitivity(Input.IN4));
        Assert.Null(ControlNames.Sensitivity(Input.AN1));
        Assert.Equal("Main-Out ADAT8", ControlNames.OutputLevel(Output.ADAT8));
    }

    [Theory]
    [InlineData("PCM-AN1-PH3 Playback Volume", ValueKind.Volume)]
    [InlineData("Main-Out PH3", ValueKind.Volume)]
    [InlineData("Mic-AN1 Gain", ValueKind.MicGain)]
    [InlineData("Line-IN4 Gain", ValueKind.LineGain)]
    [InlineData("Mic-AN1 48V", ValueKind.Other)]
    [InlineData("Sample Clock Source", ValueKind.Other)]
    public void Value_kinds(string name, ValueKind kind) => Assert.Equal(kind, ControlNames.KindOf(name));
}
