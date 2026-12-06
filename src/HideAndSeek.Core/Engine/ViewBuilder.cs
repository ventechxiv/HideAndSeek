using HideAndSeek.Core.Chaos;
using HideAndSeek.Core.Model;
using HideAndSeek.Core.Modes;
using HideAndSeek.Core.Rules;
using HideAndSeek.Core.Scoring;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

/// <summary>
/// Builds the view one player may see. This is the only place room state turns into network data,
/// so every information rule lives here: no positions, no other players' clues for non-seekers,
/// no Sardines discoveries, no secret chaos targets, host-only disputes and reports.
/// </summary>
public static class ViewBuilder
{
    private const int ActivityInView = 30;
    private const int CluesInView = 20;

    public static RoomView Build(GameEngine engine, string viewerId)
    {
        var room = engine.Room;
        var now = engine.NowMs;
        var me = room.Find(viewerId) ?? throw new InvalidOperationException("Viewer is not in the room.");
        var isHost = room.HostId == viewerId;
        var round = room.Current;
        var mode = engine.CurrentMode;
        var ctx = engine.Ctx();
        var sardines = round?.Mode == GameModeId.Sardines;
        var iAmSeeker = me.Role == PlayerRole.Seeker && me.Status == PlayerStatus.Active && !(sardines && me.InSardineGroup);
        var iAmHider = me.Role == PlayerRole.Hider && me.Status == PlayerStatus.Active || sardines && me.InSardineGroup;
        var inRound = round != null && room.Phase is not (GamePhase.Lobby or GamePhase.Completed or GamePhase.Cancelled);

        var view = new RoomView
        {
            Version = room.Version,
            ServerTimeMs = now,
            RoomCode = room.Code,
            HostId = room.HostId,
            YouId = me.Id,
            IsHost = isHost,
            Locked = room.Locked,
            Phase = room.Phase,
            PausedPhase = room.PausedPhase,
            PhaseStartedAtMs = room.PhaseStartedAtMs,
            PhaseEndsAtMs = room.PhaseEndsAtMs,
            PausedRemainingMs = room.PausedRemainingMs,
            Round = room.Round,
            TotalRounds = room.Settings.Timing.Rounds,
            Mode = round?.Mode ?? room.Settings.Mode,
            Settings = room.Settings,
            Ruleset = Presets.Classify(room.Settings),
            SimulationEnabled = engine.SimulationEnabled,
            LastRound = room.LastRound,
            Standings = Standings.Compute(room),
        };

        foreach (var p in room.Players.OrderBy(p => p.JoinOrder))
        {
            var role = p.Role;
            var status = p.Status;
            if (sardines && inRound && p.InSardineGroup && p.Id != round!.SardineId && !(me.InSardineGroup || p.Id == me.Id))
            {
                // Finds are secret: a sardine who found the spot still looks like a searcher to others.
                role = PlayerRole.Seeker;
                status = PlayerStatus.Active;
            }
            view.Players.Add(new PlayerView
            {
                Id = p.Id,
                Name = p.Name,
                IsHost = p.Id == room.HostId,
                IsBot = p.IsBot,
                Ready = p.Ready,
                Connected = p.Connected,
                Role = role,
                Status = status,
                Score = p.Score,
                Lives = p.Id == me.Id || isHost ? p.Lives : -1,
                SharesPosition = p.SharesPosition,
                Watching = p.Observer,
            });
        }

        if (inRound)
        {
            if (sardines)
            {
                view.HidersLeft = -1;
                view.SeekerCount = -1;
            }
            else
            {
                view.HidersLeft = ctx.ActiveHiders.Count;
                view.SeekerCount = ctx.ActiveSeekers.Count;
            }
        }

        // ── Self ──
        var self = view.You;
        self.Role = me.Role;
        self.Status = me.Status;
        self.Lives = me.Lives + me.TempLives;
        self.Score = me.Score;
        self.Shielded = me.Shield;
        self.ImmuneUntilMs = me.ImmuneUntilMs;
        self.CatchCooldownUntilMs = me.CatchCooldownUntilMs;
        self.CluesRequested = me.CluesRequested && iAmHider;
        self.InSardineGroup = sardines && me.InSardineGroup;
        if (self.InSardineGroup) self.SardineGroup = room.Players.Where(p => p.InSardineGroup).Select(p => p.Name).ToList();
        self.Objective = inRound ? mode.Objective(ctx, me) : "";
        var h = room.Settings.Hints;
        self.CanRequestHint = inRound && iAmSeeker && PhaseMachine.IsHunting(room.Phase) && !engine.HintsBlocked &&
                              h.Level != HintLevel.Manual && h.LocationHints;
        self.HintReadyAtMs = me.HintReadyAtMs;
        self.GuessesLeft = mode.HasGuessLimit(room.Settings) && me.Role == PlayerRole.Seeker
            ? Math.Max(0, room.Settings.Catch.MaxGuesses - me.GuessesUsed)
            : -1;

        if (round != null && inRound)
        {
            // ── Chaos ──
            foreach (var c in round.Chaos.Where(c => !c.Resolved || now - c.EndsAtMs < 5_000))
            {
                var def = ChaosCatalog.Find(c.EventId);
                if (def == null) continue;
                var affectsMe = c.Affected.Contains(me.Id);
                var names = c.Affected.Select(id => room.Find(id)?.Name).Where(n => n != null).ToList();
                string affected;
                if (def.AlwaysEveryone)
                    affected = def.AffectedRole switch { PlayerRole.Hider => "All hiders", PlayerRole.Seeker => "All seekers", _ => "Everyone" };
                else if (def.SecretTargets && !affectsMe && !isHost)
                    affected = names.Count == 1 ? "A hider" : $"{names.Count} hiders";
                else
                    affected = string.Join(", ", names!);
                if (sardines && !isHost && !affectsMe && !def.AlwaysEveryone) affected = "Someone";

                var themed = room.Settings.Awards.ThemedNames;
                view.ActiveChaos.Add(new ChaosView
                {
                    InstanceId = c.InstanceId,
                    EventId = c.EventId,
                    Name = themed ? def.Name : def.NeutralName,
                    Description = c.Fake ? c.Detail
                        : c.EventId == "meow_for_mercy" && (affectsMe || isHost) ? $"Perform {c.Detail} before the timer expires."
                        : c.EventId == "dinner_time" ? $"Travel to {c.Detail} before the timer ends."
                        : def.Description,
                    AffectedText = affected,
                    AffectsYou = affectsMe,
                    NeedsYourConfirmation = affectsMe && def.Challenge == ChallengeKind.SelfConfirm && !c.Completed.Contains(me.Id) && !c.Resolved,
                    YouCompleted = c.Completed.Contains(me.Id),
                    StartedAtMs = c.StartedAtMs,
                    EndsAtMs = c.EndsAtMs,
                    Reward = def.Reward,
                    Penalty = def.Penalty,
                    SoundId = "chaos",
                });
            }

            // ── Catches: your own, against you, or all open ones for the host ──
            foreach (var c in round.Catches.Where(c => c.State is CatchState.Pending or CatchState.Disputed || now - c.ResolvedAtMs < 15_000))
            {
                var relevant = c.SeekerId == me.Id || c.HiderId == me.Id || isHost && c.State is CatchState.Pending or CatchState.Disputed;
                if (!relevant) continue;
                view.Catches.Add(new CatchView
                {
                    Id = c.Id,
                    SeekerId = c.SeekerId,
                    SeekerName = room.Find(c.SeekerId)?.Name ?? "?",
                    HiderId = c.HiderId,
                    HiderName = room.Find(c.HiderId)?.Name ?? "?",
                    State = c.State,
                    CreatedAtMs = c.CreatedAtMs,
                    ExpiresAtMs = c.ExpiresAtMs,
                    DistanceOk = c.DistanceOk,
                    Note = c.Note,
                });
            }

            // ── Clues: seekers only (never spectators), hiders see their own ──
            foreach (var clue in round.Clues.TakeLast(CluesInView))
            {
                if (iAmSeeker || clue.FromId == me.Id)
                {
                    view.Clues.Add(new ClueView
                    {
                        AtMs = clue.AtMs,
                        // Never name the sender: a name tells seekers exactly whom to look for.
                        From = clue.FromId == me.Id ? "you" : "a hider",
                        Text = clue.Text,
                        Kind = clue.Kind,
                    });
                }
            }

            if (iAmSeeker && round.Hints.TryGetValue(me.Id, out var hint)) view.LastHint = hint;
        }

        // ── Activity log ──
        foreach (var a in room.Activity.TakeLast(ActivityInView * 2))
        {
            var visible = a.Visibility switch
            {
                ActivityVisibility.Public => true,
                ActivityVisibility.Host => isHost,
                ActivityVisibility.Seekers => iAmSeeker || isHost,
                ActivityVisibility.Hiders => iAmHider,
                ActivityVisibility.Player => a.PlayerIds.Contains(me.Id),
                _ => false,
            };
            if (visible) view.Activity.Add(new ActivityView { AtMs = a.AtMs, Text = a.Text });
        }
        if (view.Activity.Count > ActivityInView) view.Activity.RemoveRange(0, view.Activity.Count - ActivityInView);

        if (isHost)
        {
            foreach (var r in room.Reports.TakeLast(20))
                view.RuleReports.Add(new RuleReportView { AtMs = r.AtMs, PlayerId = r.PlayerId, PlayerName = room.Find(r.PlayerId)?.Name ?? "?", Rule = r.Rule });
        }

        if (room.Phase is GamePhase.TournamentResults or GamePhase.Completed && view.LastRound != null)
        {
            var champion = AwardCalculator.Champion(room);
            if (champion != null && view.LastRound.Awards.All(a => a.Id != "golden_kitty"))
            {
                view.LastRound = CloneWithChampion(view.LastRound, champion);
            }
        }
        return view;
    }

    private static RoundSummaryView CloneWithChampion(RoundSummaryView r, AwardView champion) => new()
    {
        Round = r.Round,
        Mode = r.Mode,
        Winner = r.Winner,
        Reason = r.Reason,
        DurationMs = r.DurationMs,
        Results = r.Results,
        Awards = r.Awards.Append(champion).ToList(),
        ChaosEventsFired = r.ChaosEventsFired,
        ChaosChallengesCompleted = r.ChaosChallengesCompleted,
    };
}
