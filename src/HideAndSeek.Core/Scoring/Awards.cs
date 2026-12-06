using HideAndSeek.Core.Model;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Scoring;

public sealed record AwardDefinition(string Id, string ThemedName, string NeutralName, string Description);

public static class AwardCalculator
{
    public static readonly IReadOnlyList<AwardDefinition> All =
    [
        new("sneaky_kitty", "Sneaky Kitty", "Longest Survivor", "Longest surviving hider."),
        new("master_mouser", "Master Mouser", "Top Seeker", "Most successful catches."),
        new("unlucky_kitty", "Unlucky Kitty", "First Caught", "First player caught."),
        new("speed_demon", "Speed Demon", "Fastest Catch", "Fastest successful catch."),
        new("ghost_kitty", "Ghost Kitty", "Untouchable", "Survived without being caught."),
        new("sleepy_kitty", "Sleepy Kitty", "Most Patient", "Longest time standing still (players sharing position only)."),
        new("chaos_survivor", "Chaos Survivor", "Challenge Champion", "Most chaos challenges completed."),
        new("lucky_kitty", "Lucky Kitty", "Luckiest Player", "Most helpful chaos events received."),
        new("escape_artist", "Escape Artist", "Escape Artist", "Most catches escaped (shields, extra lives, overturned catches)."),
        new("golden_kitty", "Golden Kitty", "Tournament Champion", "Overall match champion."),
    ];

    public static string NameOf(string id, bool themed)
    {
        var a = All.FirstOrDefault(x => x.Id == id);
        return a == null ? id : themed ? a.ThemedName : a.NeutralName;
    }

    public static List<AwardView> ForRound(Room room, RoundState round, RoundSummaryView summary, AwardRules rules)
    {
        var awards = new List<AwardView>();
        if (!rules.Enabled) return awards;
        var results = summary.Results;

        void Give(string id, string playerId, string detail)
        {
            if (rules.Disabled.Contains(id)) return;
            var p = room.Find(playerId);
            if (p == null) return;
            awards.Add(new AwardView { Id = id, Name = NameOf(id, rules.ThemedNames), PlayerId = playerId, PlayerName = p.Name, Detail = detail });
        }

        var hiders = results.Where(r => r.StartRole == PlayerRole.Hider && round.Mode != GameModeId.Sardines).ToList();
        var sneaky = hiders.Where(r => r.SurvivalMs > 0).OrderByDescending(r => r.SurvivalMs).FirstOrDefault();
        if (sneaky != null) Give("sneaky_kitty", sneaky.PlayerId, Duration(sneaky.SurvivalMs));

        var mouser = results.Where(r => r.Catches > 0).OrderByDescending(r => r.Catches).ThenBy(r => r.FastestCatchMs).FirstOrDefault();
        if (mouser != null) Give("master_mouser", mouser.PlayerId, $"{mouser.Catches} catch{(mouser.Catches == 1 ? "" : "es")}");

        if (!string.IsNullOrEmpty(round.FirstCaughtId) && round.Mode != GameModeId.Sardines) Give("unlucky_kitty", round.FirstCaughtId, "First one found");

        var speed = results.Where(r => r.FastestCatchMs > 0).OrderBy(r => r.FastestCatchMs).FirstOrDefault();
        if (speed != null) Give("speed_demon", speed.PlayerId, Duration(speed.FastestCatchMs) + " into seeking");

        foreach (var ghost in hiders.Where(r => !r.WasCaught)) Give("ghost_kitty", ghost.PlayerId, "Never caught");

        var sleepy = round.LongestStillMs.Where(kv => kv.Value >= 30_000).OrderByDescending(kv => kv.Value).FirstOrDefault();
        if (sleepy.Key != null) Give("sleepy_kitty", sleepy.Key, Duration(sleepy.Value) + " without moving");

        var chaos = results.Where(r => r.ChallengesCompleted > 0).OrderByDescending(r => r.ChallengesCompleted).FirstOrDefault();
        if (chaos != null) Give("chaos_survivor", chaos.PlayerId, $"{chaos.ChallengesCompleted} challenge{(chaos.ChallengesCompleted == 1 ? "" : "s")}");

        var lucky = room.Players.Where(p => p.ChaosBenefits > 0).OrderByDescending(p => p.ChaosBenefits).FirstOrDefault();
        if (lucky != null) Give("lucky_kitty", lucky.Id, $"{lucky.ChaosBenefits} lucky break{(lucky.ChaosBenefits == 1 ? "" : "s")}");

        var escape = room.Players.Where(p => p.Escapes > 0).OrderByDescending(p => p.Escapes).FirstOrDefault();
        if (escape != null) Give("escape_artist", escape.Id, $"{escape.Escapes} escape{(escape.Escapes == 1 ? "" : "s")}");

        return awards;
    }

    public static AwardView? Champion(Room room)
    {
        if (!room.Settings.Awards.Enabled || room.Settings.Awards.Disabled.Contains("golden_kitty")) return null;
        var p = room.Find(room.ChampionId);
        return p == null ? null : new AwardView
        {
            Id = "golden_kitty",
            Name = NameOf("golden_kitty", room.Settings.Awards.ThemedNames),
            PlayerId = p.Id,
            PlayerName = p.Name,
            Detail = $"{p.Score} points",
        };
    }

    public static string Duration(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{t.Seconds}s";
    }
}

public static class Standings
{
    /// <summary>Points, then round wins, catches, survival time, then who joined first.</summary>
    public static List<StandingView> Compute(Room room)
    {
        var ordered = room.Players.Where(p => !p.Observer || p.Score != 0 || p.RoundWins > 0)
            .OrderByDescending(p => p.Score)
            .ThenByDescending(p => p.RoundWins)
            .ThenByDescending(p => p.TotalCatches)
            .ThenByDescending(p => p.TotalSurvivalMs)
            .ThenBy(p => p.JoinOrder)
            .ToList();
        var list = new List<StandingView>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var p = ordered[i];
            var tiedWithPrevious = i > 0 && list[i - 1].Points == p.Score && list[i - 1].RoundWins == p.RoundWins &&
                                   list[i - 1].Catches == p.TotalCatches && list[i - 1].SurvivalMs == p.TotalSurvivalMs;
            list.Add(new StandingView
            {
                Rank = tiedWithPrevious ? list[i - 1].Rank : i + 1,
                PlayerId = p.Id,
                Name = p.Name,
                Points = p.Score,
                Catches = p.TotalCatches,
                RoundWins = p.RoundWins,
                SurvivalMs = p.TotalSurvivalMs,
            });
        }
        return list;
    }
}
