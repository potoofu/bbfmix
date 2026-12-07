using Bbfmix.Core.Config;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.Pro;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Session;

namespace Bbfmix.Core.Tests;

public sealed class PresetModesTests
{
    private static readonly Source In4 = Source.FromInput(Input.IN4);

    private static Preset Cc(params (OutputPair Pair, Source Source, Mix Mix)[] routes) => new()
    {
        Mode = DeviceMode.ClassCompliant,
        Mixes = routes.GroupBy(r => r.Pair).ToDictionary(
            g => g.Key,
            g => (IReadOnlyDictionary<Source, Mix>)g.ToDictionary(r => r.Source, r => r.Mix)),
    };

    [Fact]
    public void A_preset_in_its_own_mode_is_used_as_it_is()
    {
        var preset = Cc((OutputPair.Main, In4, new Mix(-6, 0)));
        var fit = PresetModes.For(preset, DeviceMode.ClassCompliant);

        Assert.Same(preset, fit.Preset);
        Assert.False(fit.FromOtherMode);
        Assert.True(fit.IsExact);
    }

    [Fact]
    public void Single_playback_channels_from_two_pairs_cant_be_used_in_pc_mode()
    {
        // The usual desktop routing: PCM AN2 on the left of the phones, PCM PH4 on the right.
        var preset = Cc(
            (OutputPair.Phones, Source.FromPlayback(Output.AN2), new Mix(0, -100)),
            (OutputPair.Phones, Source.FromPlayback(Output.PH4), new Mix(0, 100)));
        var fit = PresetModes.For(preset, DeviceMode.Pro);

        Assert.True(fit.FromOtherMode);
        Assert.False(fit.IsExact);
        Assert.Contains("pcm-an2", Assert.Single(fit.Skipped)); // the right side of PCM AN1/2, panned left

        Assert.Contains("Clock AutoSync → Internal", Assert.Single(fit.Changed));
        Assert.Equal(DeviceMode.Pro, fit.Preset.Mode);
        Assert.Equal(ClockSource.Internal, fit.Preset.Device.Clock);
        // PCM PH4 on the right is PCM PH3/4 with the balance fully right.
        Assert.Equal(new Mix(0, 100), Assert.Single(fit.Preset.Mixes[OutputPair.Phones]).Value);
    }

    [Fact]
    public void A_left_and_right_channel_become_a_stereo_pair_with_a_balance()
    {
        var preset = Cc(
            (OutputPair.Main, Source.FromInput(Input.ADAT3), new Mix(-6, -100)),
            (OutputPair.Main, Source.FromInput(Input.ADAT4), new Mix(-12, 100)),
            (OutputPair.Main, Source.FromPlayback(Output.AN1), new Mix(0, -100)),
            (OutputPair.Main, Source.FromPlayback(Output.AN2), new Mix(0, 100)),
            (OutputPair.Main, In4, new Mix(-3, 40)));
        var fit = PresetModes.For(preset, DeviceMode.Pro);

        Assert.True(fit.IsExact);
        var main = fit.Preset.Mixes[OutputPair.Main];
        Assert.Equal(new Mix(0, 0), main[Source.StereoPlayback(Output.AN1)]);
        Assert.Equal(new Mix(-3, 40), main[In4]);
        var adat = main[Source.StereoInput(Input.ADAT3)];
        Assert.Equal(-6, adat.LevelDb, 6);
        Assert.Equal(-49.9, adat.Pan, 1); // the right side is 6 dB down: half the amplitude
    }

    [Fact]
    public void A_pc_preset_becomes_two_panned_channels_per_pair_and_back()
    {
        var pc = new Preset
        {
            Mode = DeviceMode.Pro,
            Device = new DeviceSettings(ClockSource.Internal),
            Mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>>
            {
                [OutputPair.Phones] = new Dictionary<Source, Mix> { [Source.StereoPlayback(Output.PH3)] = new(-6, 50), [In4] = new(-10, 0) },
            },
            Inputs = new Dictionary<Input, InputSettings> { [Input.IN3] = new(null, Sensitivity: LineSensitivity.Boost) },
        };

        var cc = PresetModes.For(pc, DeviceMode.ClassCompliant);
        Assert.True(cc.IsExact);
        Assert.Contains(cc.Changed, c => c.Contains("Boost", StringComparison.Ordinal));
        var phones = cc.Preset.Mixes[OutputPair.Phones];
        Assert.Equal(new Mix(-12.02, -100), phones[Source.FromPlayback(Output.PH3)]);
        Assert.Equal(new Mix(-6, 100), phones[Source.FromPlayback(Output.PH4)]);
        Assert.Equal(LineSensitivity.Minus10dBV, cc.Preset.Inputs[Input.IN3].Sensitivity);

        var back = PresetModes.For(cc.Preset, DeviceMode.Pro);
        Assert.True(back.IsExact);
        var pair = back.Preset.Mixes[OutputPair.Phones][Source.StereoPlayback(Output.PH3)];
        Assert.Equal(-6, pair.LevelDb, 2);
        Assert.Equal(50, pair.Pan, 0);
    }

    [Fact]
    public void The_mode_is_saved_with_the_preset_and_old_files_are_class_compliant()
    {
        var pc = new Preset { Mode = DeviceMode.Pro };
        Assert.Contains("mode = \"pc\"", PresetToml.Write(pc));
        Assert.Equal(DeviceMode.Pro, PresetToml.Parse(PresetToml.Write(pc), "pc.toml").Mode);
        Assert.Equal(DeviceMode.ClassCompliant, PresetToml.Parse("[mixes.main]\nin4 = { level = -12, pan = 0 }", "old.toml").Mode);
        Assert.Throws<ConfigException>(() => PresetToml.Parse("mode = \"usb3\"", "bad.toml"));
    }

    [Fact]
    public void Each_mode_has_its_own_active_preset()
    {
        var dir = Directory.CreateTempSubdirectory("bbfmix-test-");
        var path = Path.Combine(dir.FullName, "config.toml");
        new BbfmixConfig { ActivePreset = "desktop" }.WithActivePreset(DeviceMode.Pro, "pc-desk").Save(path);

        var config = BbfmixConfig.Load(path);
        Assert.Equal("desktop", config.ActivePresetFor(DeviceMode.ClassCompliant));
        Assert.Equal("pc-desk", config.ActivePresetFor(DeviceMode.Pro));
        dir.Delete(recursive: true);
    }

    [Fact]
    public void The_mixer_refuses_a_preset_that_would_lose_routes_in_pc_mode()
    {
        var dir = Directory.CreateTempSubdirectory("bbfmix-test-");
        var store = new PresetStore(Path.Combine(dir.FullName, "presets"));
        store.Save("desktop", Cc(
            (OutputPair.Phones, Source.FromPlayback(Output.AN2), new Mix(0, -100)),
            (OutputPair.Phones, Source.FromPlayback(Output.PH4), new Mix(0, 100))));
        store.Save("monitor", Cc((OutputPair.Phones, In4, new Mix(-20, 0))));
        var backend = ProDevice.CreateFake();
        var device = new ProDevice(backend);
        using var session = new MixerSession(device, new SessionOptions
        {
            PanLaw = PanLaw.ConstantPower,
            Presets = store,
            SyncFile = Path.Combine(dir.FullName, "sync.json"),
            ConfigFile = Path.Combine(dir.FullName, "config.toml"),
        });

        session.ApplyPreset("desktop");
        Assert.True(session.MessageIsError);
        Assert.Contains("not applied", session.Message);
        Assert.Equal(new Mix(0, 0), device.GetMix(Source.StereoPlayback(Output.AN1), OutputPair.Phones, PanLaw.ConstantPower)); // untouched

        session.ApplyPreset("monitor"); // only IN4: translates exactly
        Assert.False(session.MessageIsError);
        Assert.Contains("translated", session.Message);
        Assert.Equal(-20, device.GetMix(In4, OutputPair.Phones, PanLaw.ConstantPower).LevelDb, 1);
        Assert.Equal(ClockSource.Internal, device.GetClockSource());
        Assert.Equal("monitor", BbfmixConfig.Load(Path.Combine(dir.FullName, "config.toml")).ActivePresetFor(DeviceMode.Pro));
        Assert.Null(BbfmixConfig.Load(Path.Combine(dir.FullName, "config.toml")).ActivePreset);
        dir.Delete(recursive: true);
    }
}
