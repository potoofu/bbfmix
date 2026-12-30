using Bbfmix.Core.Commands;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Devices.Pro;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;

namespace Bbfmix.Core.Tests;

public sealed class ProSettingsTests
{
    private static DeviceSetting Get(string key) => ProSettings.All.Single(s => s.Key == key);

    [Fact]
    public void Every_setting_matches_the_drivers_control()
    {
        using var backend = ProDevice.CreateFake(); // the controls and values recorded from the unit
        foreach (var setting in ProSettings.All)
        {
            var info = backend.Controls.SingleOrDefault(c => c.Id == setting.Control);
            Assert.True(info is not null, $"{setting.Key}: no control {setting.Control}");
            Assert.True(info.IsWritable, setting.Key);
            Assert.Equal(1, info.Count);
            Assert.Equal(setting.Default, backend.Read(setting.Control)); // the value on load
            switch (setting.Kind)
            {
                case SettingKind.Switch:
                    Assert.Equal(ControlType.Boolean, info.Type);
                    break;
                case SettingKind.Choice:
                    Assert.Equal(ControlType.Enumerated, info.Type);
                    Assert.Equal(info.Items, setting.Items);
                    break;
                default:
                    Assert.Equal(ControlType.Integer, info.Type);
                    Assert.Equal((info.Min, info.Max), (setting.Min, setting.Max));
                    break;
            }
        }

        Assert.Equal(ProSettings.All.Count, ProSettings.All.Select(s => s.Key).Distinct().Count());
        Assert.Equal(ProSettings.All.Count, ProSettings.All.Select(s => s.Control).Distinct().Count());
    }

    [Fact]
    public void Values_are_shown_and_read_in_their_units()
    {
        var gain = Get("an1-eq2-gain");
        Assert.Equal("+3.5 dB", gain.Format(35));
        Assert.Equal("-24.0 dB", gain.Format(-240));
        Assert.True(gain.TryParse("+3.5 dB", out var raw) && raw == 35);
        Assert.True(gain.TryParse("-6", out raw) && raw == -60);
        Assert.False(gain.TryParse("30", out _)); // above +24 dB
        Assert.Equal("-24.0 dB to +24.0 dB", gain.Range);

        var freq = Get("in4-eq1-freq");
        Assert.Equal("1200 Hz", freq.Format(1200));
        Assert.True(freq.TryParse("1.2k", out raw) && raw == 1200);
        Assert.True(freq.TryParse("80 Hz", out raw) && raw == 80);

        Assert.Equal("1.00", Get("an2-eq3-q").Format(100));
        Assert.Equal("100%", Get("pcm-an12-width").Format(100));
        Assert.True(Get("an1-lowcut-slope").TryParse("12db/oct", out raw) && raw == 1);
        Assert.True(Get("main-out").TryParse("ph3/4", out raw) && raw == 1);
        Assert.True(Get("dim").TryParse("on", out raw) && raw == 1);
        Assert.False(Get("dim").TryParse("loud", out _));
        Assert.Equal("+6 dB", Get("an1-trim").Format(6));
    }

    [Fact]
    public void Steps_toggle_cycle_and_move_by_octave_fractions()
    {
        Assert.Equal(1, Get("dim").Stepped(0, 1));
        Assert.Equal(0, Get("main-out").Stepped(5, 1)); // wraps
        Assert.Equal(5, Get("main-out").Stepped(0, -1));
        var freq = Get("an1-eq1-freq");
        Assert.Equal(20, freq.Stepped(0, 1)); // from "off" to the lowest frequency
        Assert.Equal(1059, freq.Stepped(1000, 1));
        Assert.Equal(1260, freq.Stepped(1000, 1, big: true));
        Assert.Equal(0, freq.Stepped(20, -1));
        Assert.Equal(20000, freq.Stepped(20000, 1));
        Assert.Equal(-235, Get("an1-eq1-gain").Stepped(-240, 1));
    }

    [Fact]
    public void Settings_read_and_write_their_control_and_check_the_range()
    {
        var device = new ProDevice(ProDevice.CreateFake());
        var width = Get("adat34-width");
        device.SetSetting(width, -50);
        Assert.Equal(-50, device.GetSetting(width));
        Assert.Equal(-50, device.Backend.Read(new ControlId("ADAT3/4 Width")));
        Assert.Equal("-50%", device.Describe(width.Control, -50));
        Assert.Throws<MixerException>(() => device.SetSetting(width, 101));

        var loopback = Get("phones-loopback");
        device.SetSetting(loopback, 1);
        Assert.Equal(1, device.Backend.Read(new ControlId("Loopback Switch", 1)));
    }

    [Fact]
    public void A_setting_the_driver_has_no_control_for_is_left_out_and_the_rest_still_applies()
    {
        // Driver 0.2.13 replaced "MS Processor Switch", which made every preset fail; before it, AN1/2 had none.
        var table = string.Join('\n', ProControls.Table().Split('\n').Where(l => !l.Contains("|AN1/2 MS Processor Switch|", StringComparison.Ordinal)));
        var device = new ProDevice(new TableMixerBackend(table, "BabyfacePro", "Babyface Pro (older driver)"));
        Assert.Equal(ProSettings.All.Count - 1, device.Settings.Count);
        Assert.DoesNotContain(device.Settings, s => s.Key == "ms");

        var preset = new Preset { Mode = DeviceMode.Pro, Settings = new Dictionary<string, string> { ["ms"] = "on", ["dim"] = "on" } };
        Assert.Contains(device.Diff(preset), c => c.Control == "Dim Switch");
        device.Apply(preset, resync: false);
        Assert.Equal(1, device.GetSetting(Get("dim")));
        Assert.Empty(device.Diff(preset));
        Assert.Empty(Preset.Capture(device, PanLaw.ConstantPower).Settings.Keys.Except(["dim"]));
    }

    [Fact]
    public void The_gain_wheel_selection_can_be_set_but_presets_leave_it_alone()
    {
        var device = new ProDevice(ProDevice.CreateFake());
        var before = Preset.Capture(device, PanLaw.ConstantPower);
        Assert.Equal("Unknown", Get("an12-wheel").Format(device.GetSetting(Get("an12-wheel"))));

        SetRequest.Parse(["an12-wheel", "left"], null, out _)!.For(device).Apply(device, PanLaw.ConstantPower);
        SetRequest.Parse(["in34-wheel", "both"], null, out _)!.For(device).Apply(device, PanLaw.ConstantPower);
        Assert.Equal(0, device.Backend.Read(new ControlId("Front Panel Selection", 0)));
        Assert.Equal(2, device.Backend.Read(new ControlId("Front Panel Selection", 1)));
        Assert.Equal(4, device.Backend.Read(new ControlId("Front Panel Selection", 2)));

        Assert.Empty(Preset.Capture(device, PanLaw.ConstantPower).Settings);
        Assert.DoesNotContain(device.Diff(before), c => c.Control.StartsWith("Front Panel", StringComparison.Ordinal));
        device.Apply(before, resync: true);
        Assert.Equal(0, device.GetSetting(Get("an12-wheel")));
        Assert.Throws<MixerException>(() => device.Diff(new Preset
        {
            Mode = DeviceMode.Pro,
            Settings = new Dictionary<string, string> { ["an12-wheel"] = "Left" },
        }));

        var items = device.Backend.Controls.Single(c => c.Id == Get("an12-wheel").Control).Items;
        Assert.Equal(items, Get("an12-wheel").Items);
    }

    [Fact]
    public void Class_compliant_mode_has_none()
    {
        using var backend = new FakeMixerBackend();
        var device = new ClassCompliantDevice(backend);
        Assert.Empty(device.Settings);
        Assert.Throws<MixerException>(() => device.GetSetting(Get("dim")));
    }

    [Fact]
    public void A_preset_saves_the_settings_that_differ_and_applies_them_all()
    {
        var device = new ProDevice(ProDevice.CreateFake());
        device.SetSetting(Get("an1-eq"), 1);
        device.SetSetting(Get("an1-eq1-gain"), 35);
        device.SetSetting(Get("dim"), 1);

        var preset = Preset.Capture(device, PanLaw.ConstantPower);
        Assert.Equal(new Dictionary<string, string> { ["an1-eq"] = "on", ["an1-eq1-gain"] = "+3.5 dB", ["dim"] = "on" }, preset.Settings);

        var text = PresetToml.Write(preset);
        Assert.Contains("[settings]", text);
        Assert.Contains("an1-eq1-gain = \"+3.5 dB\"", text);
        var read = PresetToml.Parse(text, "pc.toml");
        Assert.Equal(preset.Settings, read.Settings);

        // Applied to a unit with other settings: the listed ones are set, the rest go back to the defaults.
        var other = new ProDevice(ProDevice.CreateFake());
        other.SetSetting(Get("mono"), 1);
        var changes = other.Diff(read);
        Assert.Contains(changes, c => c.Control == "AN1 EQ Band 1 Gain" && c.TargetText == "+3.5 dB");
        Assert.Contains(changes, c => c.Control == "Main Mono Switch" && c.TargetText == "off");
        other.Apply(read, resync: false);
        Assert.Equal(35, other.GetSetting(Get("an1-eq1-gain")));
        Assert.Equal(0, other.GetSetting(Get("mono")));
        Assert.DoesNotContain(other.Diff(read), c => c.Control.Contains("EQ", StringComparison.Ordinal) || c.Control.Contains("Switch", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_or_wrong_settings_in_a_preset_are_refused_and_class_compliant_mode_leaves_them_out()
    {
        var device = new ProDevice(ProDevice.CreateFake());
        Assert.Throws<MixerException>(() => device.Diff(new Preset { Mode = DeviceMode.Pro, Settings = new Dictionary<string, string> { ["reverb"] = "on" } }));
        Assert.Throws<MixerException>(() => device.Diff(new Preset { Mode = DeviceMode.Pro, Settings = new Dictionary<string, string> { ["dim"] = "loud" } }));
        Assert.Equal("on", PresetToml.Parse("mode = \"pc\"\n[settings]\ndim = true\nan1-trim = -6", "x.toml").Settings["dim"]);

        var cc = PresetModes.For(new Preset { Mode = DeviceMode.Pro, Settings = new Dictionary<string, string> { ["dim"] = "on" } }, DeviceMode.ClassCompliant);
        Assert.True(cc.IsExact);
        Assert.Empty(cc.Preset.Settings);
        Assert.Contains(cc.Changed, c => c.Contains("dim", StringComparison.Ordinal));
    }

    [Fact]
    public void Set_finds_the_setting_on_the_device()
    {
        var device = new ProDevice(ProDevice.CreateFake());
        var request = SetRequest.Parse(["an1-eq1-gain", "+3"], null, out var error)!.For(device);
        Assert.Null(error);
        request.Apply(device, PanLaw.ConstantPower);
        Assert.Equal(30, device.GetSetting(Get("an1-eq1-gain")));
        Assert.Equal("AN1 Mic 1, Band 1 gain: +3.0 dB", request.Describe(PanLaw.ConstantPower));

        Assert.Contains("on or off", Assert.Throws<MixerException>(() => SetRequest.Parse(["dim", "loud"], null, out _)!.For(device)).Message);
        Assert.Contains("bbfmix settings", Assert.Throws<MixerException>(() => SetRequest.Parse(["reverb", "on"], null, out _)!.For(device)).Message);

        using var cc = new FakeMixerBackend();
        Assert.Contains("only in PC mode", Assert.Throws<MixerException>(() =>
            SetRequest.Parse(["dim", "on"], null, out _)!.For(new ClassCompliantDevice(cc))).Message);
    }

    [Fact]
    public void The_pc_fake_keeps_its_changes_in_a_state_file()
    {
        var dir = Directory.CreateTempSubdirectory("bbfmix-test-");
        var path = Path.Combine(dir.FullName, "fake-pc.json");
        using (var backend = ProDevice.CreateFake(path))
        {
            new ProDevice(backend).SetSetting(Get("dim"), 1);
        }

        using (var again = ProDevice.CreateFake(path))
        {
            Assert.Equal(1, new ProDevice(again).GetSetting(Get("dim")));
            Assert.Equal(100, new ProDevice(again).GetSetting(Get("pcm-an12-width"))); // the rest from the table
        }

        Assert.DoesNotContain("Width", File.ReadAllText(path)); // only what differs is saved
        dir.Delete(recursive: true);
    }
}
