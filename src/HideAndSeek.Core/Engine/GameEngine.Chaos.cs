using HideAndSeek.Core.Chaos;
using HideAndSeek.Core.Model;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

public sealed partial class GameEngine
{
    public bool ChaosActiveForRound =>
        Room.Current != null && (Room.Settings.Chaos.Enabled || Modes.GameModes.Get(Room.Current.Mode).ChaosAlwaysOn);

    private void ScheduleNextChaos()
    {
        var round = Room.Current!;
        var c = Room.Settings.Chaos;
        round.NextChaosAtMs = Now + rng.Next(c.MinIntervalSeconds, c.MaxIntervalSeconds) * 1000L;
    }

    private void TickChaos()
    {
        var round = Room.Current!;
        foreach (var instance in round.Chaos.Where(c => !c.Resolved && Now >= c.EndsAtMs).ToList())
        {
            ResolveChaos(instance);
            Changed();
        }
        if (!ChaosActiveForRound || Now < round.NextChaosAtMs) return;
        ScheduleNextChaos();
        var eligible = EligibleEvents(ignoreTimers: false);
        if (eligible.Count == 0) return;
        var total = eligible.Sum(e => e.weight);
        var roll = rng.Next(total);
        foreach (var (def, weight) in eligible)
        {
            if (roll < weight)
            {
                Fire(def);
                Changed();
                return;
            }
            roll -= weight;
        }
    }

    /// <summary>Why an event cannot fire right now, or null if it can.</summary>
    public string? WhyNot(ChaosEventDefinition def, bool ignoreTimers)
    {
        var round = Room.Current;
        if (round == null || !PhaseMachine.IsHunting(Room.Phase)) return "Chaos events happen while seeking.";
        var s = Room.Settings;
        if (!def.Modes.Contains(round.Mode)) return "Not compatible with this game mode.";
        var ctx = Ctx();
        if (ctx.InPlay.Count() < def.MinPlayers) return $"Needs at least {def.MinPlayers} players.";
        var active = round.Chaos.Where(c => !c.Resolved).ToList();
        if (active.Any(c => c.EventId == def.Id)) return "Already active.";
        var conflict = active.FirstOrDefault(c => def.ConflictsWith.Contains(c.EventId) || (ChaosCatalog.Find(c.EventId)?.ConflictsWith.Contains(def.Id) ?? false));
        if (conflict != null) return $"Conflicts with {ChaosCatalog.Find(conflict.EventId)?.Name}.";
        if (active.Count(c => !c.Fake) >= s.Chaos.MaxSimultaneous && def.Effect != ChaosEffect.FalseAlarm) return "Too many events are active.";
        if (!ignoreTimers)
        {
            if (round.ChaosCooldownUntil.TryGetValue(def.Id, out var until) && Now < until) return "On cooldown.";
            if (!s.Chaos.AllowRepeats && round.ChaosFired.Contains(def.Id)) return "Already happened this round.";
        }

        var hiders = ctx.ActiveHiders;
        var cond = def.Conditions;
        if (cond.HasFlag(ChaosCondition.RequiresCheckpoint) && s.Area.Checkpoints.Count == 0) return "No checkpoint is configured.";
        if (cond.HasFlag(ChaosCondition.RequiresTwoHiders) && hiders.Count < 2) return "Needs at least two hiders left.";
        if (cond.HasFlag(ChaosCondition.RequiresCaughtHider) && !ctx.InPlay.Any(p => p.StartRole == PlayerRole.Hider && p.WasCaughtThisRound && p.Status != PlayerStatus.Active))
            return "No caught hider to bring back.";
        if (cond.HasFlag(ChaosCondition.RequiresRevivalMode) && !Mode.SupportsRevival) return "This mode does not allow revivals.";
        if (cond.HasFlag(ChaosCondition.RequiresLocationHints) && (!s.Hints.LocationHints || s.Hints.Level == HintLevel.Manual)) return "Location hints are off.";
        if (cond.HasFlag(ChaosCondition.RequiresFewHiders) && (hiders.Count == 0 || hiders.Count > s.Chaos.SuddenDeathHiderThreshold || round.SuddenDeath || round.InitialHiders <= s.Chaos.SuddenDeathHiderThreshold))
            return $"Needs {s.Chaos.SuddenDeathHiderThreshold} or fewer hiders left (and more at the start).";
        if (cond.HasFlag(ChaosCondition.RequiresRelocationMode) && !Mode.AllowsRelocation(s) && round.Mode != GameModeId.KittyChaos) return "Hiders may not relocate in this match.";
        if (def.AffectedRole == PlayerRole.Hider && hiders.Count == 0) return "No hiders left.";
        if (def.AffectedRole == PlayerRole.Seeker && ctx.ActiveSeekers.Count == 0) return "No seekers.";
        return null;
    }

    private int WeightOf(ChaosEventDefinition def)
    {
        var o = Room.Settings.Chaos.Events.GetValueOrDefault(def.Id);
        if (o is { Enabled: false }) return 0;
        return o?.Weight ?? def.Weight;
    }

    public List<(ChaosEventDefinition def, int weight)> EligibleEvents(bool ignoreTimers) =>
        ChaosCatalog.All.Select(d => (d, WeightOf(d))).Where(x => x.Item2 > 0 && WhyNot(x.d, ignoreTimers) == null).ToList();

    private EngineResult TriggerChaosByHost(string eventId)
    {
        var def = ChaosCatalog.Find(eventId);
        if (def == null) return EngineResult.Fail("Unknown event.");
        var why = WhyNot(def, ignoreTimers: true);
        if (why != null) return EngineResult.Fail($"{def.Name} can't start: {why}");
        Fire(def);
        return EngineResult.Success;
    }

    private EngineResult EndChaosByHost(string instanceId)
    {
        var instance = Room.Current?.Chaos.FirstOrDefault(c => c.InstanceId == instanceId && !c.Resolved);
        if (instance == null) return EngineResult.Fail("That event is not active.");
        ResolveChaos(instance);
        return EngineResult.Success;
    }

    private void Fire(ChaosEventDefinition def)
    {
        var round = Room.Current!;
        var s = Room.Settings.Chaos;
        var ctx = Ctx();
        var factor = s.Difficulty switch { ChaosDifficulty.Gentle => 1.5, ChaosDifficulty.Wild => 0.67, _ => 1.0 };
        var duration = def.Challenge == ChallengeKind.None ? def.DurationSeconds : Math.Max(5, (int)(def.DurationSeconds * factor));

        List<PlayerState> pool = def.AffectedRole switch
        {
            PlayerRole.Hider => ctx.ActiveHiders,
            PlayerRole.Seeker => ctx.ActiveSeekers,
            _ => ctx.InPlay.Where(p => p.Status == PlayerStatus.Active).ToList(),
        };
        if (round.Mode == GameModeId.Sardines && def.AffectedRole == PlayerRole.Seeker)
            pool = pool.Where(p => !p.InSardineGroup).ToList();
        var everyone = def.AlwaysEveryone || s.Targeting == ChaosTargetMode.Everyone;
        var count = def.Targets + (s.Difficulty == ChaosDifficulty.Wild && pool.Count >= 4 ? 1 : 0);
        var affected = everyone ? pool : rng.Shuffle(pool).Take(count).ToList();

        var instance = new ChaosInstance
        {
            InstanceId = Ids.NewId(),
            EventId = def.Id,
            StartedAtMs = Now,
            EndsAtMs = Now + duration * 1000L,
            Affected = affected.Select(p => p.Id).ToList(),
        };
        round.Chaos.Add(instance);
        round.ChaosFired.Add(def.Id);
        round.ChaosCooldownUntil[def.Id] = Now + def.CooldownSeconds * 1000L;

        var notice = def.Notification;
        switch (def.Effect)
        {
            case ChaosEffect.Challenge:
                if (def.Id == "meow_for_mercy") instance.Detail = rng.Pick(ChaosCatalog.Emotes);
                if (def.Id == "dinner_time")
                {
                    var cp = rng.Pick(Room.Settings.Area.Checkpoints);
                    instance.Detail = string.IsNullOrEmpty(cp.Name) ? "the checkpoint" : cp.Name;
                    notice = $"Dinner Time! Everyone to {instance.Detail}!";
                }
                break;
            case ChaosEffect.Betrayal:
                var traitor = affected.FirstOrDefault();
                if (traitor != null)
                {
                    traitor.Role = PlayerRole.Seeker;
                    traitor.ConvertedAtMs = Now;
                    notice = $"Betrayal! {traitor.Name} has joined the seekers.";
                    Notify(Audience.Player, "Betrayal! You are now a SEEKER. Hunt your former friends.", NoticeKind.Chaos, traitor.Id, "chaos");
                }
                break;
            case ChaosEffect.LuckyPaw:
                foreach (var p in affected) { p.Shield = true; p.ChaosBenefits++; }
                break;
            case ChaosEffect.NineLives:
                foreach (var p in affected) { p.TempLives++; p.ChaosBenefits++; }
                break;
            case ChaosEffect.DoubleTrouble:
                round.DoubleTrouble = true;
                break;
            case ChaosEffect.BlindHunter:
                round.BlindHunterUntilMs = instance.EndsAtMs;
                break;
            case ChaosEffect.HotPursuit:
                round.HotPursuitUntilMs = instance.EndsAtMs;
                foreach (var p in affected) p.HintReadyAtMs = Math.Min(p.HintReadyAtMs, Now);
                break;
            case ChaosEffect.SecondChance:
                var caught = ctx.InPlay.Where(p => p.WasCaughtThisRound && p.StartRole == PlayerRole.Hider && p.Status != PlayerStatus.Active).ToList();
                if (caught.Count > 0)
                {
                    var lucky = rng.Pick(caught);
                    lucky.Role = PlayerRole.Hider;
                    lucky.Status = PlayerStatus.Active;
                    lucky.Lives = 1;
                    lucky.CaughtAtMs = 0;
                    lucky.ChaosBenefits++;
                    lucky.ImmuneUntilMs = Now + 30_000;
                    instance.Affected = [lucky.Id];
                    notice = $"Second Chance! {lucky.Name} is back in the game.";
                    Notify(Audience.Player, "Second Chance! You're back. You have 30 seconds of immunity to hide again.", NoticeKind.Chaos, lucky.Id, "chaos");
                }
                break;
            case ChaosEffect.FalseAlarm:
                instance.Fake = true;
                notice = rng.Pick(ChaosCatalog.FalseAlarmTexts);
                instance.Detail = notice;
                break;
            case ChaosEffect.SuddenDeath:
                round.SuddenDeath = true;
                Transition(GamePhase.SuddenDeath, Room.Settings.Timing.SuddenDeathSeconds);
                break;
        }

        Log("Chaos: " + (def.Effect == ChaosEffect.FalseAlarm ? notice : def.Name + " activated."));
        Notify(Audience.Everyone, notice, NoticeKind.Chaos, sound: "chaos");
        if (def.Challenge != ChallengeKind.None)
        {
            foreach (var p in affected)
            {
                var what = def.Id == "meow_for_mercy" ? $"Do {instance.Detail} now!" : def.Description;
                Notify(Audience.Player, $"{def.Name}: {what}", NoticeKind.Chaos, p.Id, "chaos");
            }
        }
    }

    private EngineResult ConfirmChallenge(PlayerState p, string instanceId)
    {
        var instance = Room.Current?.Chaos.FirstOrDefault(c => c.InstanceId == instanceId && !c.Resolved);
        if (instance == null) return EngineResult.Fail("That challenge is over.");
        if (!instance.Affected.Contains(p.Id)) return EngineResult.Fail("That challenge isn't for you.");
        var def = ChaosCatalog.Find(instance.EventId);
        if (def?.Challenge != ChallengeKind.SelfConfirm) return EngineResult.Fail("This challenge completes on its own.");
        if (!instance.Completed.Contains(p.Id)) instance.Completed.Add(p.Id);
        if (instance.Affected.All(instance.Completed.Contains)) instance.EndsAtMs = Math.Min(instance.EndsAtMs, Now);
        return EngineResult.Success;
    }

    private EngineResult ResolveChallenge(PlayerState target, string instanceId, bool success)
    {
        var round = Room.Current;
        var instance = round?.Chaos.LastOrDefault(c => (c.InstanceId == instanceId || string.IsNullOrEmpty(instanceId)) && c.Affected.Contains(target.Id));
        if (instance == null) return EngineResult.Fail("No challenge for that player.");
        var wasDone = instance.Completed.Contains(target.Id) && !instance.Failed.Contains(target.Id);
        instance.Completed.Remove(target.Id);
        instance.Failed.Remove(target.Id);
        if (success) instance.Completed.Add(target.Id);
        else instance.Failed.Add(target.Id);
        if (instance.Resolved && wasDone != success)
        {
            var def = ChaosCatalog.Find(instance.EventId);
            var reward = def?.Reward > 0 ? def.Reward : Room.Settings.Scoring.ChallengeComplete;
            var penalty = PenaltyFor(def);
            // Host overruled an already-scored challenge: swing the points.
            AddPoints(target, success ? reward + penalty : -(reward + penalty));
            target.ChallengesCompleted = Math.Max(0, target.ChallengesCompleted + (success ? 1 : -1));
        }
        Log($"Host marked {target.Name}'s challenge as {(success ? "completed" : "failed")}.", ActivityVisibility.Host);
        return EngineResult.Success;
    }

    private int PenaltyFor(ChaosEventDefinition? def)
    {
        var s = Room.Settings;
        var basePenalty = def?.Penalty > 0 ? def.Penalty : s.Scoring.ChallengeFailed;
        return s.Chaos.Difficulty switch { ChaosDifficulty.Gentle => 0, ChaosDifficulty.Wild => basePenalty * 2, _ => basePenalty };
    }

    private void ResolveChaos(ChaosInstance instance)
    {
        if (instance.Resolved) return;
        instance.Resolved = true;
        instance.EndsAtMs = Math.Min(instance.EndsAtMs, Now);
        var round = Room.Current!;
        var def = ChaosCatalog.Find(instance.EventId);
        if (def == null) return;
        switch (def.Effect)
        {
            case ChaosEffect.DoubleTrouble:
                round.DoubleTrouble = false;
                break;
            case ChaosEffect.BlindHunter:
                round.BlindHunterUntilMs = 0;
                break;
            case ChaosEffect.HotPursuit:
                round.HotPursuitUntilMs = 0;
                break;
        }
        if (def.Challenge == ChallengeKind.None) return;

        var reward = def.Reward > 0 ? def.Reward : Room.Settings.Scoring.ChallengeComplete;
        var penalty = PenaltyFor(def);
        foreach (var id in instance.Affected)
        {
            var p = Room.Find(id);
            if (p == null) continue;
            var done = def.Challenge == ChallengeKind.Honor ? !instance.Failed.Contains(id) : instance.Completed.Contains(id) && !instance.Failed.Contains(id);
            if (done)
            {
                if (!instance.Completed.Contains(id)) instance.Completed.Add(id);
                p.ChallengesCompleted++;
                round.ChaosChallengesCompleted++;
                AddPoints(p, reward);
            }
            else
            {
                if (!instance.Failed.Contains(id)) instance.Failed.Add(id);
                if (penalty > 0) AddPoints(p, -penalty);
                Notify(Audience.Player, $"{def.Name} failed{(penalty > 0 ? $" (−{penalty} points)" : "")}.", NoticeKind.Warning, id);
            }
        }
    }

    private void ResolveAllChaos()
    {
        var round = Room.Current;
        if (round == null) return;
        foreach (var c in round.Chaos.Where(c => !c.Resolved).ToList()) ResolveChaos(c);
    }

    // ───────────────────────── Simulation bots (development only) ─────────────────────────

    private EngineResult AddBot()
    {
        if (!SimulationEnabled) return EngineResult.Fail("Simulated players are only available on a development server.");
        var n = Room.Players.Count(p => p.IsBot) + 1;
        var result = AddPlayer($"Sim Kitty {n}", "", false, true, out var bot);
        if (result.Ok && bot != null) bot.Ready = true;
        return result;
    }

    private EngineResult BotsReady()
    {
        if (!SimulationEnabled) return EngineResult.Fail("Simulated players are only available on a development server.");
        foreach (var b in Room.Players.Where(p => p.IsBot)) b.Ready = true;
        return EngineResult.Success;
    }

    private void TickBots()
    {
        var round = Room.Current;
        if (round == null || !PhaseMachine.IsHunting(Room.Phase)) return;
        foreach (var record in round.Catches.Where(c => c.State == CatchState.Pending && Now - c.CreatedAtMs >= 2_000).ToList())
        {
            var hider = Room.Find(record.HiderId);
            if (hider is { IsBot: true })
            {
                ConfirmCatch(record, "confirmed (simulated player)");
                Changed();
                if (!PhaseMachine.IsHunting(Room.Phase)) return;
            }
        }
        foreach (var c in round.Chaos.Where(c => !c.Resolved && Now - c.StartedAtMs >= 3_000))
        {
            var def = ChaosCatalog.Find(c.EventId);
            if (def?.Challenge != ChallengeKind.SelfConfirm) continue;
            foreach (var id in c.Affected.Where(id => Room.Find(id) is { IsBot: true } && !c.Completed.Contains(id) && !c.Failed.Contains(id)).ToList())
            {
                if (rng.NextDouble() < 0.75) c.Completed.Add(id);
                else c.Failed.Add(id);
                Changed();
            }
        }
    }
}
