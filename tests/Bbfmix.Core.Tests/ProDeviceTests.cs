using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Devices.Pro;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Session;

namespace Bbfmix.Core.Tests;

public sealed class ProDeviceTests
{
    private readonly TableMixerBackend _backend = ProDevice.CreateFake();
    private readonly ProDevice _device;

    public ProDeviceTests() => _device = new ProDevice(_backend);

    private static readonly Source In4 = Source.FromInput(Input.IN4);
    private static readonly Source Pcm12 = Source.StereoPlayback(Output.AN1);
    private static readonly Source Adat34 = Source.StereoInput(Input.ADAT3);

    [Fact]
    public void The_fake_has_every_control_recorded_and_bbfmix_finds_all_it_uses()
    {
        Assert.Equal(240, _backend.Controls.Count);
        Assert.Empty(_device.MissingControls());
        Assert.Equal(ProControls.Used.Count, _device.ExpectedControlCount);
        Assert.Equal(84 + 6 + 4 + 4 + 3, _device.ExpectedControlCount);
    }

    [Fact]
    public void The_mode_is_told_by_the_cards_controls()
    {
        Assert.IsType<ProDevice>(MixerDevices.For(_backend));
        Assert.IsType<ClassCompliantDevice>(MixerDevices.For(new FakeMixerBackend()));
        using var reconnecting = new ReconnectingBackend(ProDevice.CreateFake());
        Assert.Equal(DeviceMode.Pro, MixerDevices.For(reconnecting).Mode);
        Assert.True(MixerDevices.IsFake(reconnecting));
    }

    [Fact]
    public void Sources_are_four_mono_inputs_then_stereo_pairs()
    {
        Assert.Equal(
            ["an1", "an2", "in3", "in4", "as12", "adat34", "adat56", "adat78", "pcm-an12", "pcm-ph34", "pcm-as12", "pcm-adat34", "pcm-adat56", "pcm-adat78"],
            _device.Sources.Select(s => s.Key));
        Assert.Equal(["Mic 1", "S/PDIF", "ADAT 3/4", "PCM PH3/4"], new[] { 0, 4, 5, 9 }.Select(i => _device.Sources[i].Label));
    }

    [Theory]
    [InlineData("an1", "AN1 Playback Volume", 0)]
    [InlineData("in4", "AN4 Playback Volume", 3)]
    [InlineData("as1/2", "AS1/2 Playback Volume", 4)]
    [InlineData("adat78", "ADAT7/8 Playback Volume", 7)]
    [InlineData("pcm-an12", "PB1 Playback Volume", 8)]
    [InlineData("pcm-ph3", "PB2 Playback Volume", 9)] // one side of a playback pair is mixed as the pair
    [InlineData("pcm:adat8", "PB6 Playback Volume", 13)]
    public void Sources_parse_to_the_drivers_matrix_controls(string key, string name, int index)
    {
        Assert.True(_device.TryParseSource(key, out var source));
        Assert.Equal(new ControlId(name, index), ProControls.Route(source, OutputPair.Main));
        Assert.Equal(new ControlId(name, 14 + index), ProControls.Route(source, OutputPair.Phones));
        Assert.True(_backend.HasControl(ProControls.Route(source, OutputPair.Adat78)));
    }

    [Fact]
    public void Inputs_not_in_pc_mode_alone_dont_parse()
    {
        Assert.False(_device.TryParseSource("as1", out _));
        Assert.False(_device.TryParseSource("adat5", out _));
    }

    [Fact]
    public void Masters_and_matrix_share_names_but_not_indexes()
    {
        Assert.Equal(new ControlId("AS1/2 Playback Volume", 2), ProControls.Master(OutputPair.Spdif));
        Assert.Equal(new ControlId("AS1/2 Playback Volume", 4), ProControls.Route(Source.StereoInput(Input.AS1), OutputPair.Main));
        Assert.Equal(ProValueKind.Master, ProControls.KindOf(ProControls.Master(OutputPair.Spdif)));
        Assert.Equal(ProValueKind.StereoRoute, ProControls.KindOf(ProControls.Route(Source.StereoInput(Input.AS1), OutputPair.Main)));
        Assert.Equal(ProValueKind.MonoRoute, ProControls.KindOf(ProControls.Route(In4, OutputPair.Adat78)));
    }

    [Fact]
    public void Values_on_load_read_as_the_driver_set_them()
    {
        // The driver puts PB1 into the outputs at 0 dB, the analog masters at −20 dB and 48V on Mic 1.
        Assert.Equal(new Mix(0, 0), _device.GetMix(Pcm12, OutputPair.Main, PanLaw.ConstantPower));
        Assert.Equal(-20, _device.GetOutputLevelDb(Output.PH3));
        Assert.Equal(0, _device.GetOutputLevelDb(Output.ADAT8));
        Assert.True(_device.GetPhantom(Input.AN1));
        Assert.False(_device.GetPhantom(Input.AN2));
        Assert.Equal(LineSensitivity.Minus10dBV, _device.GetSensitivity(Input.IN3));
        Assert.Equal(ClockSource.Internal, _device.GetClockSource());
        Assert.False(_device.IsOutputLevelUnknown(Output.AN1));
    }

    [Fact]
    public void A_mono_source_is_panned_and_0_dB_is_the_drivers_0x16a0()
    {
        _device.SetMix(In4, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        Assert.Equal([0x16a0, 0], _backend.ReadValues(ProControls.Route(In4, OutputPair.Phones)));

        _device.SetMix(In4, OutputPair.Phones, new Mix(-6, 30), PanLaw.ConstantPower);
        var mix = _device.GetMix(In4, OutputPair.Phones, PanLaw.ConstantPower);
        Assert.Equal(-6, mix.LevelDb, 1);
        Assert.Equal(30, mix.Pan, 0);
        Assert.True(_device.Holds(In4, OutputPair.Phones, new Mix(-6, 30), PanLaw.ConstantPower));
    }

    [Fact]
    public void A_stereo_source_has_a_balance_whatever_the_pan_law()
    {
        _device.SetMix(Adat34, OutputPair.Main, new Mix(0, 0), PanLaw.ConstantPower);
        Assert.Equal([0x2000, 0x2000], _backend.ReadValues(ProControls.Route(Adat34, OutputPair.Main)));

        _device.SetMix(Adat34, OutputPair.Main, new Mix(-6, 50), PanLaw.ConstantPower);
        var mix = _device.GetMix(Adat34, OutputPair.Main, PanLaw.ConstantPower);
        Assert.Equal(-6, mix.LevelDb, 1);
        Assert.Equal(50, mix.Pan, 0);
        Assert.Equal(-12, _device.GetRouteDb(Adat34, Output.AN1), 1);
        Assert.Equal(-6, _device.GetRouteDb(Adat34, Output.AN2), 1);
    }

    [Fact]
    public void Single_routes_and_output_levels_change_one_side_only()
    {
        _device.SetRouteDb(In4, Output.ADAT6, -12);
        Assert.Equal(double.NegativeInfinity, _device.GetRouteDb(In4, Output.ADAT5));
        Assert.Equal(-12, _device.GetRouteDb(In4, Output.ADAT6), 1);

        _device.SetOutputLevelDb(Output.PH4, -3.5);
        Assert.Equal([141, 174], _backend.ReadValues(ProControls.Master(OutputPair.Phones)));
        Assert.Equal(-20, _device.GetOutputLevelDb(Output.PH3));
        Assert.Equal(-3.5, _device.GetOutputLevelDb(Output.PH4));
    }

    [Fact]
    public void Input_settings_use_the_drivers_indexes_and_items()
    {
        _device.SetGainDb(Input.AN2, 40);
        _device.SetGainDb(Input.IN4, 20); // line inputs go to 9 dB
        _device.SetPad(Input.AN2, true);
        _device.SetSensitivity(Input.IN4, LineSensitivity.Plus4dBu);

        Assert.Equal(40, _backend.Read(new ControlId("Mic 1 Capture Volume", 1)));
        Assert.Equal(9, _device.GetGainDb(Input.IN4));
        Assert.Equal(1, _backend.Read(new ControlId("Pad Mic 1", 1)));
        Assert.Equal([1, 0], _backend.ReadValues(ProControls.InstrumentRefLevel)); // IN3 −10dBV, IN4 +4dBu
        Assert.Throws<MixerException>(() => _device.SetPhantom(Input.IN3, true));
    }

    [Fact]
    public void Only_the_optical_format_of_the_spdif_switches_exists()
    {
        Assert.True(_device.Has(DeviceSwitch.SpdifOptical));
        Assert.False(_device.Has(DeviceSwitch.SpdifPro));
        _device.SetSwitch(DeviceSwitch.SpdifOptical, true);
        Assert.Equal(1, _backend.Read(ProControls.OpticalOutFormat));
        Assert.Throws<MixerException>(() => _device.SetSwitch(DeviceSwitch.SpdifEmphasis, true));
    }

    [Fact]
    public void Values_are_described_on_their_own_scale()
    {
        Assert.Equal("0.0 dB", _device.Describe(ProControls.Route(Pcm12, OutputPair.Main), 8192, brief: true));
        Assert.Equal("0.0 dB", _device.Describe(ProControls.Route(In4, OutputPair.Main), 0x16a0, brief: true));
        Assert.Equal("-20.0 dB (raw 141)", _device.Describe(ProControls.Master(OutputPair.Main), 141));
        Assert.Equal("Optical In", _device.Describe(ProControls.ClockSource, 1));
    }

    [Fact]
    public void A_preset_sets_the_matrix_and_settings_and_then_matches()
    {
        var preset = new Preset
        {
            Mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>
            {
                [OutputPair.Phones] = new Dictionary<Source, Mix> { [Source.StereoPlayback(Output.PH3)] = new(0, 0), [In4] = new(-10, 20) },
            },
            Inputs = new Dictionary<Input, InputSettings> { [Input.AN1] = new(30, Phantom: false, Pad: false) },
            OutputLevels = new Dictionary<Output, double> { [Output.AN1] = -10 },
        };

        var diff = _device.Diff(preset);
        Assert.Contains(diff, c => c.Control == "PB1 Playback Volume #8 L" && c.CurrentText == "0.0 dB" && c.TargetText == "-inf dB");
        Assert.Contains(diff, c => c.Control == "Phantom Power Mic 1" && c.TargetText == "off");
        Assert.DoesNotContain(diff, c => c.Control.StartsWith("PH3/4 Playback Volume", StringComparison.Ordinal)); // not listed: kept

        var result = _device.Apply(preset, resync: true);
        Assert.True(result.Written > 0);
        Assert.Empty(_device.Diff(preset));
        Assert.Equal([161, 141], _backend.ReadValues(ProControls.Master(OutputPair.Main)));
        Assert.Equal(new Mix(0, 0), _device.GetMix(Source.StereoPlayback(Output.PH3), OutputPair.Phones, PanLaw.ConstantPower));
        Assert.Equal(double.NegativeInfinity, _device.GetMix(Pcm12, OutputPair.Main, PanLaw.ConstantPower).LevelDb);
    }

    [Fact]
    public void A_captured_preset_keeps_the_stereo_sources_through_toml()
    {
        _device.SetMix(Adat34, OutputPair.Spdif, new Mix(-6, -20), PanLaw.ConstantPower);
        var preset = Preset.Capture(_device, PanLaw.ConstantPower);
        var parsed = PresetToml.Parse(PresetToml.Write(preset), "pc.toml");

        Assert.Equal(new Mix(-6, -20), parsed.Mixes[OutputPair.Spdif][Adat34]);
        Assert.Empty(_device.Diff(parsed));
    }

    [Fact]
    public void The_mixer_session_works_on_pc_mode()
    {
        var dir = Directory.CreateTempSubdirectory("bbfmix-test-");
        using var session = new MixerSession(_device, new SessionOptions
        {
            PanLaw = PanLaw.ConstantPower,
            Presets = new PresetStore(Path.Combine(dir.FullName, "presets")),
            SyncFile = Path.Combine(dir.FullName, "sync.json"),
        });
        _device.SetMix(Adat34, OutputPair.Phones, new Mix(-6, 0), PanLaw.ConstantPower);
        _device.SetMix(In4, OutputPair.Phones, new Mix(-6, 0), PanLaw.ConstantPower);
        session.Pair = OutputPair.Phones;
        session.Select(Adat34);
        session.ToggleSolo();
        Assert.Equal(Adat34, session.SoloedSource);
        session.EndSolos();
        Assert.Null(session.SoloedSource);
        Assert.Equal(-6, _device.GetMix(In4, OutputPair.Phones, PanLaw.ConstantPower).LevelDb, 1);
        dir.Delete(recursive: true);
    }
}
