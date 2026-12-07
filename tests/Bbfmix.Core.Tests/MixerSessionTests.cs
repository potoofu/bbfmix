using Bbfmix.Core.Devices;
using Bbfmix.Core.Devices.ClassCompliant;
using Bbfmix.Core.Config;
using Bbfmix.Core.Mixer;
using Bbfmix.Core.Presets;
using Bbfmix.Core.Session;

namespace Bbfmix.Core.Tests;

public sealed class MixerSessionTests : IDisposable
{
    private static readonly Source In4 = Source.FromInput(Input.IN4);
    private static readonly Source An1 = Source.FromInput(Input.AN1);
    private static readonly Source PcmPh3 = Source.FromPlayback(Output.PH3);

    private readonly FakeMixerBackend _backend = new();
    private readonly ClassCompliantDevice _model;
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bbfmix-session-");
    private readonly PresetStore _store;

    public MixerSessionTests()
    {
        _model = new ClassCompliantDevice(_backend);
        _store = new PresetStore(Path.Combine(_dir.FullName, "presets"));
    }

    public void Dispose()
    {
        _backend.Dispose();
        _dir.Delete(recursive: true);
    }

    private string ConfigFile => Path.Combine(_dir.FullName, "config.toml");

    private MixerSession NewSession(bool allowBoost = false, bool fake = false, BbfmixConfig? config = null) => new(_model, new SessionOptions
    {
        PanLaw = PanLaw.ConstantPower,
        Presets = _store,
        SyncFile = Path.Combine(_dir.FullName, "sync.json"),
        ConfigFile = ConfigFile,
        Config = config ?? new BbfmixConfig(),
        IsFake = fake,
        AllowBoost = allowBoost,
    });

    private static void Select(MixerSession session, Source source) => session.Select(source);

    [Fact]
    public void Rows_are_the_routed_sources_then_the_output_level()
    {
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        _model.SetMix(In4, OutputPair.Phones, new Mix(-12, 0), PanLaw.ConstantPower);
        using var session = NewSession();

        Assert.Equal([MixerRow.OutputLevel], session.Rows); // Main: nothing routed
        session.Pair = OutputPair.Phones;
        Assert.Equal([new MixerRow(In4), new MixerRow(PcmPh3), MixerRow.OutputLevel], session.Rows);
        Assert.Equal(22, session.OffSources.Count);

        session.ToggleShowAll();
        Assert.Equal(25, session.Rows.Count);
    }

    [Fact]
    public void A_source_turned_off_stays_listed_until_another_row_is_selected()
    {
        _model.SetMix(In4, OutputPair.Phones, new Mix(-59, 0), PanLaw.ConstantPower);
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, In4);

        session.ChangeLevel(-MixerSession.LevelStep);
        session.ChangeLevel(-MixerSession.LevelStep);
        Assert.True(double.IsNegativeInfinity(session.MixOf(In4).LevelDb));
        Assert.Contains(new MixerRow(In4), session.Rows);

        session.Selected++;
        Assert.True(session.CurrentRow.IsOutputLevel);
        Assert.DoesNotContain(new MixerRow(In4), session.Rows);
    }

    [Fact]
    public void Adding_a_source_routes_it_and_selects_it()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        session.AddSource(In4);

        Assert.Equal(MixerSession.AddLevelDb, session.MixOf(In4).LevelDb, 1);
        Assert.Equal(0, session.MixOf(In4).Pan, 1);
        Assert.Equal(new MixerRow(In4), session.CurrentRow);
        Assert.DoesNotContain(In4, session.OffSources);

        session.SetLevel(-6);
        session.AddSource(In4); // already there: unchanged
        Assert.Equal(-6, session.MixOf(In4).LevelDb, 1);
    }

    [Fact]
    public void Removing_a_source_takes_it_out_and_adding_brings_its_level_back()
    {
        _model.SetMix(In4, OutputPair.Phones, new Mix(-12, -40), PanLaw.ConstantPower);
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, 0), PanLaw.ConstantPower);
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, In4);

        session.RemoveSource();
        Assert.True(double.IsNegativeInfinity(session.MixOf(In4).LevelDb));
        Assert.DoesNotContain(new MixerRow(In4), session.Rows);
        Assert.Equal(new MixerRow(PcmPh3), session.CurrentRow); // the next row
        Assert.Contains(In4, session.OffSources);

        session.AddSource(In4);
        Assert.Equal(-12, session.MixOf(In4).LevelDb, 1);
        Assert.Equal(-40, session.MixOf(In4).Pan, 1);
    }

    [Fact]
    public void A_muted_source_can_be_removed_and_comes_back_at_its_level()
    {
        _model.SetMix(In4, OutputPair.Phones, new Mix(-6, 0), PanLaw.ConstantPower);
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, In4);
        session.ToggleMute();

        session.RemoveSource();
        Assert.False(session.IsInMix(In4));
        Assert.True(session.CurrentRow.IsOutputLevel);
        session.AddSource(In4);
        Assert.Equal(-6, session.MixOf(In4).LevelDb, 1);
    }

    [Fact]
    public void The_output_level_and_a_soloed_source_are_not_removed()
    {
        _model.SetMix(In4, OutputPair.Phones, new Mix(-6, 0), PanLaw.ConstantPower);
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, In4);
        session.ToggleSolo();
        session.RemoveSource();
        Assert.True(session.MessageIsError);
        Assert.Equal(-6, session.MixOf(In4).LevelDb, 1);

        session.Selected = session.Rows.Count - 1;
        session.RemoveSource();
        Assert.True(session.MessageIsError);
    }

    [Fact]
    public void Muted_and_soloed_out_sources_stay_listed()
    {
        _model.SetMix(In4, OutputPair.Phones, new Mix(-12, 0), PanLaw.ConstantPower);
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        using var session = NewSession();
        session.Pair = OutputPair.Phones;

        Select(session, In4);
        session.ToggleMute();
        Select(session, PcmPh3);
        Assert.Contains(new MixerRow(In4), session.Rows); // muted

        Select(session, In4);
        session.ToggleMute();
        Select(session, PcmPh3);
        session.ToggleSolo();
        Assert.True(double.IsNegativeInfinity(session.MixOf(In4).LevelDb));
        Assert.Contains(new MixerRow(In4), session.Rows); // off because of the solo
    }

    [Fact]
    public void Switching_mix_does_not_carry_an_off_source_over()
    {
        _model.SetMix(In4, OutputPair.Phones, new Mix(-12, 0), PanLaw.ConstantPower);
        _model.SetMix(In4, OutputPair.Main, new Mix(-6, 0), PanLaw.ConstantPower);
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        using var session = NewSession();
        session.Pair = OutputPair.Phones;

        Select(session, In4);
        session.Pair = OutputPair.Main;
        Assert.Equal(new MixerRow(In4), session.CurrentRow); // routed there too: kept

        session.Pair = OutputPair.Phones;
        Select(session, PcmPh3);
        session.Pair = OutputPair.Main;
        Assert.Equal(new MixerRow(In4), session.CurrentRow); // PH3 is off in Main: first row instead
        Assert.DoesNotContain(new MixerRow(PcmPh3), session.Rows);

        session.Pair = OutputPair.Adat78; // nothing routed: In4 must not come along
        Assert.Equal([MixerRow.OutputLevel], session.Rows);
    }

    [Fact]
    public void Level_steps_from_off_and_never_above_0_dB()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, In4);

        session.ChangeLevel(1);
        Assert.Equal(-60, session.MixOf(In4).LevelDb, 6);

        session.SetLevel(-3);
        session.ChangeLevel(MixerSession.LevelBigStep);
        Assert.Equal(0, session.MixOf(In4).LevelDb, 2);
        Assert.Equal(0, session.MixOf(In4).Pan, 1);

        session.ChangeLevel(1);
        Assert.Equal(0, session.MixOf(In4).LevelDb, 2);
        Assert.Contains("--allow-boost", session.Message);
    }

    [Fact]
    public void Steps_keep_moving_at_the_bottom_of_the_scale()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, PcmPh3);

        var levels = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            session.ChangeLevel(MixerSession.LevelStep);
            levels.Add(session.MixOf(PcmPh3).LevelDb);
        }

        Assert.Equal([-60, -59, -58, -57, -56], levels);
    }

    [Fact]
    public void Pan_reaches_both_ends_at_low_levels()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, PcmPh3);
        session.ChangeLevel(MixerSession.LevelStep); // -60 dB

        var pans = new List<double>();
        for (var i = 0; i < 11; i++)
        {
            session.ChangePan(MixerSession.PanStep);
            pans.Add(session.MixOf(PcmPh3).Pan);
        }

        Assert.Equal([10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 100], pans);
        Assert.Equal(0, _model.GetRouteRaw(PcmPh3, Output.PH3)); // hard right: left side really off

        for (var i = 0; i < 20; i++)
        {
            session.ChangePan(-MixerSession.PanStep);
        }

        Assert.Equal(-100, session.MixOf(PcmPh3).Pan);
        Assert.Equal(0, _model.GetRouteRaw(PcmPh3, Output.PH4));
    }

    [Fact]
    public void A_source_turned_off_and_on_again_keeps_its_pan()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        session.AddSource(PcmPh3);
        session.SetPan(100);
        session.SetLevel(double.NegativeInfinity);
        Assert.Equal(100, session.MixOf(PcmPh3).Pan);

        session.ChangeLevel(MixerSession.LevelStep);
        Assert.Equal(100, session.MixOf(PcmPh3).Pan);

        session.SetLevel(double.NegativeInfinity);
        Select(session, In4); // PH3 leaves the list
        session.AddSource(PcmPh3);
        Assert.Equal(MixerSession.AddLevelDb, session.MixOf(PcmPh3).LevelDb, 6);
        Assert.Equal(100, session.MixOf(PcmPh3).Pan);
    }

    [Fact]
    public void A_change_from_outside_replaces_what_the_session_remembers()
    {
        using var session = NewSession();
        Select(session, In4);
        session.SetLevel(-12);
        _model.SetMix(In4, OutputPair.Main, new Mix(-6, 50), PanLaw.ConstantPower); // e.g. another bbfmix
        Assert.Equal(-6, session.MixOf(In4).LevelDb, 1);
        Assert.Equal(50, session.MixOf(In4).Pan, 0);
    }

    [Fact]
    public void Boost_allows_up_to_6_dB()
    {
        using var session = NewSession(allowBoost: true);
        Select(session, In4);
        session.SetLevel(10);
        Assert.Equal(Levels.MaxDb, session.MixOf(In4).LevelDb, 1);
    }

    [Fact]
    public void Pan_needs_a_level_and_keeps_it()
    {
        using var session = NewSession();
        Select(session, In4);
        session.ChangePan(MixerSession.PanStep);
        Assert.True(session.MessageIsError);

        session.SetLevel(-12);
        session.ChangePan(-MixerSession.PanStep);
        session.ChangePan(-MixerSession.PanStep);
        var mix = session.MixOf(In4);
        Assert.Equal(-20, mix.Pan, 0);
        Assert.Equal(-12, mix.LevelDb, 1);
    }

    [Fact]
    public void Output_level_starts_quiet_when_unknown()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        session.Selected = session.Rows.Count - 1;
        Assert.Equal((null, null), session.OutputLevel);

        session.ChangeLevel(1);
        Assert.Equal(MixerSession.UnknownOutputStartDb, session.OutputLevel.Left!.Value, 1);
        Assert.Equal(MixerSession.UnknownOutputStartDb, session.OutputLevel.Right!.Value, 1);

        session.ChangeLevel(1);
        Assert.Equal(MixerSession.UnknownOutputStartDb + 1, session.OutputLevel.Left!.Value, 1);
    }

    [Fact]
    public void Mute_remembers_the_level_and_pan()
    {
        using var session = NewSession();
        Select(session, In4);
        session.SetLevel(-12);
        session.SetPan(30);

        session.ToggleMute();
        Assert.True(double.IsNegativeInfinity(session.MixOf(In4).LevelDb));
        Assert.True(session.IsMuted(In4));

        session.ToggleMute();
        Assert.False(session.IsMuted(In4));
        Assert.Equal(-12, session.MixOf(In4).LevelDb, 1);
        Assert.Equal(30, session.MixOf(In4).Pan, 0);
    }

    [Fact]
    public void Mute_on_a_source_that_was_never_on_says_how_to_route_it()
    {
        using var session = NewSession();
        Select(session, In4);
        session.ToggleMute();
        Assert.True(session.MessageIsError);
    }

    [Fact]
    public void Solo_turns_others_off_and_back_on()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        _model.SetMix(In4, OutputPair.Phones, new Mix(-12, 0), PanLaw.ConstantPower);
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        _model.SetMix(An1, OutputPair.Main, new Mix(-6, 0), PanLaw.ConstantPower); // other mix: untouched

        Select(session, In4);
        session.ToggleSolo();
        Assert.Equal(In4, session.SoloedSource);
        Assert.True(double.IsNegativeInfinity(session.MixOf(PcmPh3).LevelDb));
        Assert.Equal(-12, session.MixOf(In4).LevelDb, 1);
        Assert.Equal(-6, _model.GetMix(An1, OutputPair.Main, PanLaw.ConstantPower).LevelDb, 1);

        session.ToggleSolo();
        Assert.Null(session.SoloedSource);
        Assert.Equal(0, session.MixOf(PcmPh3).LevelDb, 1);
        Assert.Equal(-100, session.MixOf(PcmPh3).Pan, 0);
    }

    [Fact]
    public void Ending_solos_restores_every_mix()
    {
        using var session = NewSession();
        _model.SetMix(In4, OutputPair.Phones, new Mix(-12, 0), PanLaw.ConstantPower);
        _model.SetMix(PcmPh3, OutputPair.Phones, new Mix(0, -100), PanLaw.ConstantPower);
        session.Pair = OutputPair.Phones;
        Select(session, In4);
        session.ToggleSolo();
        session.Pair = OutputPair.Main;

        session.EndSolos();
        Assert.Equal(OutputPair.Main, session.Pair);
        Assert.Equal(0, _model.GetMix(PcmPh3, OutputPair.Phones, PanLaw.ConstantPower).LevelDb, 1);
        session.Pair = OutputPair.Phones;
        Assert.Null(session.SoloedSource);
    }

    [Fact]
    public void Broken_routes_are_refused_with_a_message()
    {
        using var session = NewSession();
        _backend.Write(ControlNames.Route(In4, Output.AN1), 1); // odd: the kernel bug
        Select(session, In4);
        session.ChangeLevel(1);
        Assert.True(session.MessageIsError);
        Assert.Contains("unplugged", session.Message);
        Assert.Equal(1, session.BrokenRouteCount);
    }

    [Fact]
    public void Input_settings()
    {
        using var session = NewSession();
        Select(session, An1);
        Assert.Equal(Input.AN1, session.SelectedInput);
        Assert.Null(session.GainOf(Input.AN1)); // 0: unknown

        session.ChangeGain(+1);
        Assert.Equal(1, session.GainOf(Input.AN1));
        session.TogglePhantom();
        Assert.True(_model.GetPhantom(Input.AN1));
        session.TogglePad();
        Assert.True(_model.GetPad(Input.AN1));
        session.ToggleSensitivity();
        Assert.True(session.MessageIsError); // not a line input

        Select(session, In4);
        session.ChangeGain(+1);
        Assert.Equal(0.5, session.GainOf(Input.IN4));
        session.ToggleSensitivity();
        Assert.Equal(LineSensitivity.Plus4dBu, _model.GetSensitivity(Input.IN4));

        Select(session, PcmPh3);
        Assert.Null(session.SelectedInput);
    }

    [Fact]
    public void Hidden_sources_are_left_out_of_the_add_list_and_the_full_list()
    {
        using var session = NewSession();
        Select(session, In4);
        session.ToggleHidden();
        Assert.Contains("in4", BbfmixConfig.Load(ConfigFile).Hidden);

        Select(session, An1);
        session.ToggleShowAll();
        Assert.DoesNotContain(In4, session.OffSources);
        Assert.DoesNotContain(session.Rows, r => r.Source == In4);

        session.ToggleShowHidden();
        Assert.Contains(In4, session.OffSources);
        Assert.Contains(session.Rows, r => r.Source == In4);
        Select(session, In4);
        session.ToggleHidden();
        Assert.Empty(BbfmixConfig.Load(ConfigFile).Hidden);
    }

    [Fact]
    public void A_hidden_source_that_is_routed_is_still_listed()
    {
        _model.SetMix(In4, OutputPair.Main, new Mix(-12, 0), PanLaw.ConstantPower);
        using var session = NewSession(config: new BbfmixConfig { Hidden = ["in4"] });
        Assert.Contains(new MixerRow(In4), session.Rows);
    }

    [Fact]
    public void Hidden_pairs_are_left_out_of_the_tabs()
    {
        using var session = NewSession(config: new BbfmixConfig { Hidden = ["adat34", "adat56"] });
        Assert.Equal([OutputPair.Main, OutputPair.Phones, OutputPair.Spdif, OutputPair.Adat78], session.VisiblePairs);
    }

    [Fact]
    public void Save_and_apply_presets_track_dirty_state()
    {
        using var session = NewSession();
        session.Pair = OutputPair.Phones;
        Select(session, In4);
        session.SetLevel(-12);

        session.SavePreset("desk");
        Assert.Equal("desk", session.ActivePreset);
        Assert.False(session.IsDirty);
        Assert.Equal("desk", BbfmixConfig.Load(ConfigFile).ActivePreset);

        session.ChangeLevel(1);
        Assert.True(session.IsDirty);

        session.ApplyPreset("desk");
        Assert.False(session.IsDirty);
        Assert.Equal(-12, session.MixOf(In4).LevelDb, 1);
        Assert.Equal(SyncState.Known, session.Status.State);
    }

    [Fact]
    public void A_fake_apply_leaves_the_active_preset_in_config_alone()
    {
        _store.Save("desk", new Preset());
        using var session = NewSession(fake: true);
        session.ApplyPreset("desk");
        Assert.Equal("desk", session.ActivePreset);
        Assert.False(File.Exists(ConfigFile));
    }

    [Fact]
    public void Boost_presets_need_boost()
    {
        _store.Save("loud", new Preset
        {
            Mixes = new Dictionary<OutputPair, IReadOnlyDictionary<Source, Mix>> { [OutputPair.Main] = new Dictionary<Source, Mix> { [An1] = new(3, 0) } },
        });
        using var session = NewSession();
        session.ApplyPreset("loud");
        Assert.True(session.MessageIsError);
        Assert.True(double.IsNegativeInfinity(_model.GetMix(An1, OutputPair.Main, PanLaw.ConstantPower).LevelDb));
    }

    [Fact]
    public void Saving_over_a_preset_keeps_its_output_levels_and_gains()
    {
        _store.Save("desk", new Preset
        {
            Description = "mine",
            Inputs = new Dictionary<Input, InputSettings> { [Input.AN1] = new(30, Phantom: true, Pad: false) },
            OutputLevels = new Dictionary<Output, double> { [Output.PH3] = -10, [Output.PH4] = -10 },
        });
        _model.SetOutputLevelDb(Output.PH4, -20);

        using var session = NewSession();
        session.SavePreset("desk");
        var saved = _store.Load("desk");
        Assert.Equal("mine", saved.Description);
        Assert.Equal(30, saved.Inputs[Input.AN1].GainDb);
        Assert.Equal(-10, saved.OutputLevels[Output.PH3], 1); // unknown in the kernel: kept
        Assert.Equal(-20, saved.OutputLevels[Output.PH4], 1); // known: updated
    }

    [Fact]
    public void External_changes_raise_changed_and_mark_dirty()
    {
        _store.Save("desk", new Preset());
        using var session = NewSession();
        session.ApplyPreset("desk");
        Assert.False(session.IsDirty);

        var changed = 0;
        session.Changed += (_, _) => changed++;
        _backend.StartMonitoring();
        _backend.Write(ControlNames.Route(In4, Output.AN1), 16384); // as if from amixer

        Assert.Equal(1, changed);
        Assert.True(session.IsDirty);
    }
}
