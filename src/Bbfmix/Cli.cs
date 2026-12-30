using System.CommandLine;
using Bbfmix.Core.Alsa;
using Bbfmix.Core.Devices;
using Bbfmix.Core.Commands;
using Bbfmix.Core.Config;
using Bbfmix.Core.Hotplug;
using Bbfmix.Core.Logging;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.PipeWire;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Session;
using Bbfmix.Tui;

namespace Bbfmix;

/// <summary>The <c>bbfmix</c> command tree.</summary>
internal static class Cli
{
    private static readonly Option<string?> _cardOption = new("--card")
    {
        Description = "Card to use: card id (e.g. Pro12345678), hw:N or N. Default: the first card named \"Babyface Pro\".",
        Recursive = true,
    };

    private static readonly Option<bool> _fakeOption = new("--fake")
    {
        Description = "Use a simulated Babyface instead of the real device. Its state is kept in ~/.local/state/bbfmix/fake-mixer.json.",
        Recursive = true,
    };

    private static readonly Option<bool> _fakePcOption = new("--fake-pc")
    {
        Description = "Like --fake, with a simulated Babyface in PC mode (driver snd-usb-babyface-pro). Its state is kept in ~/.local/state/bbfmix/fake-mixer-pc.json.",
        Recursive = true,
    };

    private static readonly Option<string?> _panLawOption = new("--pan-law")
    {
        Description = "How pan spreads a source over a stereo pair: constant-power (-3 dB at centre) or balance (0 dB at centre). Default: from config.toml, else constant-power.",
        Recursive = true,
    };

    private static readonly Option<bool> _verboseOption = new("--verbose", "-v")
    {
        Description = "Log details too (every control write of a preset, every command run, every message), and print the log on stderr. " +
            "The log is ~/.local/state/bbfmix/bbfmix.log; BBFMIX_DEBUG=1 does the same, for example for the hotplug service.",
        Recursive = true,
    };

    public static BbfmixPaths Paths { get; } = BbfmixPaths.FromEnvironment();

    public static string LogFile => Path.Combine(Paths.StateDir, "bbfmix.log");

    /// <summary>
    /// Sets up the log before any command runs, and catches what crashes on another thread. The
    /// interactive mixer never echoes to stderr: it would draw over the screen.
    /// </summary>
    public static void StartLogging(ParseResult parse, string[] args)
    {
        var debug = Environment.GetEnvironmentVariable("BBFMIX_DEBUG") is "1" or "true" or "yes";
        var verbose = parse.GetValue(_verboseOption) || debug;
        var isTui = parse.CommandResult.Command is RootCommand;
        Log.Configure(LogFile, verbose, echo: verbose && !isTui);
        Log.Info($"bbfmix {Log.Version} started: {(args.Length == 0 ? "(mixer)" : string.Join(' ', args))}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("Crashed", e.ExceptionObject as Exception);
    }

    public static RootCommand Build()
    {
        _panLawOption.AcceptOnlyFromAmong("constant-power", "balance");

        var root = new RootCommand("Mixer and routing tool for the RME Babyface Pro (FS) on Linux.");
        root.Options.Add(_cardOption);
        root.Options.Add(_fakeOption);
        root.Options.Add(_fakePcOption);
        root.Options.Add(_panLawOption);
        root.Options.Add(_verboseOption);
        var boost = new Option<bool>("--allow-boost") { Description = "Let the mixer set levels above 0 dB (up to +6 dB)." };
        root.Options.Add(boost);
        root.SetAction(result => RunTui(result, result.GetValue(boost)));

        root.Subcommands.Add(BuildCards());
        root.Subcommands.Add(BuildMode());
        root.Subcommands.Add(BuildDump());
        root.Subcommands.Add(BuildGet());
        root.Subcommands.Add(BuildSet());
        root.Subcommands.Add(BuildSettings());
        root.Subcommands.Add(BuildMonitor());
        root.Subcommands.Add(PresetCommands.Build());
        root.Subcommands.Add(HotplugCommand.Build());
        root.Subcommands.Add(PipeWireCommands.Build());
        root.Subcommands.Add(DebugInfoCommand.Build());
        return root;
    }

    private static int RunTui(ParseResult result, bool allowBoost)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("bbfmix: the interactive mixer needs a terminal. Try \"bbfmix dump\" or \"bbfmix --help\".");
            return 2;
        }

        var opened = TryOpen(result, out var exitCode);
        if (opened is null)
        {
            return exitCode;
        }

        var syncFile = SyncFileFor(opened);

        // The mixer keeps running when the Babyface is unplugged, and carries on with the same
        // sessions when it comes back (see ReconnectingBackend). When it comes back in the other
        // USB mode, the mixer starts again with a device for that mode.
        using var backend = new ReconnectingBackend(opened);
        IMixerBackend Reopen()
        {
            var fresh = OpenBackend(result);
            if (MixerDevices.For(fresh).MissingControls().Count > 0)
            {
                fresh.Dispose();
                throw new MixerException("The card that came back is not a Babyface Pro.");
            }

            return fresh;
        }

        return Run(() =>
        {
            string? notice = null;
            while (RunMixer(notice) == TuiExit.ModeChanged)
            {
                notice = $"The Babyface came back in {SettingNames.Label(MixerDevices.ModeOf(backend))}.";
            }
        });

        TuiExit RunMixer(string? notice)
        {
            var model = MixerDevices.For(backend);
            using var session = new MixerSession(model, new SessionOptions
            {
                PanLaw = PanLawOf(result),
                Presets = PresetCommands.Store,
                SyncFile = syncFile,
                ConfigFile = Paths.ConfigFile,
                Config = LoadConfig(),
                IsFake = IsFake(result),
                AllowBoost = allowBoost,
            });
            var routing = IsFake(result)
                ? new RoutingSession(model, PanLawOf(result), FakeConfigFile(), new FakePipeWireHost(Path.Combine(Paths.StateDir, "fake-pipewire.conf.d")))
                : new RoutingSession(model, PanLawOf(result), Paths.ConfigFile, new SystemPipeWireHost());
            backend.StartMonitoring();
            if (notice is not null)
            {
                // The PipeWire file names the Babyface's nodes, which differ between the modes.
                routing.Refresh();
                session.Notice(routing.FileState == GeneratedFileState.OtherNodes
                    ? notice + $" Its virtual PipeWire devices are silent until {PipeWireConfig.FileName} is written for it: Routing screen, w, then P."
                    : notice);
            }

            return TuiApp.Run(session, routing, IsFake(result) ? null : new HotplugSetup(Paths), backend, Reopen);
        }
    }

    private static Command BuildMode()
    {
        var command = new Command("mode", "Show the Babyface's USB mode (class-compliant or PC mode) and the PC-mode driver, and how to switch.");
        command.SetAction(result => Run(() =>
        {
            if (IsFake(result))
            {
                using var fake = OpenBackend(result);
                Console.WriteLine($"Simulated Babyface: {SettingNames.Label(MixerDevices.ModeOf(fake))}. The real one:");
            }

            var status = new ModeProbe().Probe();
            foreach (var line in status.Lines())
            {
                Console.WriteLine(line.Text);
            }

            if (status.NoCardExplanation() is { } why)
            {
                Console.WriteLine();
                Console.WriteLine(why);
            }

            Console.WriteLine();
            foreach (var line in status.Instructions())
            {
                Console.WriteLine(line);
            }
        }));
        return command;
    }

    private static Command BuildCards()
    {
        var command = new Command("cards", "List the sound cards ALSA knows about.");
        command.SetAction(_ => Run(() =>
        {
            foreach (var card in AlsaMixerBackend.ListCards())
            {
                Console.WriteLine($"{card.Index,2}  {card.Id,-16} {card.Name}");
            }
        }));
        return command;
    }

    private static Command BuildDump()
    {
        var raw = new Option<bool>("--raw") { Description = "Print every control with its raw value." };
        var all = new Option<bool>("--all") { Description = "Also list routes that are off." };
        var command = new Command("dump", "Show the whole mixer state.") { raw, all };
        command.SetAction(result => Run(result, model =>
        {
            if (result.GetValue(raw))
            {
                Dump.Raw(model);
            }
            else
            {
                Dump.Summary(model, PanLawOf(result), result.GetValue(all), SyncStatusOf(model.Backend));
            }
        }));
        return command;
    }

    private static Command BuildGet()
    {
        var name = new Argument<string>("control") { Description = "ALSA control name, e.g. \"PCM-PH3-PH3 Playback Volume\" (case-insensitive)." };
        var command = new Command("get", "Show one control's value.") { name };
        command.SetAction(result => Run(result, model =>
        {
            var wanted = result.GetRequiredValue(name);
            var control = model.Backend.Controls.FirstOrDefault(c => string.Equals(c.Id.ToString(), wanted, StringComparison.OrdinalIgnoreCase))
                ?? throw new MixerException($"No control named \"{wanted}\". \"bbfmix dump --raw\" lists them all.");
            var value = model.Backend.Read(control.Id);
            Console.WriteLine($"{control.Id} = {model.Describe(control.Id, value)}");
        }));
        return command;
    }

    private static Command BuildSet()
    {
        var words = new Argument<string[]>("args")
        {
            Description = "What to set; see the examples below.",
            Arity = new ArgumentArity(2, 3),
        };
        var pan = new Option<string?>("--pan") { Description = "Pan for a route into an output pair: -100..100, c, l50, r100. Default: centre." };
        var boost = new Option<bool>("--allow-boost") { Description = "Allow levels above 0 dB (up to +6 dB)." };
        var command = new Command("set", "Change a route, level or input setting.\n\n" + SetRequest.Usage) { words, pan, boost };
        command.SetAction(result => Run(result, model =>
        {
            var request = (SetRequest.Parse(result.GetRequiredValue(words), result.GetValue(pan), out var error)
                ?? throw new UsageException(error!)).For(model);
            var law = PanLawOf(result);
            if (request.IsBoost && !result.GetValue(boost))
            {
                throw new UsageException("That level is above 0 dB. Add --allow-boost if you really want it (max +6 dB).");
            }

            request.Apply(model, law);
            Console.WriteLine(request.Describe(law));
        }));
        return command;
    }

    private static Command BuildSettings()
    {
        var command = new Command("settings",
            "List the settings of the card's USB mode beyond routes and levels (PC mode: EQ, low cut, trim, width, DIM, mono, loopback …), " +
            "with their keys for \"bbfmix set <key> <value>\", current values and ranges.");
        command.SetAction(result => Run(result, model =>
        {
            if (model.Settings.Count == 0)
            {
                Console.WriteLine($"{SettingNames.Label(model.Mode)} has no settings beyond routes, levels and the input settings: " +
                    "EQ, width, DIM and the like are only in PC mode (\"bbfmix mode\" explains the modes).");
                return;
            }

            Dump.Settings(model, all: true);
            Console.WriteLine();
            Console.WriteLine("* = the meaning of the values is the driver's, not checked on the unit yet.");
        }));
        return command;
    }

    private static Command BuildMonitor()
    {
        var command = new Command("monitor", "Print every control change as it happens, until Ctrl+C.");
        command.SetAction(async (result, cancellationToken) =>
        {
            using var backend = TryOpen(result, out var exitCode);
            if (backend is null)
            {
                return exitCode;
            }

            var model = MixerDevices.For(backend);
            backend.ControlChanged += (_, e) =>
            {
                try
                {
                    var value = backend.Read(e.Id);
                    Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {e.Id} = {model.Describe(e.Id, value)}");
                }
                catch (MixerException ex)
                {
                    Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {e.Name}: {ex.Message}");
                }
            };
            backend.StartMonitoring();
            Console.WriteLine($"Watching {backend.CardName} [{backend.CardId}]. Press Ctrl+C to stop.");

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            return 0;
        });
        return command;
    }

    /// <summary>
    /// With --fake, the routing screen edits a copy of config.toml in the state folder, so trying it
    /// out doesn't change the real profile.
    /// </summary>
    private static string FakeConfigFile()
    {
        var file = Path.Combine(Paths.StateDir, "fake-config.toml");
        if (!File.Exists(file) && File.Exists(Paths.ConfigFile))
        {
            Directory.CreateDirectory(Paths.StateDir);
            File.Copy(Paths.ConfigFile, file);
        }

        return file;
    }

    public static BbfmixConfig LoadConfig() => BbfmixConfig.Load(Paths.ConfigFile);

    public static PanLaw PanLawOf(ParseResult result)
    {
        var option = result.GetValue(_panLawOption);
        return option is null ? LoadConfig().PanLaw : BbfmixConfig.ParsePanLaw(option)!.Value;
    }

    public static bool IsFake(ParseResult result) => result.GetValue(_fakeOption) || result.GetValue(_fakePcOption);

    public static string SyncFileFor(IMixerBackend backend) => MixerDevices.IsFake(backend) ? Paths.FakeSyncFile : Paths.SyncFile;

    public static SyncStatus SyncStatusOf(IMixerBackend backend) =>
        SyncStatus.Of(SyncMarker.Load(SyncFileFor(backend)), backend.CardId, backend.Instance, MixerDevices.ModeOf(backend));

    public static IMixerBackend OpenBackend(ParseResult result) =>
        result.GetValue(_fakePcOption) ? MixerDevices.CreateFake(DeviceMode.Pro, Paths.FakePcMixerFile)
        : result.GetValue(_fakeOption) ? MixerDevices.CreateFake(DeviceMode.ClassCompliant, Paths.FakeMixerFile)
        : AlsaMixerBackend.Open(result.GetValue(_cardOption));

    public static IMixerBackend? TryOpen(ParseResult result, out int exitCode, bool quietIfMissing = false)
    {
        exitCode = 0;
        if (quietIfMissing && result.GetValue(_cardOption) is null && !IsFake(result))
        {
            WaitForCard(TimeSpan.FromSeconds(10));
        }

        try
        {
            var backend = OpenBackend(result);
            try
            {
                CheckControls(MixerDevices.For(backend));
            }
            catch
            {
                backend.Dispose();
                throw;
            }

            return backend;
        }
        catch (Exception ex) when (ex is MixerException or DllNotFoundException)
        {
            // No Babyface card, but the unit may be on the bus in a mode no driver handles here.
            var noCard = result.GetValue(_cardOption) is null && !IsFake(result) ? new ModeProbe().Probe().NoCardExplanation() : null;
            if (noCard is not null)
            {
                Log.Warning(noCard);
                Console.WriteLine(noCard);
                exitCode = quietIfMissing ? 0 : 1;
                return null;
            }

            if (quietIfMissing && result.GetValue(_cardOption) is null && !IsFake(result) && !HasBabyfaceCard())
            {
                Console.WriteLine("No Babyface Pro connected; nothing to do.");
                return null;
            }

            Console.Error.WriteLine($"bbfmix: {ex.Message}");
            exitCode = 1;
            return null;
        }
    }

    private static bool HasBabyfaceCard() => AlsaMixerBackend.ListCards()
        .Any(c => c.Name.Contains(AlsaMixerBackend.DefaultCardNamePattern, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// For the hotplug service: a unit starting in PC mode first shows up for a moment in
    /// class-compliant mode, which starts the service, and its PC-mode card arrives a few seconds
    /// later while the service still runs (so that arrival starts nothing). Wait for it.
    /// </summary>
    private static void WaitForCard(TimeSpan timeout)
    {
        try
        {
            var deadline = DateTime.UtcNow + timeout;
            if (HasBabyfaceCard())
            {
                return;
            }

            Log.Info($"No Babyface card yet; waiting up to {timeout.TotalSeconds:0} s for one");
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(250);
                if (HasBabyfaceCard())
                {
                    Log.Info("A Babyface card appeared");
                    Thread.Sleep(500); // let the driver finish setting up its controls
                    return;
                }
            }
        }
        catch (DllNotFoundException)
        {
            // No ALSA library: the open below reports it.
        }
    }

    /// <summary>
    /// Refuses cards that are not a Babyface Pro at all. Warns when only some controls are
    /// missing (older kernels, for example, may not have the Main-Out controls).
    /// </summary>
    private static void CheckControls(IMixerDevice model)
    {
        var missing = model.MissingControls();
        if (missing.Count == model.ExpectedControlCount)
        {
            throw new MixerException($"{model.Backend.CardName} [{model.Backend.CardId}] has none of the Babyface Pro mixer controls. Pick another card with --card (see \"bbfmix cards\").");
        }

        if (missing.Count > 0)
        {
            Console.Error.WriteLine($"bbfmix: warning: {model.Backend.CardName} is missing {missing.Count} expected controls (first: \"{missing[0]}\"). Commands that need them will fail.");
        }
    }

    public static int Run(ParseResult result, Action<IMixerDevice> action)
    {
        using var backend = TryOpen(result, out var exitCode);
        if (backend is null)
        {
            return exitCode;
        }

        return Run(() => action(MixerDevices.For(backend)));
    }

    public static int Run(Action action)
    {
        try
        {
            action();
            return 0;
        }
        catch (UsageException ex)
        {
            Log.Warning(ex.Message);
            if (!Log.IsVerbose)
            {
                Console.Error.WriteLine($"bbfmix: {ex.Message}");
            }

            return 2;
        }
        catch (Exception ex) when (ex is MixerException or ConfigException or DllNotFoundException or IOException or UnauthorizedAccessException)
        {
            Log.Error(ex.Message);
            if (!Log.IsVerbose)
            {
                Console.Error.WriteLine($"bbfmix: {ex.Message}"); // verbose mode echoes the log line already
            }

            return 1;
        }
        catch (Exception ex)
        {
            // A bug. The interactive mixer has restored the terminal by now (its app is disposed).
            Log.Error("Unexpected error", ex);
            Console.Error.WriteLine($"bbfmix: unexpected error: {ex.Message}");
            Console.Error.WriteLine($"Details are in {LogFile}. Please include them when reporting a bug (bbfmix debug-info collects them).");
            return 70;
        }
    }
}

internal sealed class UsageException(string message) : Exception(message);
