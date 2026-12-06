using HideAndSeek.Core.Model;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

public sealed partial class GameEngine
{
    private const long ClueCooldownMs = 20_000;
    private const long ClueRequestCooldownMs = 90_000;
    private const int MaxCluesPerRound = 100;

    private EngineResult SubmitClue(PlayerState p, string text)
    {
        if (!PhaseMachine.IsHunting(Room.Phase) && Room.Phase != GamePhase.Hiding) return EngineResult.Fail("Clues can be sent during the round.");
        var round = Room.Current!;
        var isSardine = round.Mode == GameModeId.Sardines && p.Id == round.SardineId;
        if (!isSardine && (p.Role != PlayerRole.Hider || p.Status != PlayerStatus.Active)) return EngineResult.Fail("Only hiders send clues.");
        var clean = TextRules.Clean(text, ProtocolInfo.MaxClueLength);
        if (clean.Length < 3) return EngineResult.Fail("Write a clue of at least 3 characters.");
        if (Now < p.ClueReadyAtMs) return EngineResult.Fail("Wait a few seconds before sending another clue.");
        if (round.Clues.Count >= MaxCluesPerRound) return EngineResult.Fail("The clue board is full for this round.");
        p.ClueReadyAtMs = Now + ClueCooldownMs;
        p.CluesRequested = false;
        round.Clues.Add(new ClueEntry { AtMs = Now, FromId = p.Id, Text = clean, Kind = HintKind.Clue });

        foreach (var c in round.Chaos.Where(c => !c.Resolved && Chaos.ChaosCatalog.Find(c.EventId)?.Challenge == Chaos.ChallengeKind.ClueSubmitted && c.Affected.Contains(p.Id) && !c.Completed.Contains(p.Id)))
            c.Completed.Add(p.Id);

        Notify(Audience.Seekers, "New clue from a hider!", NoticeKind.Info, sound: "clue");
        return EngineResult.Success;
    }

    private long HintCooldownMs(PlayerState seeker)
    {
        var h = Room.Settings.Hints;
        double seconds = h.HotColdCooldownSeconds;
        if (h.Level == HintLevel.Limited) seconds *= 2;
        var round = Room.Current!;
        if (round.HotPursuitUntilMs > Now) seconds /= 3;
        if (h.LastHiderAssistance && Ctx().ActiveHiders.Count == 1) seconds /= 2;
        return (long)(Math.Max(10, seconds) * 1000);
    }

    public bool HintsBlocked => Room.Current != null && Room.Current.BlindHunterUntilMs > Now;

    private EngineResult RequestHint(PlayerState seeker, HintKind kind)
    {
        if (!PhaseMachine.IsHunting(Room.Phase)) return EngineResult.Fail("Hints are available while seeking.");
        if (seeker.Role != PlayerRole.Seeker || seeker.Status != PlayerStatus.Active) return EngineResult.Fail("Only seekers can ask for hints.");
        var round = Room.Current!;
        if (round.Mode == GameModeId.Sardines && seeker.InSardineGroup) return EngineResult.Fail("You already found the spot.");
        if (HintsBlocked) return EngineResult.Fail("Blind Hunter! Hints are disabled for now.");
        var h = Room.Settings.Hints;

        if (kind == HintKind.Clue)
        {
            if (Now < seeker.ClueRequestReadyAtMs) return EngineResult.Fail($"You can ask for clues again in {(seeker.ClueRequestReadyAtMs - Now + 999) / 1000}s.");
            seeker.ClueRequestReadyAtMs = Now + ClueRequestCooldownMs;
            foreach (var hider in Ctx().ActiveHiders) hider.CluesRequested = true;
            if (round.Mode == GameModeId.Sardines && Room.Find(round.SardineId) is { } sardine) sardine.CluesRequested = true;
            Notify(Audience.Hiders, "A seeker asks for a clue. Send one from the HUD.", NoticeKind.Info, sound: "clue");
            return EngineResult.Success;
        }

        if (h.Level == HintLevel.Manual || !h.LocationHints) return EngineResult.Fail("Location hints are off in this match.");
        var ready = kind == HintKind.Zone ? seeker.ZoneHintReadyAtMs : seeker.HintReadyAtMs;
        if (Now < ready) return EngineResult.Fail($"Hint recharging ({(ready - Now + 999) / 1000}s).");

        // Room-wide budget against several seekers triangulating together.
        round.HotColdUses.RemoveAll(t => Now - t > 60_000);
        if (round.HotColdUses.Count >= h.HotColdRoomLimitPerMinute) return EngineResult.Fail("The seekers used all hints for this minute. Try again shortly.");

        HintResultView result;
        if (kind == HintKind.Zone) result = ZoneHint();
        else
        {
            var me = Positions.GetFresh(seeker.Id, Now);
            if (me == null || !seeker.SharesPosition)
                return EngineResult.Fail("Hot/cold needs your position: turn on position sharing in the HUD.");
            float? nearest = null;
            foreach (var hider in Ctx().ActiveHiders.Where(x => x.SharesPosition))
            {
                var d = Positions.Distance(seeker.Id, hider.Id, Now);
                if (d != null && (nearest == null || d < nearest)) nearest = d;
            }
            if (round.Mode == GameModeId.Sardines && Room.Find(round.SardineId) is { SharesPosition: true } s)
                nearest = Positions.Distance(seeker.Id, s.Id, Now) ?? nearest;
            if (nearest == null) return EngineResult.Fail("No hider sharing their position is in your area.");
            var band = ProximityBands.For(nearest.Value, h);
            result = new HintResultView { AtMs = Now, Kind = HintKind.HotCold, Band = band, Text = ProximityBands.Label(band) };
        }

        round.HotColdUses.Add(Now);
        var cooldown = HintCooldownMs(seeker);
        if (kind == HintKind.Zone) seeker.ZoneHintReadyAtMs = Now + cooldown * 2;
        else seeker.HintReadyAtMs = Now + cooldown;
        round.Hints[seeker.Id] = result;
        return EngineResult.Success;
    }

    private HintResultView ZoneHint()
    {
        var area = Room.Settings.Area;
        var candidates = Ctx().ActiveHiders.Where(x => x.SharesPosition).Select(x => Positions.GetFresh(x.Id, Now)).Where(x => x != null).ToList();
        if (candidates.Count == 0)
            return new HintResultView { AtMs = Now, Kind = HintKind.Zone, Text = "No hider is sharing a position right now." };
        var sample = rng.Pick(candidates)!;
        string text;
        if (area.Shape != BoundaryShape.None && (area.TerritoryId == 0 || sample.TerritoryId == area.TerritoryId))
            text = "A hider is " + Boundary.Sector(area, sample.Position) + ".";
        else
            text = $"A hider is in zone #{sample.TerritoryId}.";
        return new HintResultView { AtMs = Now, Kind = HintKind.Zone, Text = text };
    }

    private void TickTimedClues()
    {
        var round = Room.Current!;
        var interval = Room.Settings.Hints.TimedClueIntervalSeconds;
        if (interval <= 0 || round.NextTimedClueAtMs == 0 || Now < round.NextTimedClueAtMs) return;
        round.NextTimedClueAtMs = Now + interval * 1000L;
        foreach (var hider in Ctx().ActiveHiders) hider.CluesRequested = true;
        Notify(Audience.Hiders, "Clue time! Send the seekers a clue about your spot.", NoticeKind.Info, sound: "clue");
        Changed();
    }
}
