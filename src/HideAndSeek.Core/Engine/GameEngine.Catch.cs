using HideAndSeek.Core.Model;
using HideAndSeek.Core.Modes;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

public sealed partial class GameEngine
{
    private EngineResult RequestCatch(PlayerState seeker, string targetId, string targetIdentity)
    {
        if (!PhaseMachine.IsHunting(Room.Phase)) return EngineResult.Fail("Catches can only be made while seeking.");
        var round = Room.Current!;
        var mode = Mode;
        if (seeker.Role != PlayerRole.Seeker || seeker.Status != PlayerStatus.Active) return EngineResult.Fail("Only seekers can catch.");
        if (round.Mode == GameModeId.Sardines && seeker.InSardineGroup) return EngineResult.Fail("You already found the sardines.");
        if (Now < seeker.CatchCooldownUntilMs) return EngineResult.Fail($"Catch is cooling down ({(seeker.CatchCooldownUntilMs - Now + 999) / 1000}s).");
        if (mode.HasGuessLimit(Room.Settings) && seeker.GuessesUsed >= Room.Settings.Catch.MaxGuesses)
            return EngineResult.Fail("You have no guesses left this round.");

        PlayerState? hider;
        if (!string.IsNullOrEmpty(targetIdentity))
        {
            var hash = targetIdentity.ToUpperInvariant();
            hider = Room.Players.FirstOrDefault(p => p.IdentityHash.Length > 0 && p.IdentityHash == hash);
            if (hider == null)
            {
                if (round.Mode == GameModeId.HideInPlainSight) return WrongGuess(seeker, "That's not a hider!");
                return EngineResult.Fail("Your target is not playing in this match.");
            }
        }
        else hider = Room.Find(targetId);
        if (round.Mode == GameModeId.Sardines)
        {
            // Every "Found" claim goes to the sardine, whoever was targeted. Answering differently per target
            // would let searchers probe who already joined the group.
            hider = Room.Find(round.SardineId);
        }
        if (hider == null) return EngineResult.Fail("Pick a player to catch.");
        if (hider == seeker) return EngineResult.Fail("You can't catch yourself.");

        var isSardineTarget = round.Mode == GameModeId.Sardines && hider.InSardineGroup;
        if (!isSardineTarget && (hider.Role != PlayerRole.Hider || hider.Status != PlayerStatus.Active))
        {
            if (round.Mode == GameModeId.HideInPlainSight && hider.Role == PlayerRole.Seeker) return WrongGuess(seeker, $"{hider.Name} is a seeker!");
            return EngineResult.Fail($"{hider.Name} is not a hider in play.");
        }
        if (Now < hider.ImmuneUntilMs) return EngineResult.Fail($"{hider.Name} is briefly immune after their last catch.");
        if (round.Catches.Any(c => c.State is CatchState.Pending or CatchState.Disputed && c.SeekerId == seeker.Id && c.HiderId == hider.Id))
            return EngineResult.Fail("You already have a catch waiting on that player.");
        if (round.Catches.Any(c => c.State is CatchState.Pending or CatchState.Disputed && c.HiderId == hider.Id) && !isSardineTarget)
            return EngineResult.Fail($"Someone else's catch on {hider.Name} is already waiting.");

        bool? distanceOk = null;
        var maxDistance = Room.Settings.Catch.MaxDistance;
        if (maxDistance > 0 && seeker.SharesPosition && hider.SharesPosition)
        {
            var d = Positions.Distance(seeker.Id, hider.Id, Now);
            if (d != null)
            {
                distanceOk = d <= maxDistance;
                if (distanceOk == false) return EngineResult.Fail($"Too far away: get within {maxDistance:0} yalms.");
            }
        }

        seeker.CatchCooldownUntilMs = Now + Room.Settings.Catch.SeekerCooldownSeconds * 1000L;
        if (mode.HasGuessLimit(Room.Settings)) seeker.GuessesUsed++;
        var record = new CatchRecord
        {
            Id = Ids.NewId(),
            SeekerId = seeker.Id,
            HiderId = hider.Id,
            State = CatchState.Pending,
            CreatedAtMs = Now,
            ExpiresAtMs = Now + Room.Settings.Catch.ConfirmTimeoutSeconds * 1000L,
            DistanceOk = distanceOk,
        };
        round.Catches.Add(record);

        var autoConfirm = !Room.Settings.Catch.RequireConfirmation && distanceOk == true;
        if (autoConfirm)
        {
            ConfirmCatch(record, "confirmed by distance");
            return EngineResult.Success;
        }

        var confirmer = isSardineTarget ? Room.Find(round.SardineId) ?? hider : hider;
        if (confirmer.Id != hider.Id) record.HiderId = confirmer.Id;
        Notify(Audience.Player, round.Mode == GameModeId.Sardines
                ? $"{seeker.Name} says they found you. Confirm in the HUD."
                : $"{seeker.Name} says they caught you! Confirm or dispute in the HUD.",
            NoticeKind.Warning, confirmer.Id, "catch");
        Notify(Audience.Player, $"Catch request sent to {confirmer.Name}.", NoticeKind.Info, seeker.Id);
        return EngineResult.Success;
    }

    private EngineResult WrongGuess(PlayerState seeker, string message)
    {
        seeker.CatchCooldownUntilMs = Now + Room.Settings.Catch.SeekerCooldownSeconds * 1000L;
        if (Mode.HasGuessLimit(Room.Settings)) seeker.GuessesUsed++;
        var penalty = Room.Settings.Catch.IncorrectGuessPenalty;
        if (penalty > 0) AddPoints(seeker, -penalty);
        Log($"{seeker.Name} made a wrong guess.", ActivityVisibility.Public);
        Notify(Audience.Player, penalty > 0 ? $"{message} −{penalty} points." : message, NoticeKind.Error, seeker.Id);
        Changed();
        return EngineResult.Success;
    }

    private EngineResult RespondCatch(PlayerState responder, string catchId, bool accept)
    {
        var round = Room.Current;
        var record = round?.Catches.FirstOrDefault(c => c.Id == catchId);
        if (record == null) return EngineResult.Fail("That catch request no longer exists.");
        if (record.HiderId != responder.Id) return EngineResult.Fail("Only the caught player can answer this.");
        if (record.State != CatchState.Pending) return EngineResult.Fail("This catch was already decided.");
        if (accept) ConfirmCatch(record, "confirmed");
        else
        {
            record.State = CatchState.Disputed;
            record.Note = "Disputed by hider";
            var seeker = Room.Find(record.SeekerId);
            Notify(Audience.Host, $"{responder.Name} disputes a catch by {seeker?.Name}. Decide in the host panel.", NoticeKind.Warning, sound: "dispute");
            Notify(Audience.Player, $"{responder.Name} disputed your catch. The host will decide.", NoticeKind.Warning, record.SeekerId);
            Log($"A catch on {responder.Name} is disputed.", ActivityVisibility.Host);
        }
        return EngineResult.Success;
    }

    private EngineResult ResolveCatch(string catchId, bool upheld)
    {
        var round = Room.Current;
        var record = round?.Catches.FirstOrDefault(c => c.Id == catchId);
        if (record == null) return EngineResult.Fail("That catch no longer exists.");
        if (record.State is not (CatchState.Pending or CatchState.Disputed)) return EngineResult.Fail("This catch was already decided.");
        if (!PhaseMachine.IsHunting(Room.Phase)) return EngineResult.Fail("Catches can only be decided while seeking.");
        if (upheld) ConfirmCatch(record, "upheld by host");
        else
        {
            record.State = CatchState.Rejected;
            record.ResolvedAtMs = Now;
            record.Note = "Rejected by host";
            var hider = Room.Find(record.HiderId);
            if (hider != null) hider.Escapes++;
            var seeker = Room.Find(record.SeekerId);
            Notify(Audience.Player, "The host rejected your catch.", NoticeKind.Warning, record.SeekerId);
            if (hider != null) Notify(Audience.Player, "The host rejected the catch on you. Keep hiding!", NoticeKind.Success, hider.Id);
            if (round!.Mode == GameModeId.HideInPlainSight && seeker != null)
            {
                var penalty = Room.Settings.Catch.IncorrectGuessPenalty;
                if (penalty > 0) AddPoints(seeker, -penalty);
            }
        }
        return EngineResult.Success;
    }

    private void ConfirmCatch(CatchRecord record, string how)
    {
        var round = Room.Current!;
        record.State = CatchState.Confirmed;
        record.ResolvedAtMs = Now;
        record.Note = how;
        var hider = Room.Find(record.HiderId);
        var seeker = Room.Find(record.SeekerId);
        if (hider == null || seeker == null) return;
        var mode = Mode;
        var ctx = Ctx();

        if (round.Mode == GameModeId.Sardines)
        {
            mode.OnCaught(ctx, hider, seeker);
            seeker.Catches++; // added to match totals at round end so standings don't leak finds
            var elapsedS = Now - round.SeekingStartedAtMs;
            if (seeker.FastestCatchMs == 0 || elapsedS < seeker.FastestCatchMs) seeker.FastestCatchMs = elapsedS;
            var group = Room.Players.Where(p => p.InSardineGroup).Select(p => p.Id).ToArray();
            Log($"{seeker.Name} found the sardines.", ActivityVisibility.Player, group);
            Notify(Audience.Player, "You found the spot! Squeeze in and stay quiet.", NoticeKind.Success, seeker.Id, "found");
            CheckRoundEnd();
            return;
        }

        if (hider.Shield)
        {
            hider.Shield = false;
            hider.Escapes++;
            hider.ImmuneUntilMs = Now + Room.Settings.Catch.ImmunitySeconds * 1000L;
            record.Note = "Blocked by Lucky Paw";
            Log($"{seeker.Name} caught {hider.Name}, but a Lucky Paw saved them!");
            Notify(Audience.Player, "Your Lucky Paw saved you! Run!", NoticeKind.Success, hider.Id, "escape");
            return;
        }

        var points = Room.Settings.Scoring.Catch * (round.DoubleTrouble ? 2 : 1);
        if (round.DoubleTrouble)
        {
            round.DoubleTrouble = false;
            foreach (var c in round.Chaos.Where(c => c.EventId == "double_trouble" && !c.Resolved)) c.EndsAtMs = Now;
        }
        var elapsed = Now - round.SeekingStartedAtMs;
        if (Room.Settings.Scoring.QuickCatchBonus > 0 && elapsed <= Room.Settings.Scoring.QuickCatchWithinSeconds * 1000L)
            points += Room.Settings.Scoring.QuickCatchBonus;
        AddPoints(seeker, points);
        seeker.Catches++;
        seeker.TotalCatches++;
        if (seeker.FastestCatchMs == 0 || elapsed < seeker.FastestCatchMs) seeker.FastestCatchMs = elapsed;

        bool survived;
        if (hider.TempLives > 0)
        {
            hider.TempLives--;
            hider.Escapes++;
            survived = true;
        }
        else
        {
            hider.Lives--;
            survived = mode.LivesApply && hider.Lives > 0;
        }

        if (survived)
        {
            hider.ImmuneUntilMs = Now + Room.Settings.Catch.ImmunitySeconds * 1000L;
            Log($"{seeker.Name} caught {hider.Name}! ({hider.Lives} {(hider.Lives == 1 ? "life" : "lives")} left)");
            Notify(Audience.Player, $"Caught! You have {hider.Lives} {(hider.Lives == 1 ? "life" : "lives")} left and are briefly immune. Relocate!", NoticeKind.Warning, hider.Id);
            CheckRoundEnd();
            return;
        }

        hider.CaughtAtMs = Now;
        hider.WasCaughtThisRound = true;
        if (string.IsNullOrEmpty(round.FirstCaughtId)) round.FirstCaughtId = hider.Id;
        mode.OnCaught(ctx, hider, seeker);
        Log(hider.Role == PlayerRole.Seeker ? $"{hider.Name} was caught and joins the seekers!" : $"{hider.Name} was caught!");
        Notify(Audience.Everyone, $"{hider.Name} was caught by {seeker.Name}!", NoticeKind.Info, sound: "caught");

        var hidersLeft = ctx.ActiveHiders.Count;
        if (hidersLeft == 1 && Room.Settings.Hints.LastHiderAssistance && Room.Settings.Hints.Level != HintLevel.Manual)
            Notify(Audience.Seekers, "Only one hider left: hints recharge faster.", NoticeKind.Info);
        CheckRoundEnd();
    }

    private void TickCatches()
    {
        var round = Room.Current;
        if (round == null) return;
        foreach (var record in round.Catches.Where(c => c.State == CatchState.Pending && Now >= c.ExpiresAtMs).ToList())
        {
            record.State = CatchState.Disputed;
            record.Note = "No answer in time";
            var hider = Room.Find(record.HiderId);
            Notify(Audience.Host, $"{hider?.Name} didn't answer a catch request. Decide in the host panel.", NoticeKind.Warning, sound: "dispute");
            Changed();
        }
    }
}
