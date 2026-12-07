using System.CommandLine;
using System.Runtime.InteropServices;
using Bbfmix.Core.Alsa;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Presets;

namespace Bbfmix;

/// <summary>
/// <c>bbfmix debug-info</c>: everything useful for a bug report in one place. Every part is
/// guarded, so a broken part shows its error instead of hiding the rest.
/// </summary>
internal static class DebugInfoCommand
{
    private const int LogLines = 40;

    public static Command Build()
    {
        var command = new Command("debug-info",
            "Print versions, the Babyface, config, hotplug, PipeWire and the last log lines, for a bug report. " +
            "Contains your device's serial number, your home folder's path and your computer's name: read it before posting.");
        command.SetAction(result => Cli.Run(() =>
        {
            Console.WriteLine("# bbfmix debug-info");
            Console.WriteLine("# Contains your Babyface's serial number, your home folder's path and your computer's name. Read it before posting.");

            Section("bbfmix", () =>
            [
                $"version   {Log.Version} (.NET {Environment.Version})",
                $"system    {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, kernel {Kernel()}",
                $"config    {Cli.Paths.ConfigFile}",
                $"state     {Cli.Paths.StateDir}",
                $"log       {Cli.LogFile}",
            ]);

            Section("Sound cards", () =>
                [.. AlsaMixerBackend.ListCards().Select(c => $"{c.Index,2}  {c.Id,-16} {c.Name}")]);

            Section("USB mode", () => [.. new ModeProbe().Probe().Lines().Select(l => l.Text)]);
            Section("Babyface", () => Babyface(result));

            Section("Config", () =>
            {
                var config = Cli.LoadConfig();
                return
                [
                    $"active preset  {config.ActivePreset ?? "none"} (class-compliant), {config.ActivePresetPc ?? "none"} (PC mode)",
                    $"pan law        {config.PanLaw}",
                    $"hidden         {(config.Hidden.Count == 0 ? "none" : string.Join(", ", config.Hidden))}",
                    $"presets        {string.Join(", ", PresetCommands.Store.List())}",
                    $"[pipewire]     {config.PipeWire.Sinks.Count} sinks, {config.PipeWire.Sources.Count} sources",
                ];
            });

            Section("Hotplug", () =>
            {
                var status = new HotplugSetup(Cli.Paths).Status();
                return
                [
                    $"service    installed {YesNo(status.ServiceInstalled)}, enabled {YesNo(status.ServiceEnabled)}, current {YesNo(status.ServiceCurrent)}" +
                        (status.ServiceProgramMissing is { } missing ? $", runs missing {missing}" : ""),
                    $"udev rule  installed {YesNo(status.RuleInstalled)}, current {YesNo(status.RuleCurrent)}",
                    .. status.LastRun.Select(l => "  " + l),
                ];
            });

            Section("PipeWire", () =>
            {
                var host = new SystemPipeWireHost();
                var setup = PipeWireSetup.Detect(host);
                var lines = PipeWireStatus.Lines(setup).Select(l => l.Text).ToList();
                if (setup.IsRunning)
                {
                    try
                    {
                        var nodes = PipeWireSystem.FindBabyface();
                        lines.Add($"Babyface nodes   {nodes.Playback}, {nodes.Capture}");
                    }
                    catch (PipeWireException ex)
                    {
                        lines.Add($"Babyface nodes   {ex.Message}");
                    }

                    var file = PipeWireSystem.ConfigFile;
                    lines.Add($"generated file   {(File.Exists(file) ? file : "none")}");
                    var others = Directory.Exists(PipeWireSystem.ConfigDir)
                        ? Directory.EnumerateFiles(PipeWireSystem.ConfigDir, "*.conf").Select(Path.GetFileName).Where(f => f != PipeWireConfig.FileName).ToList()
                        : [];
                    lines.Add($"other conf.d     {(others.Count == 0 ? "none" : string.Join(", ", others))}");
                }

                return lines;
            });

            Section($"Last {LogLines} log lines", () => Log.Tail(LogLines) is { Count: > 0 } tail ? tail : ["(empty)"]);
        }));
        return command;
    }

    private static IReadOnlyList<string> Babyface(ParseResult result)
    {
        using var backend = Cli.OpenBackend(result);
        var model = MixerDevices.For(backend);
        var status = SyncStatus.Of(SyncMarker.Load(Cli.SyncFileFor(backend)), backend.CardId, backend.Instance);
        var broken = model.BrokenRoutes();
        return
        [
            $"card       {backend.CardName} [{backend.CardId}]",
            $"controls   {backend.Controls.Count} ({model.ExpectedControlCount - model.MissingControls().Count} of {model.ExpectedControlCount} bbfmix knows, {SettingNames.Label(model.Mode)})",
            $"sync       {status.State}: {status.Explanation}",
            $"broken     {(broken.Count == 0 ? "none" : $"{broken.Count} routes: {string.Join(", ", broken)}")}",
            $"48V        {string.Join(", ", Channels.AllInputs.Where(Channels.IsMic).Select(i => $"{Channels.Label(i)} {(model.GetPhantom(i) ? "on" : "off")}"))}",
        ];
    }

    private static void Section(string title, Func<IReadOnlyList<string>> lines)
    {
        Console.WriteLine();
        Console.WriteLine($"## {title}");
        try
        {
            foreach (var line in lines())
            {
                Console.WriteLine(line);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"(could not read: {ex.Message})");
        }
    }

    private static string Kernel()
    {
        try
        {
            return File.ReadAllText("/proc/sys/kernel/osrelease").Trim();
        }
        catch (IOException)
        {
            return "unknown";
        }
    }

    private static string YesNo(bool value) => value ? "yes" : "no";
}
