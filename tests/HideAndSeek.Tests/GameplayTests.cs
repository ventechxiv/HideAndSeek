using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;

namespace HideAndSeek.Tests;

public class CatchTests
{
    [Fact]
    public void Classic_catching_everyone_makes_seekers_win()
    {
        var sim = new Sim(players: 4);
        sim.StartToSeeking();
        var seeker = sim.Seekers.Single();
        foreach (var hider in sim.Hiders.ToList()) sim.CatchAndConfirm(seeker, hider);
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        Assert.Equal("Seekers", sim.Room.LastRound!.Winner);
        Assert.Equal(3, seeker.Catches);
        var s = sim.Room.Settings.Scoring;
        Assert.True(seeker.Score >= 3 * s.Catch + s.RoundWin + s.SeekerWin);
        Assert.Contains(sim.Room.LastRound.Awards, a => a.Id == "master_mouser" && a.PlayerId == seeker.Id);
        Assert.Contains(sim.Room.LastRound.Awards, a => a.Id == "unlucky_kitty");
    }

    [Fact]
    public void Catch_rules_cooldown_immunity_duplicates_and_roles()
    {
        var s = Presets.Create(Presets.Competitive);
        s.Players.Lives = 2;
        var sim = new Sim(s, players: 5);
        sim.StartToSeeking();
        var (a, b) = (sim.Seekers[0], sim.Seekers[1]);
        var h = sim.Hiders[0];

        Assert.False(sim.Do(h, PlayerAction.RequestCatch, c => c.TargetPlayerId = a.Id).Ok); // hider can't catch
        Assert.False(sim.Catch(a, b).Ok); // can't catch a seeker
        Assert.True(sim.Catch(a, h).Ok);
        Assert.False(sim.Catch(b, h).Ok); // simultaneous: first request wins
        Assert.False(sim.Catch(a, sim.Hiders[1]).Ok); // seeker cooldown
        Assert.True(sim.Confirm(h).Ok);
        Assert.Equal(1, h.Lives);
        Assert.Equal(PlayerStatus.Active, h.Status);
        Assert.False(sim.Catch(b, h).Ok); // immune after losing a life
        sim.Advance(s.Catch.ImmunitySeconds + 1);
        Assert.True(sim.Catch(b, h).Ok);
        Assert.True(sim.Confirm(h).Ok);
        Assert.Equal(PlayerStatus.Spectating, h.Status);
    }

    [Fact]
    public void Disputed_catch_goes_to_host_who_can_reject()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        var hider = sim.Hiders[0];
        sim.Catch(seeker, hider);
        Assert.True(sim.Confirm(hider, accept: false).Ok);
        Assert.Equal(CatchState.Disputed, sim.LastCatch.State);
        Assert.True(sim.HostDo(HostAction.ResolveCatch, c => { c.Text = sim.LastCatch.Id; c.Flag = false; }).Ok);
        Assert.Equal(CatchState.Rejected, sim.LastCatch.State);
        Assert.Equal(PlayerStatus.Active, hider.Status);
        Assert.Equal(1, hider.Escapes);
    }

    [Fact]
    public void Unanswered_catch_becomes_disputed_and_host_upholds()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        sim.Catch(sim.Seekers[0], sim.Hiders[0]);
        var hider = sim.Room.Find(sim.LastCatch.HiderId)!;
        sim.Advance(sim.Room.Settings.Catch.ConfirmTimeoutSeconds + 1);
        Assert.Equal(CatchState.Disputed, sim.LastCatch.State);
        Assert.True(sim.HostDo(HostAction.ResolveCatch, c => { c.Text = sim.LastCatch.Id; c.Flag = true; }).Ok);
        Assert.NotEqual(PlayerStatus.Active, hider.Status);
    }

    [Fact]
    public void Wrong_player_cannot_confirm_someone_elses_catch()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        sim.Catch(sim.Seekers[0], sim.Hiders[0]);
        var other = sim.Hiders[1];
        Assert.False(sim.Confirm(other).Ok);
    }

    [Fact]
    public void Catch_by_identity_hash_and_distance_check()
    {
        var s = Presets.Create(Presets.Casual);
        s.Catch.MaxDistance = 10;
        s.Catch.RequireConfirmation = false;
        var sim = new Sim(s);
        foreach (var p in sim.Room.Players)
        {
            Assert.True(sim.Engine.SetIdentity(p.Id, Core.Engine.Ids.IdentityHash(sim.Room.IdentitySalt, p.Name, 21)).Ok);
            sim.Do(p, PlayerAction.SetPositionSharing, c => c.Flag = true);
        }
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        var hider = sim.Hiders[0];
        sim.Engine.ReportPosition(seeker.Id, Sim.At(0, 0));
        sim.Engine.ReportPosition(hider.Id, Sim.At(30, 0));
        var hash = Core.Engine.Ids.IdentityHash(sim.Room.IdentitySalt, hider.Name, 21);
        var far = sim.Do(seeker, PlayerAction.RequestCatch, c => c.TargetIdentity = hash);
        Assert.False(far.Ok);
        Assert.Contains("Too far", far.Error);

        sim.Advance(1.1);
        sim.Engine.ReportPosition(hider.Id, Sim.At(5, 0));
        sim.Engine.ReportPosition(seeker.Id, Sim.At(0, 0));
        Assert.True(sim.Do(seeker, PlayerAction.RequestCatch, c => c.TargetIdentity = hash).Ok);
        Assert.Equal(CatchState.Confirmed, sim.LastCatch.State); // auto-confirmed by distance
        Assert.False(sim.Do(seeker, PlayerAction.RequestCatch, c => c.TargetIdentity = new string('A', 64)).Ok);
    }
}

public class ModeTests
{
    private static MatchSettings ModeSettings(GameModeId mode)
    {
        var s = Presets.Create(Presets.Casual);
        s.Mode = mode;
        return s;
    }

    [Fact]
    public void Kitty_infection_converts_and_last_hider_wins()
    {
        var sim = new Sim(ModeSettings(GameModeId.KittyInfection), players: 4);
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        var hiders = sim.Hiders.ToList();
        sim.CatchAndConfirm(seeker, hiders[0]);
        Assert.Equal(PlayerRole.Seeker, hiders[0].Role);
        Assert.True(hiders[0].ConvertedAtMs > 0);
        sim.CatchAndConfirm(hiders[0], hiders[1]); // infected seeker catches
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        Assert.Equal(hiders[2].Name, sim.Room.LastRound!.Winner);
    }

    [Fact]
    public void Sardines_finds_are_secret_and_last_searcher_loses()
    {
        var sim = new Sim(ModeSettings(GameModeId.Sardines), players: 4);
        sim.StartToSeeking();
        var sardine = sim.Room.Players.Single(p => p.Role == PlayerRole.Hider);
        var searchers = sim.Room.Players.Where(p => p.Role == PlayerRole.Seeker).ToList();
        Assert.Equal(3, searchers.Count);

        sim.CatchAndConfirm(searchers[0], sardine);
        Assert.True(searchers[0].InSardineGroup);
        // The other searchers must not learn about it.
        var outsiderView = Core.Engine.ViewBuilder.Build(sim.Engine, searchers[1].Id);
        var finderAsSeen = outsiderView.Players.Single(p => p.Id == searchers[0].Id);
        Assert.Equal(PlayerRole.Seeker, finderAsSeen.Role);
        Assert.Equal(-1, outsiderView.HidersLeft);
        Assert.DoesNotContain(outsiderView.Activity, a => a.Text.Contains("found"));
        Assert.All(outsiderView.Standings, s => Assert.Equal(0, s.Catches));
        var finderView = Core.Engine.ViewBuilder.Build(sim.Engine, searchers[0].Id);
        Assert.True(finderView.You.InSardineGroup);

        // Finding a group member counts as finding the spot.
        sim.CatchAndConfirm(searchers[1], searchers[0]);
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        Assert.Contains(searchers[2].Name, sim.Room.LastRound!.Reason);
    }

    [Fact]
    public void Hide_in_plain_sight_wrong_guesses_cost_points_and_guesses()
    {
        var s = ModeSettings(GameModeId.HideInPlainSight);
        s.Catch.MaxGuesses = 2;
        var sim = new Sim(s, players: 4);
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        var notInMatch = new string('B', 64);
        Assert.True(sim.Do(seeker, PlayerAction.RequestCatch, c => c.TargetIdentity = notInMatch).Ok);
        Assert.Equal(-s.Catch.IncorrectGuessPenalty, seeker.Score);
        sim.Advance(s.Catch.SeekerCooldownSeconds + 1);
        Assert.True(sim.Do(seeker, PlayerAction.RequestCatch, c => c.TargetIdentity = notInMatch).Ok);
        sim.Advance(s.Catch.SeekerCooldownSeconds + 1);
        var none = sim.Catch(seeker, sim.Hiders[0]);
        Assert.False(none.Ok);
        Assert.Contains("no guesses", none.Error);
    }

    [Fact]
    public void Caught_hiders_can_become_seekers_in_classic()
    {
        var s = ModeSettings(GameModeId.Classic);
        s.Players.WhenCaught = CaughtOutcome.BecomeSeeker;
        var sim = new Sim(s);
        sim.StartToSeeking();
        var h = sim.Hiders[0];
        sim.CatchAndConfirm(sim.Seekers[0], h);
        Assert.Equal(PlayerRole.Seeker, h.Role);
        Assert.Equal(PlayerStatus.Active, h.Status);
    }

    [Fact]
    public void Round_ends_when_all_seekers_leave()
    {
        var sim = new Sim();
        sim.StartToSeeking();
        var seeker = sim.Seekers[0];
        if (seeker.Id == sim.Room.HostId) sim.HostDo(HostAction.TransferHost, c => c.TargetPlayerId = sim.Hiders[0].Id);
        sim.Engine.RemovePlayer(seeker.Id, "left");
        Assert.Equal(GamePhase.RoundResults, sim.Room.Phase);
        Assert.Equal("Hiders", sim.Room.LastRound!.Winner);
    }

    [Fact]
    public void Seeker_rotation_spreads_the_seeker_role()
    {
        var s = Presets.Create(Presets.Casual);
        s.Players.Assignment = SeekerSelection.Rotate;
        s.Timing.Rounds = 4;
        var sim = new Sim(s, players: 4);
        sim.StartToSeeking();
        var seekers = new HashSet<string> { sim.Seekers[0].Id };
        for (var i = 0; i < 3; i++)
        {
            Assert.True(sim.HostDo(HostAction.EndRound).Ok);
            sim.HostDo(HostAction.NextRound); // results → break
            sim.HostDo(HostAction.NextRound); // break → next round
            seekers.Add(sim.Room.Players.Single(p => p.Role == PlayerRole.Seeker).Id);
            sim.HostDo(HostAction.NextRound); // skip preparation
            sim.HostDo(HostAction.NextRound); // skip hiding
            Assert.Equal(GamePhase.Seeking, sim.Room.Phase);
        }
        Assert.Equal(4, seekers.Count);
    }

    [Fact]
    public void Manual_assignment_honours_host_picks()
    {
        var s = Presets.Create(Presets.Casual);
        s.Players.Assignment = SeekerSelection.Manual;
        var sim = new Sim(s);
        var pick = sim.P["Player3"];
        Assert.True(sim.HostDo(HostAction.AssignRole, c => { c.TargetPlayerId = pick.Id; c.Role = PlayerRole.Seeker; }).Ok);
        sim.StartToSeeking();
        Assert.Equal(PlayerRole.Seeker, pick.Role);
    }
}
