using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;

namespace Bbfmix.Core.Tests;

public sealed class HotplugSetupTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bbfmix-hotplug-");
    private readonly List<string> _commands = [];

    public void Dispose() => _dir.Delete(recursive: true);

    private string At(string path) => Path.Combine(_dir.FullName, path);

    private HotplugSetup NewSetup()
    {
        var locations = new HotplugLocations(At("etc/70-bbfmix.rules"), At("usr/lib/udev/70-bbfmix.rules"), At("usr/lib/systemd/user/bbfmix-apply.service"), At("home/.config"));
        return new HotplugSetup(new BbfmixPaths(At("home/.config/bbfmix"), At("home/.local/state/bbfmix")), locations, (program, args) =>
        {
            _commands.Add(string.Join(' ', [program, .. args]));
            return new CommandResult(0, args.Contains("is-enabled") ? "enabled\n" : "", "");
        });
    }

    private void Package()
    {
        Directory.CreateDirectory(At("usr/lib/udev"));
        Directory.CreateDirectory(At("usr/lib/systemd/user"));
        File.WriteAllText(At("usr/lib/udev/70-bbfmix.rules"), HotplugFiles.PackagedUdevRule);
        File.WriteAllText(At("usr/lib/systemd/user/bbfmix-apply.service"), HotplugFiles.PackagedService);
    }

    private static string RepoFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "bbfmix.slnx")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, "packaging", name));
    }

    [Fact]
    public void The_packaging_files_match_the_code()
    {
        Assert.Equal(HotplugFiles.PackagedService, RepoFile("bbfmix-apply.service"));
        Assert.Equal(HotplugFiles.PackagedUdevRule, RepoFile("70-bbfmix.rules"));
        Assert.False(HotplugFiles.IsGenerated(HotplugFiles.PackagedService));
        Assert.True(HotplugFiles.IsGenerated(HotplugFiles.Service("/x/bbfmix")));
    }

    [Fact]
    public void Without_a_package_it_writes_the_unit_and_a_rule_copy_and_asks_for_root()
    {
        var setup = NewSetup();
        var done = setup.Install("/opt/bbfmix/bbfmix");

        Assert.Equal(setup.UnitPath, done.UnitPath);
        Assert.Equal(setup.RulePath, done.RuleCopyPath);
        Assert.Contains("ExecStart=-/opt/bbfmix/bbfmix preset apply", File.ReadAllText(setup.UnitPath));
        Assert.Equal(["systemctl --user daemon-reload", "systemctl --user enable bbfmix-apply.service"], _commands);
        Assert.Equal(2, setup.RootSteps().Count);
        Assert.Contains(setup.UndoSteps(), s => s.StartsWith("sudo rm", StringComparison.Ordinal));

        Directory.CreateDirectory(At("etc"));
        File.Copy(setup.RulePath, At("etc/70-bbfmix.rules")); // the user ran the root steps
        Assert.Empty(setup.RootSteps());
    }

    [Fact]
    public void With_the_package_it_only_enables_the_packaged_unit()
    {
        Package();
        var setup = NewSetup();
        var done = setup.Install(HotplugFiles.PackagedCommand);

        Assert.Null(done.UnitPath);
        Assert.Null(done.RuleCopyPath);
        Assert.False(File.Exists(setup.UnitPath));
        Assert.Contains("systemctl --user enable bbfmix-apply.service", _commands);
        Assert.Empty(setup.RootSteps());
        Assert.DoesNotContain(setup.UndoSteps(), s => s.Contains("sudo", StringComparison.Ordinal));

        var status = setup.Status();
        Assert.True(status.ServiceInstalled);
        Assert.True(status.ServicePackaged);
        Assert.True(status.RuleInstalled);
        Assert.True(status.RuleCurrent);
        Assert.True(status.RulePackaged);
    }

    [Fact]
    public void With_the_package_an_old_generated_user_unit_is_removed_but_not_a_handmade_one()
    {
        Package();
        var setup = NewSetup();
        Directory.CreateDirectory(Path.GetDirectoryName(setup.UnitPath)!);
        File.WriteAllText(setup.UnitPath, HotplugFiles.Service("/home/me/bbfmix/bin/Debug/net10.0/bbfmix"));
        Assert.False(setup.Status().ServicePackaged); // the user unit hides the package's

        Assert.True(setup.Install(HotplugFiles.PackagedCommand).RemovedOldUnit);
        Assert.False(File.Exists(setup.UnitPath));

        File.WriteAllText(setup.UnitPath, "# my own\n[Service]\nExecStart=/usr/bin/true\n");
        Assert.False(setup.Install(HotplugFiles.PackagedCommand).RemovedOldUnit);
        Assert.True(File.Exists(setup.UnitPath));
    }

    [Fact]
    public void A_development_build_overrides_the_packaged_unit()
    {
        Package();
        var setup = NewSetup();
        var done = setup.Install("/home/me/bbfmix/bin/Debug/net10.0/bbfmix");
        Assert.Equal(setup.UnitPath, done.UnitPath);
        Assert.Null(done.RuleCopyPath); // the package's rule starts whichever unit is in effect
        Assert.False(setup.Status().ServicePackaged);
    }

    [Fact]
    public void A_rule_in_etc_overrides_the_packaged_one()
    {
        Package();
        Directory.CreateDirectory(At("etc"));
        File.WriteAllText(At("etc/70-bbfmix.rules"), "# old\n");
        var setup = NewSetup();
        var status = setup.Status();
        Assert.False(status.RulePackaged);
        Assert.False(status.RuleCurrent);
        Assert.Equal(2, setup.RootSteps().Count);
    }
}
