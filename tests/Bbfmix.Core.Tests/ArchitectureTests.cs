namespace Bbfmix.Core.Tests;

/// <summary>
/// Keeps the layers apart (see docs/SPEC.md, M6): raw control access knows nothing about the
/// Babyface, and only a mode's own folder knows its control names and quirks. Everything else
/// goes through <c>IMixerDevice</c>, and <c>MixerDevices</c> picks the implementation.
/// </summary>
public sealed class ArchitectureTests
{
    private static readonly string[] ModeNamespaces = ["Bbfmix.Core.Devices.ClassCompliant", "Bbfmix.Core.Devices.Pro"];

    [Fact]
    public void Only_a_modes_own_folder_and_the_factory_know_its_implementation()
    {
        var offenders = SourceFiles()
            .Where(f => !f.Relative.StartsWith("src/Bbfmix.Core/Devices/ClassCompliant/", StringComparison.Ordinal)
                && !f.Relative.StartsWith("src/Bbfmix.Core/Devices/Pro/", StringComparison.Ordinal)
                && f.Relative != "src/Bbfmix.Core/Devices/MixerDevices.cs")
            .Where(f => ModeNamespaces.Any(f.Text.Contains))
            .Select(f => f.Relative);
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_modes_dont_know_each_other()
    {
        var offenders = SourceFiles()
            .Where(f => (f.Relative.Contains("/Devices/ClassCompliant/", StringComparison.Ordinal) && f.Text.Contains(ModeNamespaces[1]))
                || (f.Relative.Contains("/Devices/Pro/", StringComparison.Ordinal) && f.Text.Contains(ModeNamespaces[0])))
            .Select(f => f.Relative);
        Assert.Empty(offenders);
    }

    [Fact]
    public void Raw_control_access_knows_nothing_about_devices()
    {
        var offenders = SourceFiles()
            .Where(f => f.Relative.StartsWith("src/Bbfmix.Core/Mixer/", StringComparison.Ordinal)
                || f.Relative.StartsWith("src/Bbfmix.Core/Alsa/", StringComparison.Ordinal))
            .Where(f => f.Text.Contains("Bbfmix.Core.Devices", StringComparison.Ordinal)
                || f.Text.Contains("Bbfmix.Core.Presets", StringComparison.Ordinal)
                || f.Text.Contains("Bbfmix.Core.Session", StringComparison.Ordinal))
            .Select(f => f.Relative);
        Assert.Empty(offenders);
    }

    private static IEnumerable<(string Relative, string Text)> SourceFiles()
    {
        var root = RepoRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Relative: Path.GetRelativePath(root, f).Replace('\\', '/'), Path: f))
            .Where(f => !f.Relative.Contains("/obj/", StringComparison.Ordinal) && !f.Relative.Contains("/bin/", StringComparison.Ordinal))
            .Select(f => (f.Relative, File.ReadAllText(f.Path)))
            .ToList();
        Assert.NotEmpty(files);
        return files;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")) && Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Can't find the repository from " + AppContext.BaseDirectory);
    }
}
