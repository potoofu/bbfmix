using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Tests;

public sealed class PresetTests : IDisposable
{
    private readonly FakeMixerBackend _backend = new();
    private readonly ClassCompliantDevice _model;
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bbfmix-test-");

    public PresetTests() => _model = new ClassCompliantDevice(_backend);

    public void Dispose()
    {
        _backend.Dispose();
        _dir.Delete(recursive: true);
    }

    private static readonly Source In4 = Source.FromInput(Input.IN4);
    private static readonly Source PcmPh3 = Source.FromPlayback(Output.PH3);

    private void SetUpDesktopMix()
    {
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        _model.SetMix(In4, OutputPair.Phones, new Mix(-20, 25), PanLaw.ConstantPower);
        _model.SetGainDb(Input.AN1, 30);
        _model.SetPhantom(Input.AN1, true);
        _model.SetSensitivity(Input.IN3, LineSensitivity.Plus4dBu);
        _model.SetClockSource(ClockSource.Internal);
        _backend.Write("PCM-AN1-AN1 Playback Volume", 1); // bbfpromix-style -90 dB leftover
    }

    [Fact]
    public void Capture_records_audible_routes_and_all_input_settings()
    {
        SetUpDesktopMix();
        var preset = Preset.Capture(_model, PanLaw.ConstantPower, "test");

        var phones = Assert.Single(preset.Mixes).Value;
        Assert.Equal(2, phones.Count);
        Assert.Equal(-20, phones[In4].LevelDb, 1);
        Assert.Equal(25, phones[In4].Pan, 0);
        Assert.Equal(-100, phones[PcmPh3].Pan, 0);

        Assert.Equal(4, preset.Inputs.Count);
        Assert.Equal(new InputSettings(30, Phantom: true, Pad: false), preset.Inputs[Input.AN1]);
        Assert.Null(preset.Inputs[Input.AN2].GainDb); // 0 in the kernel = probably set on the front panel: not captured
        Assert.Equal(LineSensitivity.Plus4dBu, preset.Inputs[Input.IN3].Sensitivity);
        Assert.Equal(ClockSource.Internal, preset.Device.Clock);
        Assert.Empty(preset.OutputLevels);
    }

    [Fact]
    public void Toml_round_trips()
    {
        SetUpDesktopMix();
        var preset = Preset.Capture(_model, PanLaw.ConstantPower, "Desktop \"quoted\"") with
        {
            OutputLevels = new Dictionary<Output, double> { [Output.ADAT3] = -6, [Output.ADAT4] = -6 },
        };

        var parsed = PresetToml.Parse(PresetToml.Write(preset), "test.toml");

        Assert.Equal(preset.Description, parsed.Description);
        Assert.Equal(preset.PanLaw, parsed.PanLaw);
        Assert.Equal(preset.Device, parsed.Device);
        Assert.Equal(preset.Inputs.OrderBy(kv => kv.Key), parsed.Inputs.OrderBy(kv => kv.Key));
        Assert.Equal(preset.Mixes[OutputPair.Phones].OrderBy(kv => kv.Key.Index), parsed.Mixes[OutputPair.Phones].OrderBy(kv => kv.Key.Index));
        Assert.Equal(preset.OutputLevels.OrderBy(kv => kv.Key), parsed.OutputLevels.OrderBy(kv => kv.Key));
        Assert.Equal(ClassCompliantPresets.TargetValues(preset), ClassCompliantPresets.TargetValues(parsed));
    }

    [Fact]
    public void Missing_sections_mean_off()
    {
        var preset = PresetToml.Parse("pan_law = \"balance\"\n[mixes.main]\npcm-an1 = { level = 0 }\n", "x.toml");
        var targets = ClassCompliantPresets.TargetValues(preset);

        // Every control except the output levels and the gains is decided.
        Assert.Equal(ControlNames.AllDefinitions.Count - 12 - 4, targets.Count);
        Assert.DoesNotContain(targets.Keys, ControlNames.IsOutputLevel);
        Assert.DoesNotContain(targets.Keys, k => k.EndsWith(" Gain"));

        Assert.Equal(32768, targets["PCM-AN1-AN1 Playback Volume"]); // balance law: 0 dB per side at centre
        Assert.Equal(32768, targets["PCM-AN1-AN2 Playback Volume"]);
        Assert.Equal(0, targets["PCM-PH3-PH3 Playback Volume"]);
        Assert.Equal(0, targets["Mic-AN1 48V"]);
        Assert.Equal(0, targets[ControlNames.ClockSource]);
    }

    [Fact]
    public void Output_levels_are_even_and_opt_in()
    {
        var preset = PresetToml.Parse("[output_levels]\nadat34 = -6.0203\n", "x.toml");
        var targets = ClassCompliantPresets.TargetValues(preset);
        Assert.Equal(16384, targets["Main-Out ADAT3"]);
        Assert.Equal(16384, targets["Main-Out ADAT4"]);
        Assert.False(targets.ContainsKey("Main-Out PH3"));
    }

    [Theory]
    [InlineData("typo = 1", "unknown key \"typo\"")]
    [InlineData("pan_law = \"loud\"", "unknown pan_law")]
    [InlineData("[inputs.as1]\ngain = 3", "only an1, an2, in3 and in4")]
    [InlineData("[inputs.an1]\ngain = 70", "must be 0..65")]
    [InlineData("[inputs.in3]\ngain = 10", "must be 0..9")]
    [InlineData("[inputs.in3]\nphantom = true", "unknown key \"phantom\"")]
    [InlineData("[inputs.an1]\nphantom = \"yes\"", "expects true or false")]
    [InlineData("[mixes.ph3]\nin4 = { level = 0 }", "per output pair")]
    [InlineData("[mixes.phones]\nnothing = { level = 0 }", "unknown source \"nothing\"")]
    [InlineData("[mixes.phones]\nin4 = { pan = 0 }", "needs a level")]
    [InlineData("[mixes.phones]\nin4 = { level = 7 }", "maximum is +6 dB")]
    [InlineData("[mixes.phones]\nin4 = { level = 0, pan = 101 }", "-100..100")]
    [InlineData("[mixes.phones]\nin4 = { level = 0 }\n[mixes.ph34]\nin3 = { level = 0 }", "twice")]
    [InlineData("[device]\nclock = \"wordclock\"", "unknown clock")]
    [InlineData("[output_levels]\nnowhere = 0", "unknown output")]
    [InlineData("this is not toml", "not valid TOML")]
    public void Parse_errors_name_the_problem(string toml, string expected)
    {
        var ex = Assert.Throws<ConfigException>(() => PresetToml.Parse(toml, "my.toml"));
        Assert.StartsWith("my.toml ", ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Gains_are_only_set_when_listed()
    {
        var preset = PresetToml.Parse("[inputs.an1]\nphantom = true\n[inputs.in4]\ngain = 4.5\n", "x.toml");
        var targets = ClassCompliantPresets.TargetValues(preset);
        Assert.False(targets.ContainsKey("Mic-AN1 Gain"));
        Assert.Equal(1, targets["Mic-AN1 48V"]);
        Assert.Equal(9, targets["Line-IN4 Gain"]);

        var written = PresetToml.Write(preset);
        Assert.Contains("# gain = 0.0  # not set by this preset", written);
        Assert.Contains("gain = 4.5", written);
        Assert.Equal(targets, ClassCompliantPresets.TargetValues(PresetToml.Parse(written, "y.toml")));
    }

    [Fact]
    public void Off_level_parses()
    {
        var preset = PresetToml.Parse("[mixes.phones]\nin4 = { level = \"off\" }", "x.toml");
        Assert.True(double.IsNegativeInfinity(preset.Mixes[OutputPair.Phones][In4].LevelDb));
    }

    [Fact]
    public void Diff_and_apply()
    {
        SetUpDesktopMix();
        var preset = Preset.Capture(_model, PanLaw.ConstantPower);

        // Capture rounds and drops the -90 dB leftover; those differences are inaudible.
        Assert.All(_model.Diff(preset), c => Assert.False(c.IsAudible));

        _model.SetMix(In4, OutputPair.Phones, new Mix(-6, 0), PanLaw.ConstantPower);
        _model.SetPhantom(Input.AN1, false);
        _model.SetRouteDb(Source.FromInput(Input.AS1), Output.ADAT5, 0);

        var audible = _model.Diff(preset).Where(c => c.IsAudible).Select(c => c.Control).ToList();
        Assert.Equal(
            ["Line-AS1-ADAT5 Playback Volume", "Line-IN4-PH3 Playback Volume", "Line-IN4-PH4 Playback Volume", "Mic-AN1 48V"],
            audible);

        var result = _model.Apply(preset, resync: false);

        // The -90 dB leftover was written as raw 1, so that route is broken. Its even part (0) already
        // matches the preset, so there is nothing to skip.
        Assert.Empty(result.Skipped);
        Assert.Empty(_model.Diff(preset));
        Assert.Equal(["PCM-AN1-AN1 Playback Volume"], _model.BrokenRoutes());
    }

    [Fact]
    public void Resync_rewrites_levels_but_never_toggles_switches()
    {
        var preset = PresetToml.Parse("[inputs.an1]\ngain = 30\nphantom = true\n", "x.toml");
        _model.Apply(preset, resync: false);

        var events = new List<string>();
        _backend.ControlChanged += (_, e) => events.Add(e.Name);
        _backend.StartMonitoring();

        var result = _model.Apply(preset, resync: true);

        Assert.Equal(288 + 1, result.Written); // all routes and the one listed gain, nudged
        Assert.Empty(result.Skipped);
        Assert.Empty(_model.BrokenRoutes()); // the nudges were even (0 → 2 → 0), so no address got broken
        Assert.DoesNotContain("Mic-AN2 Gain", events);
        Assert.DoesNotContain("Mic-AN1 48V", events);
        Assert.DoesNotContain(ControlNames.ClockSource, events);
        Assert.Equal(2, events.Count(e => e == "Mic-AN1 Gain")); // 29 then 30
        Assert.Equal(30, _model.GetGainDb(Input.AN1));
        Assert.True(_model.GetPhantom(Input.AN1));
        Assert.Empty(_model.Diff(preset));
    }

    [Fact]
    public void Routes_broken_by_an_odd_write_are_refused_and_skipped()
    {
        // What bbfpromix and alsa-restore do: write odd values straight to the backend.
        _backend.Write("PCM-AN2-PH3 Playback Volume", 32769);
        _backend.Write("PCM-AN2-PH3 Playback Volume", 0);

        Assert.Equal(1, _backend.Read("PCM-AN2-PH3 Playback Volume")); // the kernel's bit 0 stays
        Assert.True(_model.IsRouteBroken(Source.FromPlayback(Output.AN2), Output.PH3));
        Assert.Equal(["PCM-AN2-PH3 Playback Volume"], _model.BrokenRoutes());
        Assert.Equal(0, _model.GetRouteRaw(Source.FromPlayback(Output.AN2), Output.PH3));

        Assert.Throws<MixerException>(() => _model.SetRouteDb(Source.FromPlayback(Output.AN2), Output.PH3, -6));
        Assert.Throws<MixerException>(() => _model.SetMix(Source.FromPlayback(Output.AN2), OutputPair.Phones, new Mix(0, 0), PanLaw.ConstantPower));
        Assert.Equal(0, _backend.Read("PCM-AN2-PH4 Playback Volume")); // nothing half-written

        var preset = PresetToml.Parse("[mixes.phones]\npcm-an2 = { level = 0, pan = -100 }\nin4 = { level = -10 }\n", "x.toml");
        var diff = _model.Diff(preset);
        Assert.True(diff.Single(c => c.Control == "PCM-AN2-PH3 Playback Volume").IsBroken);

        var result = _model.Apply(preset, resync: false);
        Assert.Equal(["PCM-AN2-PH3 Playback Volume"], result.Skipped);
        Assert.Equal(1, _backend.Read("PCM-AN2-PH3 Playback Volume"));
        Assert.Empty(_model.BrokenRoutes().Except(["PCM-AN2-PH3 Playback Volume"]));
    }

    [Fact]
    public void Volume_writes_are_always_even()
    {
        // -12 dB at pan L50 splits into odd raw values; bbfmix rounds them down to even.

        _model.SetMix(Source.FromInput(Input.IN4), OutputPair.Phones, new Mix(-12, -50), PanLaw.ConstantPower);
        _model.SetRouteRaw(Source.FromInput(Input.IN3), Output.AN1, 32767);
        Assert.Equal(32766, _backend.Read("Line-IN3-AN1 Playback Volume"));
        Assert.Empty(_model.BrokenRoutes());
        Assert.All(ClassCompliantPresets.TargetValues(PresetToml.Parse("[mixes.main]\nin4 = { level = -12, pan = -50 }", "x"))
            .Where(kv => ControlNames.KindOf(kv.Key) == ValueKind.Volume), kv => Assert.Equal(0, kv.Value % 2));
    }

    [Fact]
    public void Loudest_level_is_found_for_the_boost_check()
    {
        Assert.Equal(double.NegativeInfinity, new Preset().LoudestDb);
        Assert.Equal(3, PresetToml.Parse("[mixes.main]\nin4 = { level = -3 }\n[output_levels]\nadat3 = 3", "x").LoudestDb);
    }

    [Fact]
    public void Store_saves_lists_and_loads()
    {
        var store = new PresetStore(Path.Combine(_dir.FullName, "presets"));
        Assert.Empty(store.List());
        Assert.Contains("no presets saved yet", Assert.Throws<ConfigException>(() => store.Load("desktop")).Message);

        store.Save("desktop", new Preset { Description = "d" });
        store.Save("live-2", new Preset());
        File.WriteAllText(Path.Combine(store.Directory, "Not Valid.toml"), "");

        Assert.Equal(["desktop", "live-2"], store.List());
        Assert.Equal("d", store.Load("desktop").Description);
        Assert.Contains("Presets: desktop, live-2", Assert.Throws<ConfigException>(() => store.Load("nope")).Message);
        Assert.Throws<ConfigException>(() => store.PathOf("../evil"));
        Assert.Throws<ConfigException>(() => store.PathOf("Desktop"));
    }

    [Fact]
    public void Config_round_trips_and_defaults()
    {
        var path = Path.Combine(_dir.FullName, "config.toml");
        Assert.Equal(new BbfmixConfig().PanLaw, BbfmixConfig.Load(path).PanLaw);

        var config = new BbfmixConfig { PanLaw = PanLaw.Balance, ActivePreset = "desktop", Hidden = ["adat3", "pcm-adat3"] };
        config.Save(path);
        var loaded = BbfmixConfig.Load(path);
        Assert.Equal(PanLaw.Balance, loaded.PanLaw);
        Assert.Equal("desktop", loaded.ActivePreset);
        Assert.Equal(["adat3", "pcm-adat3"], loaded.Hidden);

        File.WriteAllText(path, "active_preset = \"../x\"");
        Assert.Throws<ConfigException>(() => BbfmixConfig.Load(path));
    }

    [Fact]
    public void Sync_status_tracks_the_device_instance()
    {
        var path = Path.Combine(_dir.FullName, "state", "sync.json");
        Assert.Equal(SyncState.Unknown, SyncStatus.Of(SyncMarker.Load(path), "Pro1", "boot/001/007", DeviceMode.ClassCompliant).State);

        new SyncMarker("Pro1", "boot/001/007", "desktop", DateTimeOffset.Now).Save(path);
        var marker = SyncMarker.Load(path);
        Assert.Equal(SyncState.Known, SyncStatus.Of(marker, "Pro1", "boot/001/007", DeviceMode.ClassCompliant).State);
        Assert.Contains("can't be seen", SyncStatus.Of(marker, "Pro1", "boot/001/007", DeviceMode.ClassCompliant).Explanation);
        Assert.DoesNotContain("can't be seen", SyncStatus.Of(marker, "Pro1", "boot/001/007", DeviceMode.Pro).Explanation);
        Assert.Equal(SyncState.Unknown, SyncStatus.Of(marker, "Pro1", "boot/001/008", DeviceMode.ClassCompliant).State); // replugged
        Assert.Equal(SyncState.Unknown, SyncStatus.Of(marker, "Pro1", "other-boot/001/007", DeviceMode.ClassCompliant).State); // rebooted

        File.WriteAllText(path, "{ broken");
        Assert.Null(SyncMarker.Load(path));
    }

    [Fact]
    public void Hotplug_files()
    {
        var service = HotplugFiles.Service("/usr/bin/bbfmix");
        Assert.Contains("ExecStart=-/usr/bin/bbfmix preset apply --active --resync --if-present", service);
        Assert.Contains("ExecStart=/usr/bin/bbfmix pw follow --if-present", service); // after the preset
        Assert.True(service.IndexOf("preset apply", StringComparison.Ordinal) < service.IndexOf("pw follow", StringComparison.Ordinal));
        Assert.Contains("ATTRS{idVendor}==\"2a39\", ATTRS{idProduct}==\"3fb0\"", HotplugFiles.UdevRule); // class-compliant mode
        Assert.Contains("ATTRS{idVendor}==\"2a39\", ATTRS{idProduct}==\"3fc0\"", HotplugFiles.UdevRule); // PC mode
        Assert.Null(HotplugSetup.MissingProgram(service.Replace("/usr/bin/bbfmix", "/bin/sh", StringComparison.Ordinal)));
        Assert.Equal("/no/such/bbfmix", HotplugSetup.MissingProgram(service.Replace("/usr/bin/bbfmix", "/no/such/bbfmix", StringComparison.Ordinal)));
        Assert.Contains("ENV{SYSTEMD_USER_WANTS}+=\"bbfmix-apply.service\"", HotplugFiles.UdevRule);
        Assert.Equal("/usr/bin/bbfmix", HotplugFiles.QuoteForSystemd("/usr/bin/bbfmix"));
        Assert.Equal("\"/home/a b/100%/bbfmix\"", HotplugFiles.QuoteForSystemd("/home/a b/100%/bbfmix").Replace("%%", "%"));
    }
}
