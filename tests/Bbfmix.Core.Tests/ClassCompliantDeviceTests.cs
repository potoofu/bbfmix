using Bbfmix.Core.Alsa;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Core.Tests;

public class ClassCompliantDeviceTests
{
    private readonly FakeMixerBackend _backend = new();
    private readonly ClassCompliantDevice _model;

    public ClassCompliantDeviceTests() => _model = new ClassCompliantDevice(_backend);

    [Fact]
    public void Fake_backend_has_every_expected_control() => Assert.Empty(_model.MissingControls());

    [Fact]
    public void Set_mix_writes_both_sides_of_the_pair()
    {
        var in4 = Source.FromInput(Input.IN4);
        _model.SetMix(in4, OutputPair.Phones, new Mix(0, 0), PanLaw.ConstantPower);

        Assert.Equal(23170, _backend.Read("Line-IN4-PH3 Playback Volume"));
        Assert.Equal(23170, _backend.Read("Line-IN4-PH4 Playback Volume"));
        Assert.Equal(0, _backend.Read("Line-IN4-AN1 Playback Volume"));

        var mix = _model.GetMix(in4, OutputPair.Phones, PanLaw.ConstantPower);
        Assert.Equal(0, mix.LevelDb, 2);
        Assert.Equal(0, mix.Pan, 1);
    }

    [Fact]
    public void Balance_law_writes_unity_at_centre()
    {
        _model.SetMix(Source.FromPlayback(Output.PH3), OutputPair.Phones, new Mix(0, 0), PanLaw.Balance);
        Assert.Equal(32768, _backend.Read("PCM-PH3-PH3 Playback Volume"));
        Assert.Equal(32768, _backend.Read("PCM-PH3-PH4 Playback Volume"));
    }

    [Fact]
    public void Route_and_output_levels_in_db()
    {
        _model.SetRouteDb(Source.FromPlayback(Output.AN2), Output.PH3, 0);
        Assert.Equal(32768, _backend.Read("PCM-AN2-PH3 Playback Volume"));

        _model.SetOutputLevelDb(Output.PH4, -6.0206);
        Assert.Equal(16385, _backend.Read("Main-Out PH4")); // kernel quirk: bit 0 reads as set
        Assert.Equal(16384, _model.GetOutputLevelRaw(Output.PH4));
        Assert.Equal(-6.02, _model.GetOutputLevelDb(Output.PH4), 2);
    }

    [Fact]
    public void Output_levels_are_written_as_even_values()
    {
        // -6.0203 dB is raw 16385; bbfmix writes 16384 so the kernel can't mistake it for "no change".
        Assert.Equal(16385, Levels.DbToRaw(-6.0203));
        _model.SetOutputLevelDb(Output.AN1, -6.0203);
        Assert.Equal(16384, _model.GetOutputLevelRaw(Output.AN1));

        Assert.True(_model.IsOutputLevelUnknown(Output.AN2)); // fresh: the kernel reads 1
        _model.SetOutputLevelDb(Output.AN2, 0);
        Assert.Equal(32768, _model.GetOutputLevelRaw(Output.AN2));
        Assert.False(_model.IsOutputLevelUnknown(Output.AN2));
    }

    [Fact]
    public void Input_settings()
    {
        _model.SetGainDb(Input.AN1, 32.4);
        Assert.Equal(32, _backend.Read("Mic-AN1 Gain"));
        Assert.Equal(32, _model.GetGainDb(Input.AN1));

        _model.SetGainDb(Input.IN4, 4.5);
        Assert.Equal(9, _backend.Read("Line-IN4 Gain"));
        Assert.Equal(4.5, _model.GetGainDb(Input.IN4));

        _model.SetPhantom(Input.AN2, true);
        Assert.True(_model.GetPhantom(Input.AN2));
        _model.SetPad(Input.AN1, true);
        Assert.True(_model.GetPad(Input.AN1));
        _model.SetSensitivity(Input.IN3, LineSensitivity.Plus4dBu);
        Assert.Equal(LineSensitivity.Plus4dBu, _model.GetSensitivity(Input.IN3));
        _model.SetClockSource(ClockSource.Internal);
        Assert.Equal(ClockSource.Internal, _model.GetClockSource());
    }

    [Fact]
    public void Settings_an_input_does_not_have_are_errors()
    {
        Assert.Throws<MixerException>(() => _model.SetGainDb(Input.AS1, 3));
        Assert.Throws<MixerException>(() => _model.SetPhantom(Input.IN3, true));
        Assert.Throws<MixerException>(() => _model.GetSensitivity(Input.AN1));
    }

    [Fact]
    public void Describes_values()
    {
        Assert.Equal("0.0 dB (raw 32768)", _model.Describe("PCM-PH3-PH3 Playback Volume", 32768));
        Assert.StartsWith("unknown", _model.Describe("Main-Out AN1", 1));
        Assert.StartsWith("-6.0 dB (raw 16385;", _model.Describe("Main-Out AN1", 16385));
        Assert.Equal("+30 dB (raw 30)", _model.Describe("Mic-AN1 Gain", 30));
        Assert.Equal("+4.5 dB (raw 9)", _model.Describe("Line-IN3 Gain", 9));
        Assert.Equal("on", _model.Describe("Mic-AN1 48V", 1));
        Assert.Equal("+4dBu", _model.Describe("Line-IN4 Sens.", 1));
        Assert.Equal("Internal", _model.Describe("Sample Clock Source", 1));
    }

    [Fact]
    public void Finds_cards_by_name_id_or_number()
    {
        AlsaMixerBackend.CardEntry[] cards =
        [
            new(0, "PCH", "HDA Intel PCH"),
            new(2, "Pro12345678", "Babyface Pro (12345678)"),
        ];

        Assert.Equal(2, AlsaMixerBackend.FindCard(cards, null)?.Index);
        Assert.Equal(2, AlsaMixerBackend.FindCard(cards, "pro12345678")?.Index);
        Assert.Equal(0, AlsaMixerBackend.FindCard(cards, "hw:0")?.Index);
        Assert.Equal(0, AlsaMixerBackend.FindCard(cards, "0")?.Index);
        Assert.Null(AlsaMixerBackend.FindCard(cards, "5"));
        Assert.Null(AlsaMixerBackend.FindCard([cards[0]], null));
    }
}
