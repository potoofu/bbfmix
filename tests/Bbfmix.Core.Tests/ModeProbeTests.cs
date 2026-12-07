using Bbfmix.Core.Devices;

namespace Bbfmix.Core.Tests;

/// <summary>The probe on a made-up sysfs and module tree, laid out as on a real system.</summary>
public sealed class ModeProbeTests : IDisposable
{
    private const string Release = "7.3.7-test";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bbfmix-sys-");

    private string Sys => Path.Combine(_root.FullName, "sys");

    private string Modules => Path.Combine(_root.FullName, "modules");

    public void Dispose() => _root.Delete(recursive: true);

    private ModeStatus Probe() => new ModeProbe(Sys, Modules, Release).Probe();

    private void Plug(string port, string product, params string[] interfaceDrivers)
    {
        var devices = Path.Combine(Sys, "bus", "usb", "devices");
        var dir = Directory.CreateDirectory(Path.Combine(Sys, "devices", "usb1", port)).FullName;
        File.WriteAllText(Path.Combine(dir, "idVendor"), "2a39\n");
        File.WriteAllText(Path.Combine(dir, "idProduct"), product + "\n");
        File.WriteAllText(Path.Combine(dir, "product"), "Babyface Pro (12345678)\n");
        for (var i = 0; i < interfaceDrivers.Length; i++)
        {
            var iface = Directory.CreateDirectory(Path.Combine(dir, $"{port}:1.{i}")).FullName;
            if (interfaceDrivers[i].Length > 0)
            {
                var driver = Directory.CreateDirectory(Path.Combine(Sys, "bus", "usb", "drivers", interfaceDrivers[i])).FullName;
                File.CreateSymbolicLink(Path.Combine(iface, "driver"), driver);
            }
        }

        Directory.CreateDirectory(devices);
        File.CreateSymbolicLink(Path.Combine(devices, port), dir);
    }

    private void InstallDriver() =>
        Write(Path.Combine(Modules, Release, "modules.dep"), "kernel/sound/core/snd.ko.zst:\nupdates/dkms/snd-usb-babyface-pro.ko.zst: kernel/sound/core/snd.ko.zst\n");

    private void LoadDriver() => Directory.CreateDirectory(Path.Combine(Sys, "module", "snd_usb_babyface_pro"));

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void A_unit_in_class_compliant_mode_with_its_driver_needs_no_explanation()
    {
        Plug("1-2", "3fb0", "snd-usb-audio", "snd-usb-audio", "");
        var status = Probe();

        var unit = Assert.Single(status.Units);
        Assert.Equal(DeviceMode.ClassCompliant, unit.Mode);
        Assert.Equal("1-2", unit.Port);
        Assert.Equal(["snd-usb-audio"], unit.Drivers);
        Assert.True(unit.IsDriven);
        Assert.False(status.DriverInstalled);
        Assert.Null(status.NoCardExplanation());
        Assert.Contains(status.Lines(), l => l.Text.Contains("not installed") && l.Level == StatusLevel.Optional);
    }

    [Fact]
    public void Pc_mode_without_the_driver_says_how_to_get_it()
    {
        Plug("1-2", "3fc0", "", "");
        var why = Probe().NoCardExplanation();

        Assert.NotNull(why);
        Assert.Contains("PC mode (USB 2a39:3fc0)", why);
        Assert.Contains("isn't installed for this kernel (7.3.7-test)", why);
        Assert.Contains("bbfmix mode", why);
        Assert.Contains(Probe().Lines(), l => l.Level == StatusLevel.Problem);
    }

    [Fact]
    public void Pc_mode_with_the_driver_installed_but_not_loaded_asks_for_a_replug()
    {
        Plug("1-2", "3fc0", "");
        InstallDriver();
        var status = Probe();

        Assert.True(status.DriverInstalled);
        Assert.False(status.DriverLoaded);
        Assert.Contains("installed but not loaded", status.NoCardExplanation());
        Assert.DoesNotContain(status.Instructions(), l => l.Contains("paru", StringComparison.Ordinal));
    }

    [Fact]
    public void Pc_mode_with_its_driver_is_fine()
    {
        Plug("1-2", "3fc0", "snd-usb-babyface-pro", "snd-usb-babyface-pro");
        InstallDriver();
        LoadDriver();
        var status = Probe();

        Assert.True(Assert.Single(status.Units).IsDriven);
        Assert.Null(status.NoCardExplanation());
        Assert.All(status.Lines(), l => Assert.Equal(StatusLevel.Ok, l.Level));
    }

    [Fact]
    public void Without_a_unit_there_is_nothing_to_explain_and_install_steps_are_shown()
    {
        var status = Probe();

        Assert.Empty(status.Units);
        Assert.Null(status.NoCardExplanation());
        Assert.Contains(status.Instructions(), l => l.Contains("paru -S snd-usb-babyface-pro-dkms", StringComparison.Ordinal));
        Assert.Contains(status.Instructions(), l => l.Contains("SELECT and DIM", StringComparison.Ordinal));
    }
}
