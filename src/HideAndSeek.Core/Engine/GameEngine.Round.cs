using HideAndSeek.Core.Model;
using HideAndSeek.Core.Modes;
using HideAndSeek.Core.Scoring;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

public sealed partial class GameEngine
{
    private const int TournamentResultsSeconds = 60;
    private const int MinPreparationSeconds = 3;

    private EngineResult StartMatch()
    {
        if (Room.Phase is GamePhase.Completed or GamePhase.Cancelled) ResetToLobby();
        if (Room.Phase != GamePhase.Lobby) return EngineResult.Fail("A match is already running.");
        var players = Room.Participants.ToList();
        if (players.Count < 2) return EngineResult.Fail("At least two players are needed.");

        foreach (var p in Room.Players)
        {
            p.Score = 0;
            p.TotalCatches = 0;
            p.RoundWins = 0;
            p.TotalSurvivalMs = 0;
        }
        Room.Round = 0;
        Room.History.Clear();
        Room.LastRound = null;
        Room.Reports.Clear();
        Room.MatchRecorded = false;
        Room.ChampionId = "";
        Room.ModeRotationIndex = 0;
        foreach (var prize in Room.Settings.Tournament.Prizes) prize.Delivered = false;
        Log("The match is starting.");

        if (players.All(p => p.Ready)) BeginRound();
        else
        {
            Transition(GamePhase.ReadyCheck, Room.Settings.Timing.ReadyCheckSeconds);
            Notify(Audience.Everyone, "Ready check! Press Ready to join the match.", NoticeKind.Info, sound: "ready");
        }
        return EngineResult.Success;
    }

    private GameModeId NextMode()
    {
        var t = Room.Settings.Tournament;
        if (t.ModeRotation.Count == 0) return Room.Settings.Mode;
        if (t.RandomizeModes) return rng.Pick(t.ModeRotation);
        var mode = t.ModeRotation[Room.ModeRotationIndex % t.ModeRotation.Count];
        Room.ModeRotationIndex++;
        return mode;
    }

    private void BeginRound(bool restart = false)
    {
        var players = Room.Participants.ToList();
        if (players.Count < 2)
        {
            Room.Phase = GamePhase.Lobby;
            ResetToLobby();
            Notify(Audience.Everyone, "Not enough players to continue. Back to the lobby.", NoticeKind.Warning);
            Changed();
            return;
        }

        if (!restart) Room.Round++;
        var mode = restart && Room.Current != null ? Room.Current.Mode : NextMode();
        Room.Current = new RoundState { Number = Room.Round, Mode = mode };
        Positions.Clear();
        foreach (var p in Room.Players) ResetRoundCounters(p);

        Transition(GamePhase.RoleAssignment, 0);
        var ctx = Ctx();
        var gameMode = GameModes.Get(mode);
        gameMode.AssignRoles(ctx, players);
        foreach (var p in Room.Players.Where(p => p.Observer))
        {
            p.Role = PlayerRole.Spectator;
            p.Status = PlayerStatus.Spectating;
        }
        foreach (var seeker in players.Where(p => p.Role == PlayerRole.Seeker))
            Room.SeekerTurns[seeker.Id] = Room.SeekerTurns.GetValueOrDefault(seeker.Id) + (mode == GameModeId.Sardines ? 0 : 1);
        Room.Current.InitialHiders = players.Count(p => p.Role == PlayerRole.Hider);

        Log($"Round {Room.Round} — {gameMode.Name}.");
        foreach (var p in players)
            Notify(Audience.Player, p.Role == PlayerRole.Seeker ? "You are a SEEKER. Wait while the hiders hide." : "You are a HIDER. Find a spot!", NoticeKind.Info, p.Id, "role");

        Transition(GamePhase.Preparation, Math.Max(MinPreparationSeconds, Room.Settings.Timing.PreparationSeconds));
    }

    private static void ResetRoundCounters(PlayerState p)
    {
        p.RoundPoints = 0;
        p.Catches = 0;
        p.FastestCatchMs = 0;
        p.ChallengesCompleted = 0;
        p.ChaosBenefits = 0;
        p.Escapes = 0;
        p.WasCaughtThisRound = false;
        p.CaughtAtMs = 0;
        p.ConvertedAtMs = 0;
        p.InSardineGroup = false;
        p.Shield = false;
        p.TempLives = 0;
        p.GuessesUsed = 0;
        p.ImmuneUntilMs = 0;
        p.CatchCooldownUntilMs = 0;
        p.HintReadyAtMs = 0;
        p.ZoneHintReadyAtMs = 0;
        p.ClueReadyAtMs = 0;
        p.ClueRequestReadyAtMs = 0;
        p.CluesRequested = false;
    }

    /// <summary>Advances timers. Call about once per second. Returns true when anything changed.</summary>
    public bool Tick()
    {
        var before = Room.Version;
        try
        {
            TickHostMigration();
            if (Room.Phase != GamePhase.Paused)
            {
                TickPhaseTimer();
                if (PhaseMachine.IsHunting(Room.Phase))
                {
                    TickCatches();
                    TickChaos();
                    TickTimedClues();
                }
                if (SimulationEnabled) TickBots();
            }
        }
        catch (InvalidTransitionException)
        {
            // A transition raced with a host command; the next tick re-evaluates.
        }
        return Room.Version != before;
    }

    private void TickHostMigration()
    {
        if (Room.HostDisconnectedAtMs > 0 && Now - Room.HostDisconnectedAtMs >= HostMigrationAfterMs)
        {
            var host = Room.Find(Room.HostId);
            if (host == null || !host.Connected)
            {
                var candidate = Room.Players.Where(p => !p.IsBot && p.Connected && p.Id != Room.HostId).OrderBy(p => p.JoinOrder).FirstOrDefault();
                if (candidate != null)
                {
                    TransferHost(candidate);
                    Log($"Host migrated to {candidate.Name} after the previous host disconnected.");
                }
                else Room.HostDisconnectedAtMs = Now; // try again later
                Changed();
            }
            else Room.HostDisconnectedAtMs = 0;
        }
    }

    private void TickPhaseTimer()
    {
        if (Room.PhaseEndsAtMs == 0 || Now < Room.PhaseEndsAtMs) return;
        var t = Room.Settings.Timing;
        switch (Room.Phase)
        {
            case GamePhase.ReadyCheck:
                var ready = Room.Participants.Where(p => p.Ready).ToList();
                if (ready.Count >= 2)
                {
                    foreach (var p in Room.Participants.Where(p => !p.Ready).ToList())
                    {
                        p.Observer = true;
                        Notify(Audience.Player, "You weren't ready, so you're watching this match.", NoticeKind.Warning, p.Id);
                    }
                    BeginRound();
                }
                else
                {
                    Transition(GamePhase.Lobby, 0);
                    Notify(Audience.Everyone, "Not enough players readied up.", NoticeKind.Warning);
                }
                break;
            case GamePhase.Preparation:
                Room.Current!.HidingStartedAtMs = Now;
                Transition(GamePhase.Hiding, t.HidingSeconds);
                Notify(Audience.Hiders, "Hide now!", NoticeKind.Info, sound: "hide");
                Notify(Audience.Seekers, "Hiders are hiding. No peeking!", NoticeKind.Info, sound: "hide");
                break;
            case GamePhase.Hiding:
                StartSeeking();
                break;
            case GamePhase.Seeking:
            case GamePhase.SuddenDeath:
                EndRound(Mode.OnTimeUp(Ctx()));
                break;
            case GamePhase.RoundResults:
                AfterResults();
                break;
            case GamePhase.Intermission:
                BeginRound();
                break;
            case GamePhase.TournamentResults:
                CompleteMatch();
                break;
        }
    }

    private void StartSeeking()
    {
        var round = Room.Current!;
        round.SeekingStartedAtMs = Now;
        Transition(GamePhase.Seeking, Room.Settings.Timing.SeekingSeconds);
        ScheduleNextChaos();
        var interval = Room.Settings.Hints.TimedClueIntervalSeconds;
        round.NextTimedClueAtMs = interval > 0 ? Now + interval * 1000L : 0;
        Log("Seeking phase started.");
        Notify(Audience.Everyone, "Ready or not, here they come!", NoticeKind.Info, sound: "seek");
    }

    private void AfterResults()
    {
        if (Room.Round < Room.Settings.Timing.Rounds)
        {
            if (Room.Settings.Timing.IntermissionSeconds > 0) Transition(GamePhase.Intermission, Room.Settings.Timing.IntermissionSeconds);
            else BeginRound();
        }
        else if (Room.Settings.Timing.Rounds > 1)
        {
            DecideChampion();
            Transition(GamePhase.TournamentResults, TournamentResultsSeconds);
        }
        else CompleteMatch();
    }

    private void CompleteMatch()
    {
        if (string.IsNullOrEmpty(Room.ChampionId)) DecideChampion();
        Transition(GamePhase.Completed, 0);
        var champ = Room.Find(Room.ChampionId);
        if (champ != null)
        {
            Log($"{champ.Name} wins the match!");
            Notify(Audience.Everyone, $"{champ.Name} wins the match!", NoticeKind.Success, sound: "win");
        }
        MatchCompleted?.Invoke(this);
    }

    private void DecideChampion()
    {
        Room.ChampionId = Standings.Compute(Room).FirstOrDefault()?.PlayerId ?? "";
    }

    private EngineResult Pause()
    {
        if (!PhaseMachine.CanPause(Room.Phase)) return EngineResult.Fail("Nothing to pause right now.");
        Room.PausedPhase = Room.Phase;
        Room.PausedRemainingMs = Room.PhaseEndsAtMs > 0 ? Math.Max(0, Room.PhaseEndsAtMs - Now) : 0;
        var round = Room.Current;
        if (round != null) round.NextChaosAtMs = Math.Max(0, round.NextChaosAtMs - Now); // store as remaining
        Transition(GamePhase.Paused, 0);
        Log("The host paused the game.");
        Notify(Audience.Everyone, "Game paused by the host.", NoticeKind.Warning);
        return EngineResult.Success;
    }

    private EngineResult Resume()
    {
        if (Room.Phase != GamePhase.Paused) return EngineResult.Fail("The game is not paused.");
        var pausedFor = Now - Room.PhaseStartedAtMs;
        var resumeTo = Room.PausedPhase;
        Transition(resumeTo, 0);
        Room.PhaseEndsAtMs = Room.PausedRemainingMs > 0 ? Now + Room.PausedRemainingMs : 0;
        var round = Room.Current;
        if (round != null)
        {
            round.NextChaosAtMs = Now + round.NextChaosAtMs;
            foreach (var c in round.Chaos.Where(c => !c.Resolved)) c.EndsAtMs += pausedFor;
            foreach (var c in round.Catches.Where(c => c.State == CatchState.Pending)) c.ExpiresAtMs += pausedFor;
            if (round.NextTimedClueAtMs > 0) round.NextTimedClueAtMs += pausedFor;
            if (round.SeekingStartedAtMs > 0) round.SeekingStartedAtMs += pausedFor;
            if (round.BlindHunterUntilMs > 0) round.BlindHunterUntilMs += pausedFor;
            if (round.HotPursuitUntilMs > 0) round.HotPursuitUntilMs += pausedFor;
            foreach (var p in Room.Players.Where(p => p.CaughtAtMs == 0 && p.ImmuneUntilMs > 0)) p.ImmuneUntilMs += pausedFor;
        }
        Log("The host resumed the game.");
        Notify(Audience.Everyone, "Game resumed.", NoticeKind.Info);
        return EngineResult.Success;
    }

    private EngineResult RestartRound()
    {
        var phase = Room.Phase == GamePhase.Paused ? Room.PausedPhase : Room.Phase;
        if (!PhaseMachine.IsRoundActive(phase)) return EngineResult.Fail("Restart is available while a round is running.");
        foreach (var p in Room.Players)
        {
            p.Score -= p.RoundPoints;
            if (Room.Current?.Mode != GameModeId.Sardines) p.TotalCatches -= p.Catches;
        }
        if (Room.Phase == GamePhase.Paused) Room.Phase = phase; // leave pause through the restart path
        Log($"The host restarted round {Room.Round}.");
        BeginRound(restart: true);
        return EngineResult.Success;
    }

    private EngineResult CancelMatch()
    {
        if (PhaseMachine.IsFinal(Room.Phase) || Room.Phase == GamePhase.Lobby) return EngineResult.Fail("No match to cancel.");
        if (!PhaseMachine.CanTransition(Room.Phase, GamePhase.Cancelled)) return EngineResult.Fail("Return to the lobby instead.");
        Transition(GamePhase.Cancelled, 0);
        Positions.Clear();
        Log("The host cancelled the match.");
        Notify(Audience.Everyone, "The host cancelled the match.", NoticeKind.Warning);
        return EngineResult.Success;
    }

    private EngineResult ReturnToLobby()
    {
        if (Room.Phase is not (GamePhase.Completed or GamePhase.Cancelled or GamePhase.TournamentResults))
            return EngineResult.Fail("Finish or cancel the match first.");
        if (Room.Phase == GamePhase.TournamentResults) CompleteMatch();
        ResetToLobby();
        Transition(GamePhase.Lobby, 0);
        return EngineResult.Success;
    }

    private void ResetToLobby()
    {
        foreach (var p in Room.Players)
        {
            p.Ready = false;
            p.Role = PlayerRole.Unassigned;
            p.Status = PlayerStatus.Active;
            p.Lives = 0;
            ResetRoundCounters(p);
        }
        Room.Current = null;
        Positions.Clear();
    }

    /// <summary>Host "skip": ends the current countdown now.</summary>
    private EngineResult Skip()
    {
        switch (Room.Phase)
        {
            case GamePhase.ReadyCheck:
            case GamePhase.Preparation:
            case GamePhase.Hiding:
            case GamePhase.RoundResults:
            case GamePhase.Intermission:
            case GamePhase.TournamentResults:
                Room.PhaseEndsAtMs = Now;
                TickPhaseTimer();
                return EngineResult.Success;
            default:
                return EngineResult.Fail("Nothing to skip right now.");
        }
    }

    private EngineResult HostEndRound()
    {
        if (!PhaseMachine.IsHunting(Room.Phase)) return EngineResult.Fail("End round is available while seeking.");
        var outcome = Mode.OnTimeUp(Ctx());
        EndRound(outcome with { Reason = "Ended by the host. " + outcome.Reason });
        return EngineResult.Success;
    }

    /// <summary>Checks whether the mode says the round is over (after catches, conversions, players leaving).</summary>
    private void CheckRoundEnd(bool allSeekersGoneMessage = false)
    {
        if (!PhaseMachine.IsHunting(Room.Phase) || Room.Current == null) return;
        var ctx = Ctx();
        var outcome = Mode.Evaluate(ctx);
        if (outcome == null && ctx.ActiveSeekers.Count == 0 && Room.Current.Mode != GameModeId.Sardines)
        {
            outcome = new RoundOutcome(WinningSide.Hiders, ctx.ActiveHiders.Select(p => p.Id).ToList(), "Hiders",
                allSeekersGoneMessage ? "All seekers left the match." : "No seekers remain.");
        }
        if (outcome != null) EndRound(outcome);
    }

    private void EndRound(RoundOutcome outcome)
    {
        var round = Room.Current!;
        round.EndedAtMs = Now;
        var ctx = Ctx();
        var sc = Room.Settings.Scoring;

        foreach (var c in round.Catches.Where(c => c.State is CatchState.Pending or CatchState.Disputed))
        {
            c.State = CatchState.Cancelled;
            c.ResolvedAtMs = Now;
        }
        ResolveAllChaos();

        var seekStart = round.SeekingStartedAtMs > 0 ? round.SeekingStartedAtMs : Now;
        var inPlay = ctx.InPlay.ToList();
        if (round.Mode == GameModeId.Sardines)
            foreach (var p in inPlay) p.TotalCatches += p.Catches;
        var survival = new Dictionary<string, long>();
        foreach (var p in inPlay.Where(p => p.StartRole == PlayerRole.Hider))
        {
            var end = p.CaughtAtMs > 0 ? p.CaughtAtMs : p.ConvertedAtMs > 0 ? p.ConvertedAtMs : Now;
            var ms = Math.Max(0, end - seekStart);
            survival[p.Id] = ms;
            p.TotalSurvivalMs += ms;
            if (sc.SurvivalPerMinute > 0) AddPoints(p, (int)(ms / 60_000) * sc.SurvivalPerMinute);
        }

        var winners = outcome.WinnerIds.ToHashSet();
        foreach (var p in inPlay.Where(p => winners.Contains(p.Id)))
        {
            p.RoundWins++;
            AddPoints(p, sc.RoundWin);
            if (outcome.Side == WinningSide.Seekers) AddPoints(p, sc.SeekerWin);
            if (outcome.Side is WinningSide.Hiders or WinningSide.Individual && p.StartRole == PlayerRole.Hider) AddPoints(p, sc.HiderWin);
        }
        var remainingHiders = ctx.ActiveHiders;
        var finalHider = remainingHiders.Count == 1 && round.InitialHiders > 1 && round.Mode != GameModeId.Sardines ? remainingHiders[0] : null;
        if (finalHider != null) AddPoints(finalHider, sc.FinalHider);

        foreach (var kv in Positions.LongestStillMs) round.LongestStillMs[kv.Key] = kv.Value;
        Positions.Clear();

        var summary = new RoundSummaryView
        {
            Round = round.Number,
            Mode = round.Mode,
            Winner = outcome.Winner,
            Reason = outcome.Reason,
            DurationMs = Now - seekStart,
            ChaosEventsFired = round.Chaos.Count(c => !c.Fake),
            ChaosChallengesCompleted = round.ChaosChallengesCompleted,
            Results = inPlay.Select(p => new PlayerRoundResult
            {
                PlayerId = p.Id,
                Name = p.Name,
                StartRole = p.StartRole,
                EndRole = p.Role,
                Won = winners.Contains(p.Id),
                SurvivalMs = survival.GetValueOrDefault(p.Id),
                Catches = p.Catches,
                FastestCatchMs = p.FastestCatchMs,
                Points = p.RoundPoints,
                ChallengesCompleted = p.ChallengesCompleted,
                WasCaught = p.WasCaughtThisRound,
            }).OrderByDescending(r => r.Points).ThenBy(r => r.Name).ToList(),
        };
        summary.Awards = AwardCalculator.ForRound(Room, round, summary, Room.Settings.Awards);
        Room.LastRound = summary;
        Room.History.Add(summary);

        Transition(GamePhase.RoundResults, Room.Settings.Timing.RoundResultsSeconds);
        Log($"Round {round.Number} over — {outcome.Winner} win. {outcome.Reason}");
        Notify(Audience.Everyone, $"Round over: {outcome.Winner} win! {outcome.Reason}", NoticeKind.Success, sound: "win");
        RoundCompleted?.Invoke(this, summary);
    }
}
