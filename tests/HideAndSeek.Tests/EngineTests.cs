using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;

namespace HideAndSeek.Tests;

public class PhaseMachineTests
{
    [Fact]
    public void Every_phase_has_transitions_except_none_missing()
    {
        foreach (var phase in Enum.GetValues<GamePhase>())
            Assert.NotEmpty(PhaseMachine.TargetsOf(phase));
    }

    [Theory]
    [InlineData(GamePhase.Lobby, GamePhase.Seeking)]
    [InlineData(GamePhase.Completed, GamePhase.Seeking)]
    [InlineData(GamePhase.Hiding, GamePhase.Lobby)]
    [InlineData(GamePhase.Cancelled, GamePhase.RoundResults)]
    public void Invalid_transitions_are_refused(GamePhase from, GamePhase to) => Assert.False(PhaseMachine.CanTransition(from, to));

    [Fact]
    public void Full_round_walks_the_expected_phases()
    {
        var s = Presets.Create(Presets.Casual);
        s.Timing.Rounds = 2;
        var sim = new Sim(s);
        sim.StartToSeeking();
        sim.Advance(s.Timing.SeekingSeconds + 1);
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        Assert.Equal("Hiders", sim.Room.LastRound!.Winner);
        sim.Advance(s.Timing.RoundResultsSeconds + 1);
        Assert.Equal(GamePhase.Intermission, sim.Room.Phase);
        sim.Advance(s.Timing.IntermissionSeconds);
        Assert.Equal(GamePhase.Preparation, sim.Room.Phase);
        Assert.Equal(2, sim.Room.Round);
        sim.Advance(s.Timing.PreparationSeconds + s.Timing.HidingSeconds + s.Timing.SeekingSeconds + 3);
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        sim.Advance(s.Timing.RoundResultsSeconds + 1);
        Assert.Equal(GamePhase.TournamentResults, sim.Room.Phase);
        Assert.False(string.IsNullOrEmpty(sim.Room.ChampionId));
        sim.Advance(61);
        Assert.Equal(GamePhase.Completed, sim.Room.Phase);
        Assert.True(sim.HostDo(HostAction.ReturnToLobby).Ok);
        Assert.Equal(GamePhase.Lobby, sim.Room.Phase);
    }

    [Fact]
    public void Ready_check_moves_unready_players_to_spectators()
    {
        var sim = new Sim(players: 4);
        sim.Do(sim.P["Player1"], PlayerAction.SetReady, c => c.Flag = true);
        sim.Do(sim.P["Player2"], PlayerAction.SetReady, c => c.Flag = true);
        Assert.True(sim.HostDo(HostAction.StartMatch).Ok);
        Assert.Equal(GamePhase.ReadyCheck, sim.Room.Phase);
        sim.Advance(sim.Room.Settings.Timing.ReadyCheckSeconds + 1);
        Assert.Equal(GamePhase.Preparation, sim.Room.Phase);
        Assert.True(sim.P["Player3"].Observer);
        Assert.Equal(PlayerRole.Spectator, sim.P["Player4"].Role);
    }

    [Fact]
    public void Ready_check_with_too_few_players_returns_to_lobby()
    {
        var sim = new Sim(players: 3);
        sim.Do(sim.P["Player1"], PlayerAction.SetReady, c => c.Flag = true);
        sim.HostDo(HostAction.StartMatch);
        sim.Advance(sim.Room.Settings.Timing.ReadyCheckSeconds + 1);
        Assert.Equal(GamePhase.Lobby, sim.Room.Phase);
    }

    [Fact]
    public void Pause_freezes_the_timer_and_resume_restores_it()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        sim.Advance(100);
        var remaining = sim.Room.PhaseEndsAtMs - sim.Clock.NowMs;
        Assert.True(sim.HostDo(HostAction.Pause).Ok);
        Assert.Equal(GamePhase.Paused, sim.Room.Phase);
        sim.Advance(5000);
        Assert.Equal(GamePhase.Paused, sim.Room.Phase);
        Assert.True(sim.HostDo(HostAction.Resume).Ok);
        Assert.Equal(GamePhase.Seeking, sim.Room.Phase);
        Assert.Equal(remaining, sim.Room.PhaseEndsAtMs - sim.Clock.NowMs);
    }

    [Fact]
    public void Restart_round_reverts_points_and_keeps_round_number()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        sim.CatchAndConfirm(seeker, sim.Hiders[0]);
        Assert.True(seeker.Score > 0);
        Assert.True(sim.HostDo(HostAction.RestartRound).Ok);
        Assert.Equal(1, sim.Room.Round);
        Assert.Equal(GamePhase.Preparation, sim.Room.Phase);
        Assert.All(sim.Room.Players, p => Assert.Equal(0, p.Score));
    }

    [Fact]
    public void Cancel_and_return_to_lobby()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        Assert.True(sim.HostDo(HostAction.Cancel).Ok);
        Assert.Equal(GamePhase.Cancelled, sim.Room.Phase);
        Assert.True(sim.HostDo(HostAction.ReturnToLobby).Ok);
        Assert.All(sim.Room.Players, p => Assert.Equal(PlayerRole.Unassigned, p.Role));
    }
}

public class LobbyTests
{
    [Fact]
    public void First_player_is_host_and_names_are_unique_and_clean()
    {
        var sim = new Sim(players: 1);
        Assert.Equal(sim.P["Player1"].Id, sim.Room.HostId);
        sim.Engine.AddPlayer("player1", "", false, false, out var dup);
        Assert.Equal("player1 2", dup!.Name);
        sim.Engine.AddPlayer("Evil\u0007‮Name", "", false, false, out var weird);
        Assert.Equal("EvilName", weird!.Name);
        Assert.False(sim.Engine.AddPlayer(" ", "", false, false, out _).Ok);
    }

    [Fact]
    public void Non_host_cannot_use_host_commands()
    {
        var sim = new Sim();
        var r = sim.Engine.ApplyHost(sim.P["Player2"].Id, new HostCommand { Action = HostAction.StartMatch });
        Assert.False(r.Ok);
        Assert.False(sim.Engine.UpdateSettings(sim.P["Player2"].Id, new MatchSettings()).Ok);
    }

    [Fact]
    public void Kick_transfer_and_host_migration()
    {
        var sim = new Sim();
        Assert.True(sim.HostDo(HostAction.Kick, c => c.TargetPlayerId = sim.P["Player4"].Id).Ok);
        Assert.Null(sim.Room.Find(sim.P["Player4"].Id));
        Assert.True(sim.HostDo(HostAction.TransferHost, c => c.TargetPlayerId = sim.P["Player2"].Id).Ok);
        Assert.Equal(sim.P["Player2"].Id, sim.Room.HostId);

        sim.Engine.SetConnected(sim.P["Player2"].Id, false);
        sim.Advance(GameEngine.HostMigrationAfterMs / 1000.0 + 1);
        Assert.Equal(sim.P["Player1"].Id, sim.Room.HostId);
    }

    [Fact]
    public void Late_joiners_watch_unless_allowed_and_then_play_next_round()
    {
        var s = Presets.Create(Presets.Casual);
        var sim = new Sim(s);
        sim.StartToSeeking();
        var late = sim.Add("Late");
        Assert.True(late.Observer);

        var s2 = Presets.Create(Presets.Casual);
        s2.Players.AllowLateJoin = true;
        s2.Timing.Rounds = 2;
        var sim2 = new Sim(s2);
        sim2.StartToSeeking();
        var late2 = sim2.Add("Late");
        Assert.False(late2.Observer);
        Assert.Equal(PlayerRole.Spectator, late2.Role);
        sim2.HostDo(HostAction.EndRound);
        sim2.HostDo(HostAction.NextRound);
        sim2.HostDo(HostAction.NextRound);
        Assert.Equal(2, sim2.Room.Round);
        Assert.True(late2.Role is PlayerRole.Hider or PlayerRole.Seeker);
    }

    [Fact]
    public void Duplicate_and_stale_sequence_numbers_are_ignored()
    {
        var sim = new Sim();
        var p = sim.P["Player2"];
        Assert.True(sim.Engine.ApplyPlayer(p.Id, new PlayerCommand { Seq = 10, Action = PlayerAction.SetReady, Flag = true }).Ok);
        Assert.True(sim.Engine.ApplyPlayer(p.Id, new PlayerCommand { Seq = 9, Action = PlayerAction.SetReady, Flag = false }).Ok);
        Assert.True(p.Ready); // stale command was not applied
        Assert.True(sim.Engine.ApplyPlayer(p.Id, new PlayerCommand { Seq = 10, Action = PlayerAction.SetReady, Flag = false }).Ok);
        Assert.True(p.Ready); // duplicate was not applied
    }

    [Fact]
    public void Settings_cannot_change_mid_round_and_are_clamped()
    {
        var sim = new Sim();
        var bad = Presets.Create(Presets.Casual);
        bad.Timing.SeekingSeconds = 5;
        bad.Players.Lives = 99;
        var r = sim.Engine.UpdateSettings(sim.Room.HostId, bad);
        Assert.Equal(60, sim.Room.Settings.Timing.SeekingSeconds);
        Assert.Equal(9, sim.Room.Settings.Players.Lives);
        Assert.Contains("Saved with adjustments", r.Error);
        sim.StartToSeeking();
        Assert.False(sim.Engine.UpdateSettings(sim.Room.HostId, Presets.Create(Presets.Casual)).Ok);
    }
}

public class SettingsTests
{
    [Fact]
    public void Presets_match_the_design_table()
    {
        var casual = Presets.Create(Presets.Casual);
        Assert.Equal((60, 600, 1, false, HintLevel.Manual, false, 1, 3),
            (casual.Timing.HidingSeconds, casual.Timing.SeekingSeconds, casual.Players.SeekerCount, casual.Players.HidersCanRelocate, casual.Hints.Level, casual.Chaos.Enabled, casual.Players.Lives, casual.Timing.Rounds));
        var comp = Presets.Create(Presets.Competitive);
        Assert.Equal((90, 900, 2, false, HintLevel.Limited, false, 1, 5),
            (comp.Timing.HidingSeconds, comp.Timing.SeekingSeconds, comp.Players.SeekerCount, comp.Players.HidersCanRelocate, comp.Hints.Level, comp.Chaos.Enabled, comp.Players.Lives, comp.Timing.Rounds));
        var chaos = Presets.Create(Presets.KittyChaos);
        Assert.Equal((60, 600, 1, true, HintLevel.Enabled, true, 2, 5, 30, 90),
            (chaos.Timing.HidingSeconds, chaos.Timing.SeekingSeconds, chaos.Players.SeekerCount, chaos.Players.HidersCanRelocate, chaos.Hints.Level, chaos.Chaos.Enabled, chaos.Players.Lives, chaos.Timing.Rounds, chaos.Chaos.MinIntervalSeconds, chaos.Chaos.MaxIntervalSeconds));
        foreach (var s in new[] { casual, comp, chaos })
        {
            Assert.False(s.Movement.Mounts);
            Assert.False(s.Movement.Flying);
        }
    }

    [Fact]
    public void Export_import_round_trips_and_classifies()
    {
        var s = Presets.Create(Presets.Competitive);
        Assert.Equal(RulesetClass.Standard, Presets.Classify(s));
        var back = Presets.Import(Presets.Export(s), out var error);
        Assert.NotNull(back);
        Assert.Equal("", error);
        Assert.Equal(RulesetClass.Standard, Presets.Classify(back!));
        back!.Players.Lives = 3;
        Assert.Equal(RulesetClass.Customized, Presets.Classify(back));
        Assert.Null(Presets.Import("not json", out _));
    }

    [Fact]
    public void Unknown_chaos_overrides_are_dropped()
    {
        var s = Presets.Create(Presets.KittyChaos);
        s.Chaos.Events["made_up"] = new ChaosEventOverride();
        s.Chaos.Events["curiosity"] = new ChaosEventOverride { Weight = 500 };
        SettingsValidator.Normalize(s);
        Assert.False(s.Chaos.Events.ContainsKey("made_up"));
        Assert.Equal(100, s.Chaos.Events["curiosity"].Weight);
    }

    [Fact]
    public void Room_codes_are_well_formed()
    {
        var rng = new SeededRandom(1);
        var codes = Enumerable.Range(0, 500).Select(_ => Ids.NewRoomCode(rng)).ToList();
        Assert.All(codes, c => Assert.Matches("^HS-[A-HJ-NP-Z2-8]{6}$", c));
        Assert.Equal("HS-ABC234", Ids.NormalizeRoomCode(" hs-abc 234 "));
        Assert.Equal("HS-ABC234", Ids.NormalizeRoomCode("ABC234"));
    }
}
