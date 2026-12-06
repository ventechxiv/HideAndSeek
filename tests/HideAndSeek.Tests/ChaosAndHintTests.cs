using System.Text.Json;
using HideAndSeek.Core.Chaos;
using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;

namespace HideAndSeek.Tests;

public class ChaosTests
{
    private static Sim ChaosSim(int players = 6, Action<MatchSettings>? tweak = null, int seed = 3)
    {
        var s = Presets.Create(Presets.KittyChaos);
        s.Area.Checkpoints.Add(new Checkpoint { Name = "the fountain", TerritoryId = 132, X = 1, Z = 1 });
        tweak?.Invoke(s);
        var sim = new Sim(s, players, seed);
        sim.StartToSeeking();
        return sim;
    }

    [Fact]
    public void Catalog_ids_are_unique_and_conflicts_point_to_real_events()
    {
        Assert.Equal(18, ChaosCatalog.All.Count);
        Assert.Equal(ChaosCatalog.All.Count, ChaosCatalog.All.Select(e => e.Id).Distinct().Count());
        foreach (var e in ChaosCatalog.All)
        {
            Assert.All(e.ConflictsWith, c => Assert.NotNull(ChaosCatalog.Find(c)));
            Assert.NotEmpty(e.Modes);
        }
    }

    [Theory]
    [MemberData(nameof(EventIds))]
    public void Every_event_can_fire_in_kitty_chaos_when_its_conditions_hold(string id)
    {
        var sim = ChaosSim(tweak: s => s.Chaos.MaxSimultaneous = 5);
        if (id == "second_chance")
            while (!sim.Room.Players.Any(p => p.WasCaughtThisRound)) sim.CatchAndConfirm(sim.Seekers[0], sim.Hiders[0]);
        if (id == "last_kitty_standing")
            while (sim.Hiders.Count > 1) sim.CatchAndConfirm(sim.Seekers[0], sim.Hiders[0]);
        var r = sim.HostDo(HostAction.TriggerChaos, c => c.Text = id);
        Assert.True(r.Ok, r.Error);
        Assert.Contains(sim.Room.Current!.Chaos, c => c.EventId == id);
    }

    public static TheoryData<string> EventIds()
    {
        var data = new TheoryData<string>();
        foreach (var e in ChaosCatalog.All) data.Add(e.Id);
        return data;
    }

    [Fact]
    public void Conflicting_events_never_run_together()
    {
        var sim = ChaosSim(tweak: s => s.Chaos.MaxSimultaneous = 5);
        Assert.True(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "silent_paws").Ok);
        var r = sim.HostDo(HostAction.TriggerChaos, c => c.Text = "kitty_stampede");
        Assert.False(r.Ok);
        Assert.Contains("Conflicts", r.Error);
        Assert.True(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "double_trouble").Ok);
    }

    [Fact]
    public void Dinner_time_needs_a_checkpoint_and_betrayal_needs_two_hiders()
    {
        var sim = ChaosSim(players: 3, tweak: s => s.Area.Checkpoints.Clear());
        Assert.Contains("checkpoint", sim.HostDo(HostAction.TriggerChaos, c => c.Text = "dinner_time").Error);
        Assert.False(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "betrayal").Ok);
    }

    [Fact]
    public void Random_events_fire_in_the_configured_interval_without_conflicts()
    {
        var sim = ChaosSim(players: 8, seed: 11);
        var fired = new List<long>();
        for (var t = 0; t < 600 && sim.Room.Phase == GamePhase.Seeking; t++)
        {
            var before = sim.Room.Current!.Chaos.Count;
            sim.Advance(1);
            if (sim.Room.Current!.Chaos.Count > before) fired.Add(sim.Clock.NowMs);
            var active = sim.Room.Current.Chaos.Where(c => !c.Resolved).ToList();
            Assert.True(active.Count(c => !c.Fake) <= sim.Room.Settings.Chaos.MaxSimultaneous);
            foreach (var a in active)
            foreach (var b in active.Where(b => b != a))
                Assert.DoesNotContain(b.EventId, ChaosCatalog.Find(a.EventId)!.ConflictsWith);
        }
        Assert.True(fired.Count >= 3, $"only {fired.Count} events fired");
        for (var i = 1; i < fired.Count; i++) Assert.InRange(fired[i] - fired[i - 1], 30_000, 91_000);
    }

    [Fact]
    public void Self_confirm_challenge_rewards_completion_and_penalises_failure()
    {
        var sim = ChaosSim(tweak: s => s.Chaos.Targeting = ChaosTargetMode.Everyone);
        sim.HostDo(HostAction.TriggerChaos, c => c.Text = "curiosity");
        var instance = sim.Room.Current!.Chaos.Last();
        var hiders = instance.Affected.Select(id => sim.Room.Find(id)!).ToList();
        Assert.True(hiders.Count >= 2);
        Assert.True(sim.Do(hiders[0], PlayerAction.ConfirmChallenge, c => c.Text = instance.InstanceId).Ok);
        var seeker = sim.Seekers[0];
        Assert.False(sim.Do(seeker, PlayerAction.ConfirmChallenge, c => c.Text = instance.InstanceId).Ok);
        sim.Advance(40);
        Assert.True(instance.Resolved);
        var def = ChaosCatalog.Find("curiosity")!;
        Assert.Equal(def.Reward, hiders[0].RoundPoints);
        Assert.Equal(-def.Penalty, hiders[1].RoundPoints);

        // Host overrules the failure.
        Assert.True(sim.HostDo(HostAction.ResolveChallenge, c => { c.TargetPlayerId = hiders[1].Id; c.Text = instance.InstanceId; c.Flag = true; }).Ok);
        Assert.Equal(def.Reward, hiders[1].RoundPoints);
    }

    [Fact]
    public void Lucky_paw_blocks_the_next_catch_and_nine_lives_absorbs_one()
    {
        var sim = ChaosSim(players: 3, tweak: s => { s.Players.Lives = 1; s.Chaos.MinIntervalSeconds = 900; s.Chaos.MaxIntervalSeconds = 900; });
        sim.HostDo(HostAction.TriggerChaos, c => c.Text = "lucky_paw");
        var lucky = sim.Room.Find(sim.Room.Current!.Chaos.Last().Affected[0])!;
        Assert.True(lucky.Shield);
        sim.CatchAndConfirm(sim.Seekers[0], lucky);
        Assert.Equal(PlayerStatus.Active, lucky.Status);
        Assert.False(lucky.Shield);
        Assert.Equal(1, lucky.Escapes);

        sim.Advance(sim.Room.Settings.Catch.ImmunitySeconds + 1);
        if (sim.Room.Phase != GamePhase.Seeking) return;
        Assert.True(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "nine_lives").Ok);
        var nine = sim.Room.Find(sim.Room.Current!.Chaos.Last().Affected[0])!;
        sim.CatchAndConfirm(sim.Seekers[0], nine);
        Assert.Equal(PlayerStatus.Active, nine.Status);
        Assert.Equal(1, nine.Lives);
    }

    [Fact]
    public void Betrayal_converts_a_hider_but_never_the_last()
    {
        var sim = ChaosSim(players: 5);
        var hidersBefore = sim.Hiders.Count;
        Assert.True(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "betrayal").Ok);
        Assert.Equal(hidersBefore - 1, sim.Hiders.Count);
        while (sim.Hiders.Count > 1) sim.CatchAndConfirm(sim.Seekers[0], sim.Hiders[0]);
        // With one hider the round already ended (Kitty Chaos uses classic rules; one hider left keeps going).
        if (sim.Room.Phase == GamePhase.Seeking)
        {
            sim.Advance(300);
            if (sim.Room.Phase == GamePhase.Seeking) Assert.False(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "betrayal").Ok);
        }
    }

    [Fact]
    public void Second_chance_revives_a_caught_hider()
    {
        var sim = ChaosSim(players: 4);
        var victim = sim.Hiders[0];
        sim.CatchAndConfirm(sim.Seekers[0], victim);
        sim.CatchAndConfirm(sim.Seekers[0], victim.Lives > 0 ? victim : sim.Hiders[0]);
        var caught = sim.Room.Players.First(p => p.WasCaughtThisRound);
        Assert.NotEqual(PlayerStatus.Active, caught.Status);
        Assert.True(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "second_chance").Ok);
        Assert.Equal(PlayerStatus.Active, caught.Status);
        Assert.Equal(PlayerRole.Hider, caught.Role);
    }

    [Fact]
    public void Last_kitty_standing_starts_sudden_death_and_hiders_can_win_it()
    {
        var sim = ChaosSim(players: 4);
        while (sim.Hiders.Count > 1) sim.CatchAndConfirm(sim.Seekers[0], sim.Hiders[0]);
        Assert.True(sim.HostDo(HostAction.TriggerChaos, c => c.Text = "last_kitty_standing").Ok);
        Assert.Equal(GamePhase.SuddenDeath, sim.Room.Phase);
        sim.Advance(sim.Room.Settings.Timing.SuddenDeathSeconds + 1);
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        Assert.Equal("Hiders", sim.Room.LastRound!.Winner);
    }

    [Fact]
    public void Disabled_events_never_fire_randomly()
    {
        var sim = ChaosSim(players: 8, tweak: s =>
        {
            foreach (var e in ChaosCatalog.All.Where(e => e.Id != "false_alarm")) s.Chaos.Events[e.Id] = new ChaosEventOverride { Enabled = false };
        });
        sim.Advance(500);
        Assert.All(sim.Room.Current!.Chaos, c => Assert.Equal("false_alarm", c.EventId));
    }

    [Fact]
    public void Double_trouble_doubles_the_next_catch_only()
    {
        var sim = ChaosSim(players: 5, tweak: s => s.Scoring.QuickCatchBonus = 0);
        sim.HostDo(HostAction.TriggerChaos, c => c.Text = "double_trouble");
        var seeker = sim.Seekers[0];
        var before = seeker.RoundPoints;
        sim.CatchAndConfirm(seeker, sim.Hiders[0]);
        Assert.Equal(before + 2 * sim.Room.Settings.Scoring.Catch, seeker.RoundPoints);
        Assert.False(sim.Room.Current!.DoubleTrouble);
    }
}

public class HintTests
{
    private static Sim HintSim(Action<MatchSettings>? tweak = null)
    {
        var s = Presets.Create(Presets.KittyChaos);
        s.Chaos.Enabled = false;
        s.Mode = GameModeId.Classic;
        tweak?.Invoke(s);
        var sim = new Sim(s, players: 4);
        foreach (var p in sim.Room.Players) sim.Do(p, PlayerAction.SetPositionSharing, c => c.Flag = true);
        sim.StartToSeeking();
        return sim;
    }

    [Fact]
    public void Hot_cold_returns_a_band_only_and_respects_cooldowns()
    {
        var sim = HintSim();
        var seeker = sim.Seekers[0];
        sim.Engine.ReportPosition(seeker.Id, Sim.At(0, 0));
        var i = 0;
        foreach (var h in sim.Hiders) sim.Engine.ReportPosition(h.Id, Sim.At(20 + 100 * i++, 0));
        Assert.True(sim.Do(seeker, PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold).Ok);
        var view = ViewBuilder.Build(sim.Engine, seeker.Id);
        Assert.Equal(ProximityBand.Hot, view.LastHint!.Band);
        Assert.DoesNotContain("20", view.LastHint.Text);
        Assert.False(sim.Do(seeker, PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold).Ok);
    }

    [Fact]
    public void Room_wide_hint_budget_stops_triangulation()
    {
        var sim = HintSim(s => { s.Players.SeekerCount = 3; s.Hints.HotColdRoomLimitPerMinute = 2; });
        var seekers = sim.Seekers;
        var hider = sim.Hiders[0];
        sim.Engine.ReportPosition(hider.Id, Sim.At(0, 0));
        foreach (var s in seekers) sim.Engine.ReportPosition(s.Id, Sim.At(10, 10));
        Assert.True(sim.Do(seekers[0], PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold).Ok);
        Assert.True(sim.Do(seekers[1], PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold).Ok);
        var third = sim.Do(seekers[2], PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold);
        Assert.False(third.Ok);
        Assert.Contains("this minute", third.Error);
    }

    [Fact]
    public void Blind_hunter_blocks_hints_and_manual_level_blocks_location_hints()
    {
        var sim = HintSim(s => s.Chaos.Enabled = true);
        sim.HostDo(HostAction.TriggerChaos, c => c.Text = "blind_hunter");
        var seeker = sim.Seekers[0];
        sim.Engine.ReportPosition(seeker.Id, Sim.At(0, 0));
        Assert.Contains("Blind Hunter", sim.Do(seeker, PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold).Error);

        var manual = HintSim(s => s.Hints.Level = HintLevel.Manual);
        Assert.False(manual.Do(manual.Seekers[0], PlayerAction.RequestHint, c => c.HintKind = HintKind.HotCold).Ok);
        Assert.True(manual.Do(manual.Seekers[0], PlayerAction.RequestHint, c => c.HintKind = HintKind.Clue).Ok);
        Assert.True(manual.Hiders.All(h => h.CluesRequested));
    }

    [Fact]
    public void Clues_reach_seekers_but_not_spectators_or_other_hiders()
    {
        var sim = HintSim();
        var watcher = sim.Add("Watcher", spectator: true);
        var hider = sim.Hiders[0];
        var other = sim.Hiders[1];
        Assert.True(sim.Do(hider, PlayerAction.SubmitClue, c => c.Text = "I can smell bread").Ok);
        Assert.Single(ViewBuilder.Build(sim.Engine, sim.Seekers[0].Id).Clues);
        Assert.Empty(ViewBuilder.Build(sim.Engine, watcher.Id).Clues);
        Assert.Empty(ViewBuilder.Build(sim.Engine, other.Id).Clues);
        Assert.Equal("you", ViewBuilder.Build(sim.Engine, hider.Id).Clues.Single().From);
        var seen = ViewBuilder.Build(sim.Engine, sim.Seekers[0].Id).Clues.Single();
        Assert.Equal("a hider", seen.From);
        Assert.DoesNotContain(hider.Name, System.Text.Json.JsonSerializer.Serialize(seen));
        Assert.False(sim.Do(hider, PlayerAction.SubmitClue, c => c.Text = "again too soon").Ok);
    }

    [Fact]
    public void Positions_are_dropped_when_consent_is_withdrawn_and_after_the_round()
    {
        var sim = HintSim();
        var h = sim.Hiders[0];
        sim.Engine.ReportPosition(h.Id, Sim.At(1, 1));
        Assert.NotNull(sim.Engine.Positions.GetFresh(h.Id, sim.Clock.NowMs));
        sim.Do(h, PlayerAction.SetPositionSharing, c => c.Flag = false);
        Assert.Null(sim.Engine.Positions.GetFresh(h.Id, sim.Clock.NowMs));
        Assert.False(sim.Engine.ReportPosition(h.Id, Sim.At(1, 1)).Ok);

        var s2 = sim.Seekers[0];
        sim.Engine.ReportPosition(s2.Id, Sim.At(1, 1));
        sim.HostDo(HostAction.EndRound);
        Assert.Equal(0, sim.Engine.Positions.Count);
    }

    [Fact]
    public void Boundary_and_sector_helpers()
    {
        var area = new PlayArea { TerritoryId = 132, Shape = BoundaryShape.Circle, CenterX = 0, CenterZ = 0, Radius = 50 };
        Assert.True(Boundary.IsInside(area, 132, new(10, 0, 10)));
        Assert.False(Boundary.IsInside(area, 132, new(60, 0, 0)));
        Assert.False(Boundary.IsInside(area, 133, new(0, 0, 0)));
        area.ExtraTerritories.Add(339);
        Assert.True(Boundary.IsInside(area, 339, new(999, 0, 999)));
        Assert.Contains("north", Boundary.Sector(area, new(0, 0, -45)));
        Assert.Contains("east", Boundary.Sector(area, new(45, 0, 0)));
        var rect = new PlayArea { Shape = BoundaryShape.Rectangle, MinX = 0, MaxX = 10, MinZ = 0, MaxZ = 10, MinY = -5, MaxY = 5 };
        Assert.True(Boundary.IsInside(rect, 1, new(5, 0, 5)));
        Assert.False(Boundary.IsInside(rect, 1, new(5, 20, 5)));
    }
}

public class InformationLeakTests
{
    [Fact]
    public void Views_never_contain_positions()
    {
        var s = Presets.Create(Presets.KittyChaos);
        var sim = new Sim(s, players: 5);
        foreach (var p in sim.Room.Players) sim.Do(p, PlayerAction.SetPositionSharing, c => c.Flag = true);
        sim.StartToSeeking();
        foreach (var p in sim.Room.Players) sim.Engine.ReportPosition(p.Id, Sim.At(123.456f, 654.321f));
        foreach (var p in sim.Room.Players)
        {
            var json = JsonSerializer.Serialize(ViewBuilder.Build(sim.Engine, p.Id));
            Assert.DoesNotContain("123.45", json);
            Assert.DoesNotContain("654.32", json);
        }
    }

    [Fact]
    public void Secret_chaos_targets_and_lives_are_hidden_from_seekers()
    {
        var sim = new Sim(Presets.Create(Presets.KittyChaos), players: 5);
        sim.StartToSeeking();
        sim.HostDo(HostAction.TriggerChaos, c => c.Text = "lucky_paw");
        var lucky = sim.Room.Find(sim.Room.Current!.Chaos.Last().Affected[0])!;
        var seeker = sim.Seekers.First(x => x.Id != sim.Room.HostId);
        var view = ViewBuilder.Build(sim.Engine, seeker.Id);
        Assert.Equal("A hider", view.ActiveChaos.Single().AffectedText);
        Assert.DoesNotContain(lucky.Name, view.ActiveChaos.Single().AffectedText);
        Assert.All(view.Players.Where(p => p.Id != seeker.Id), p => Assert.Equal(-1, p.Lives));
        Assert.True(ViewBuilder.Build(sim.Engine, lucky.Id).You.Shielded);
    }

    [Fact]
    public void Only_the_host_sees_disputes_and_rule_reports()
    {
        var sim = new Sim(players: 4);
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        var hider = sim.Hiders.First(h => h.Id != sim.Room.HostId);
        sim.Catch(seeker, hider);
        sim.Confirm(hider, false);
        sim.Do(hider, PlayerAction.ReportRule, c => c.Text = "Mounted");
        var bystander = sim.Room.Players.First(p => p.Id != sim.Room.HostId && p.Id != seeker.Id && p.Id != hider.Id);
        var v = ViewBuilder.Build(sim.Engine, bystander.Id);
        Assert.Empty(v.Catches);
        Assert.Empty(v.RuleReports);
        var hv = ViewBuilder.Build(sim.Engine, sim.Room.HostId);
        Assert.Single(hv.RuleReports);
        Assert.Contains(hv.Catches, c => c.State == CatchState.Disputed);
    }
}

public class BotSimulationTests
{
    [Fact]
    public void A_full_kitty_chaos_tournament_runs_to_completion_with_bots()
    {
        var s = Presets.Create(Presets.KittyChaos);
        s.Timing.SeekingSeconds = 300;
        var sim = new Sim(s, players: 1, simulation: true);
        for (var i = 0; i < 7; i++) Assert.True(sim.HostDo(HostAction.AddBot).Ok);
        sim.ReadyAll();
        Assert.True(sim.HostDo(HostAction.StartMatch).Ok);
        var rng = new Random(5);
        for (var t = 0; t < 5 * 900 && sim.Room.Phase != GamePhase.Completed; t++)
        {
            sim.Advance(1);
            if (sim.Room.Phase == GamePhase.Seeking && t % 20 == 0)
            {
                var seeker = sim.Seekers.FirstOrDefault(p => p.Catches < 10);
                var hiders = sim.Hiders;
                if (seeker != null && hiders.Count > 0) sim.Catch(seeker, hiders[rng.Next(hiders.Count)]);
            }
            foreach (var c in sim.Room.Current?.Catches.Where(c => c.State == CatchState.Pending) ?? [])
            {
                var hider = sim.Room.Find(c.HiderId);
                if (hider is { IsBot: false }) sim.Engine.ApplyPlayer(hider.Id, new PlayerCommand { Action = PlayerAction.RespondCatch, TargetPlayerId = c.Id, Flag = true });
            }
        }
        Assert.Equal(GamePhase.Completed, sim.Room.Phase);
        Assert.Equal(5, sim.Room.History.Count);
        Assert.True(sim.Room.History.Sum(h => h.ChaosEventsFired) > 5);
        Assert.False(string.IsNullOrEmpty(sim.Room.ChampionId));
        var standings = Core.Scoring.Standings.Compute(sim.Room);
        Assert.Equal(1, standings[0].Rank);
    }
}
