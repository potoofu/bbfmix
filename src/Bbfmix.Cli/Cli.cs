using System.CommandLine;
using Bbfmix.Core.Alsa;
using Bbfmix.Core.Babyface;
using Bbfmix.Core.Commands;
using Bbfmix.Core.Mixer;

namespace Bbfmix.Cli;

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

    private static readonly Option<string> _panLawOption = new("--pan-law")
    {
        Description = "How pan spreads a source over a stereo pair: constant-power (-3 dB at centre) or balance (0 dB at centre).",
        Recursive = true,
        DefaultValueFactory = _ => "constant-power",
    };

    public static RootCommand Build()
    {
        _panLawOption.AcceptOnlyFromAmong("constant-power", "balance");

        var root = new RootCommand("Mixer and routing tool for the RME Babyface Pro (FS) on Linux.");
        root.Options.Add(_cardOption);
        root.Options.Add(_fakeOption);
        root.Options.Add(_panLawOption);
        root.SetAction(_ =>
        {
            Console.WriteLine("The interactive mixer (TUI) is not built yet. Try \"bbfmix dump\" or \"bbfmix --help\".");
            return 0;
        });

        root.Subcommands.Add(BuildCards());
        root.Subcommands.Add(BuildDump());
        root.Subcommands.Add(BuildGet());
        root.Subcommands.Add(BuildSet());
        root.Subcommands.Add(BuildMonitor());
        return root;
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
                Dump.Summary(model, PanLawOf(result), result.GetValue(all));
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
            var control = model.Backend.Controls.FirstOrDefault(c => string.Equals(c.Name, wanted, StringComparison.OrdinalIgnoreCase))
                ?? throw new MixerException($"No control named \"{wanted}\". \"bbfmix dump --raw\" lists them all.");
            var value = model.Backend.Read(control.Name);
            Console.WriteLine($"{control.Name} = {model.Describe(control.Name, value)}");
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
            var request = SetRequest.Parse(result.GetRequiredValue(words), result.GetValue(pan), out var error)
                ?? throw new UsageException(error!);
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

            var model = new BabyfaceModel(backend);
            backend.ControlChanged += (_, e) =>
            {
                try
                {
                    var value = backend.Read(e.Name);
                    Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff}  {e.Name} = {model.Describe(e.Name, value)}");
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

    private static PanLaw PanLawOf(ParseResult result) =>
        result.GetValue(_panLawOption) == "balance" ? PanLaw.Balance : PanLaw.ConstantPower;

    private static IMixerBackend OpenBackend(ParseResult result)
    {
        if (result.GetValue(_fakeOption))
        {
            return new FakeMixerBackend(FakeStatePath());
        }

        return AlsaMixerBackend.Open(result.GetValue(_cardOption));
    }

    private static string FakeStatePath()
    {
        var stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrEmpty(stateHome))
        {
            stateHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        }

        return Path.Combine(stateHome, "bbfmix", "fake-mixer.json");
    }

    private static IMixerBackend? TryOpen(ParseResult result, out int exitCode)
    {
        exitCode = 0;
        try
        {
            var backend = OpenBackend(result);
            try
            {
                CheckControls(new BabyfaceModel(backend));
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
            Console.Error.WriteLine($"bbfmix: {ex.Message}");
            exitCode = 1;
            return null;
        }
    }

    /// <summary>
    /// Refuses cards that are not a Babyface Pro at all. Warns when only some controls are
    /// missing (older kernels, for example, may not have the Main-Out controls).
    /// </summary>
    private static void CheckControls(BabyfaceModel model)
    {
        var missing = model.MissingControls();
        if (missing.Count == ControlNames.AllDefinitions.Count)
        {
            throw new MixerException($"{model.Backend.CardName} [{model.Backend.CardId}] has none of the Babyface Pro mixer controls. Pick another card with --card (see \"bbfmix cards\").");
        }

        if (missing.Count > 0)
        {
            Console.Error.WriteLine($"bbfmix: warning: {model.Backend.CardName} is missing {missing.Count} expected controls (first: \"{missing[0]}\"). Commands that need them will fail.");
        }
    }

    private static int Run(ParseResult result, Action<BabyfaceModel> action)
    {
        using var backend = TryOpen(result, out var exitCode);
        if (backend is null)
        {
            return exitCode;
        }

        return Run(() => action(new BabyfaceModel(backend)));
    }

    private static int Run(Action action)
    {
        try
        {
            action();
            return 0;
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine($"bbfmix: {ex.Message}");
            return 2;
        }
        catch (Exception ex) when (ex is MixerException or DllNotFoundException)
        {
            Console.Error.WriteLine($"bbfmix: {ex.Message}");
            return 1;
        }
    }
}

internal sealed class UsageException(string message) : Exception(message);
