using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Model;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Modes;

public enum WinningSide
{
    Hiders,
    Seekers,
    Individual,
    None,
}

public sealed record RoundOutcome(WinningSide Side, IReadOnlyList<string> WinnerIds, string Winner, string Reason);

public sealed class ModeContext(Room room, RoundState round, IRandomSource rng, long now)
{
    public Room Room { get; } = room;
    public RoundState Round { get; } = round;
    public MatchSettings Settings => Room.Settings;
    public IRandomSource Rng { get; } = rng;
    public long Now { get; } = now;

    /// <summary>Players taking part in this round (not observers, not late joiners waiting).</summary>
    public IEnumerable<PlayerState> InPlay => Room.Players.Where(p => !p.Observer && p.Role is PlayerRole.Hider or PlayerRole.Seeker);
    public List<PlayerState> ActiveHiders => InPlay.Where(p => p.Role == PlayerRole.Hider && p.Status == PlayerStatus.Active).ToList();
    public List<PlayerState> ActiveSeekers => InPlay.Where(p => p.Role == PlayerRole.Seeker && p.Status == PlayerStatus.Active).ToList();
}

/// <summary>Shared contract for every game mode. Modes never touch the network or the clock directly.</summary>
public interface IGameMode
{
    GameModeId Id { get; }
    string Name { get; }
    string Summary { get; }
    string HowToPlay { get; }
    bool ChaosAlwaysOn { get; }
    bool SupportsRevival { get; }
    /// <summary>False for Sardines: finds are only shown to the finder, the group and the host.</summary>
    bool PublicDiscoveries { get; }
    bool LivesApply { get; }
    bool AllowsRelocation(MatchSettings s);
    bool HasGuessLimit(MatchSettings s);
    void AssignRoles(ModeContext ctx, List<PlayerState> players);
    /// <summary>Called after a hider ran out of lives.</summary>
    void OnCaught(ModeContext ctx, PlayerState hider, PlayerState seeker);
    RoundOutcome? Evaluate(ModeContext ctx);
    RoundOutcome OnTimeUp(ModeContext ctx);
    string Objective(ModeContext ctx, PlayerState p);
}

public static class GameModes
{
    public static readonly IReadOnlyList<IGameMode> All =
    [
        new ClassicMode(),
        new HideAndSneakMode(),
        new KittyInfectionMode(),
        new SardinesMode(),
        new HideInPlainSightMode(),
        new KittyChaosMode(),
    ];

    public static IGameMode Get(GameModeId id) => All.First(m => m.Id == id);

    /// <summary>Picks seekers by the room's assignment rule. Manual picks are honoured first.</summary>
    public static List<PlayerState> PickSeekers(ModeContext ctx, List<PlayerState> players, int count)
    {
        count = Math.Clamp(count, 1, Math.Max(1, players.Count - 1));
        var s = ctx.Settings.Players;
        var rotate = s.Assignment == SeekerSelection.Rotate || (ctx.Settings.Tournament.RotateSeekers && ctx.Settings.Timing.Rounds > 1 && s.Assignment != SeekerSelection.Manual);
        IEnumerable<PlayerState> ordered;
        if (s.Assignment == SeekerSelection.Manual)
        {
            var shuffled = ctx.Rng.Shuffle(players);
            ordered = shuffled.Where(p => p.PreferredRole == PlayerRole.Seeker)
                .Concat(shuffled.Where(p => p.PreferredRole == PlayerRole.Unassigned))
                .Concat(shuffled.Where(p => p.PreferredRole == PlayerRole.Hider));
        }
        else if (rotate)
        {
            ordered = ctx.Rng.Shuffle(players).OrderBy(p => ctx.Room.SeekerTurns.GetValueOrDefault(p.Id));
        }
        else
        {
            ordered = ctx.Rng.Shuffle(players);
        }
        return ordered.Take(count).ToList();
    }

    public static void SetRole(PlayerState p, PlayerRole role, int lives)
    {
        p.Role = role;
        p.StartRole = role;
        p.Status = PlayerStatus.Active;
        p.Lives = lives;
    }
}

public class ClassicMode : IGameMode
{
    public virtual GameModeId Id => GameModeId.Classic;
    public virtual string Name => "Classic Hide and Seek";
    public virtual string Summary => "Hide, stay put, and outlast the seekers.";
    public virtual string HowToPlay =>
        "Seekers wait while hiders find a spot during the hiding countdown. Once seeking starts, hiders stay where they are. " +
        "Seekers target a hider (or pick them from the list) and press Catch; the hider confirms, or the host decides. " +
        "Seekers win by catching every hider. Hiders win if anyone is still hidden when time runs out.";
    public virtual bool ChaosAlwaysOn => false;
    public virtual bool SupportsRevival => true;
    public virtual bool PublicDiscoveries => true;
    public virtual bool LivesApply => true;
    public virtual bool AllowsRelocation(MatchSettings s) => s.Players.HidersCanRelocate;
    public virtual bool HasGuessLimit(MatchSettings s) => false;

    public virtual void AssignRoles(ModeContext ctx, List<PlayerState> players)
    {
        var seekers = GameModes.PickSeekers(ctx, players, ctx.Settings.Players.SeekerCount);
        foreach (var p in players)
        {
            var seeker = seekers.Contains(p);
            GameModes.SetRole(p, seeker ? PlayerRole.Seeker : PlayerRole.Hider, seeker ? 0 : ctx.Settings.Players.Lives);
        }
    }

    public virtual void OnCaught(ModeContext ctx, PlayerState hider, PlayerState seeker)
    {
        hider.Status = PlayerStatus.Caught;
        switch (ctx.Settings.Players.WhenCaught)
        {
            case CaughtOutcome.BecomeSeeker:
                hider.Role = PlayerRole.Seeker;
                hider.Status = PlayerStatus.Active;
                hider.ConvertedAtMs = ctx.Now;
                break;
            case CaughtOutcome.BecomeSpectator:
                hider.Status = PlayerStatus.Spectating;
                break;
        }
    }

    public virtual RoundOutcome? Evaluate(ModeContext ctx)
    {
        if (ctx.ActiveHiders.Count == 0)
        {
            var seekers = ctx.InPlay.Where(p => p.StartRole == PlayerRole.Seeker).Select(p => p.Id).ToList();
            return new RoundOutcome(WinningSide.Seekers, seekers, "Seekers", "Every hider was found.");
        }
        return null;
    }

    public virtual RoundOutcome OnTimeUp(ModeContext ctx)
    {
        var survivors = ctx.ActiveHiders.Select(p => p.Id).ToList();
        return survivors.Count > 0
            ? new RoundOutcome(WinningSide.Hiders, survivors, "Hiders", "Time ran out with hiders still hidden.")
            : Evaluate(ctx) ?? new RoundOutcome(WinningSide.None, [], "Nobody", "Time ran out.");
    }

    public virtual string Objective(ModeContext ctx, PlayerState p) => p.Role switch
    {
        PlayerRole.Hider when p.Status == PlayerStatus.Active => AllowsRelocation(ctx.Settings)
            ? "Stay hidden. You may change spots."
            : "Stay hidden. Don't move once seeking starts.",
        PlayerRole.Seeker => "Find and catch every hider.",
        _ => "Watch the match.",
    };
}

public sealed class HideAndSneakMode : ClassicMode
{
    public override GameModeId Id => GameModeId.HideAndSneak;
    public override string Name => "Hide and Sneak";
    public override string Summary => "Hiders may move around during the hunt.";
    public override string HowToPlay =>
        "Like Classic, but hiders may sneak to new spots throughout seeking (optionally with a cooldown between moves). " +
        "Seekers must spot and tag them; if the host set a catch distance and both players share positions, the catch must be close enough.";
    public override bool AllowsRelocation(MatchSettings s) => true;

    public override string Objective(ModeContext ctx, PlayerState p) => p.Role == PlayerRole.Hider && p.Status == PlayerStatus.Active
        ? ctx.Settings.Players.RelocationCooldownSeconds > 0
            ? $"Stay hidden. You may sneak to a new spot every {ctx.Settings.Players.RelocationCooldownSeconds}s."
            : "Stay hidden. Sneak to new spots whenever you like."
        : base.Objective(ctx, p);
}

public sealed class KittyInfectionMode : ClassicMode
{
    public override GameModeId Id => GameModeId.KittyInfection;
    public override string Name => "Kitty Infection";
    public override string Summary => "Every caught hider joins the seekers. Last kitty hidden wins.";
    public override string HowToPlay =>
        "Starts with the usual seekers. Each caught hider is infected and becomes a seeker immediately. " +
        "The last surviving hider wins the round; if time runs out, every remaining hider wins.";
    public override bool SupportsRevival => false;

    public override void OnCaught(ModeContext ctx, PlayerState hider, PlayerState seeker)
    {
        hider.Role = PlayerRole.Seeker;
        hider.Status = PlayerStatus.Active;
        hider.ConvertedAtMs = ctx.Now;
    }

    public override RoundOutcome? Evaluate(ModeContext ctx)
    {
        var hiders = ctx.ActiveHiders;
        if (hiders.Count == 1 && ctx.Round.InitialHiders > 1)
            return new RoundOutcome(WinningSide.Individual, [hiders[0].Id], hiders[0].Name, "Last kitty standing.");
        if (hiders.Count == 0)
        {
            var original = ctx.InPlay.Where(p => p.StartRole == PlayerRole.Seeker).Select(p => p.Id).ToList();
            return new RoundOutcome(WinningSide.Seekers, original, "Original seekers", "Everyone was infected.");
        }
        return null;
    }

    public override string Objective(ModeContext ctx, PlayerState p) => p.Role == PlayerRole.Seeker && p.ConvertedAtMs > 0
        ? "You were infected! Help catch the remaining hiders."
        : base.Objective(ctx, p);
}

public sealed class SardinesMode : ClassicMode
{
    public override GameModeId Id => GameModeId.Sardines;
    public override string Name => "Sardines";
    public override string Summary => "One hides, everyone searches, finders secretly squeeze in.";
    public override string HowToPlay =>
        "One player hides. Everyone else searches. When you find the hiding spot, press Found (catch) on the hider; once they confirm, " +
        "you quietly join them and must stay in the spot without giving it away. Finds are never announced. " +
        "The last player still searching loses.";
    public override bool SupportsRevival => false;
    public override bool PublicDiscoveries => false;
    public override bool LivesApply => false;

    public override void AssignRoles(ModeContext ctx, List<PlayerState> players)
    {
        var settings = ctx.Settings.Players;
        PlayerState sardine;
        var picked = settings.Assignment == SeekerSelection.Manual ? players.FirstOrDefault(p => p.PreferredRole == PlayerRole.Hider) : null;
        if (picked != null) sardine = picked;
        else if (settings.Assignment == SeekerSelection.Rotate || ctx.Settings.Tournament.RotateSeekers)
            sardine = ctx.Rng.Shuffle(players).OrderBy(p => ctx.Room.SeekerTurns.GetValueOrDefault("sardine:" + p.Id)).First();
        else sardine = ctx.Rng.Pick(players);

        foreach (var p in players)
        {
            GameModes.SetRole(p, p == sardine ? PlayerRole.Hider : PlayerRole.Seeker, 1);
            p.InSardineGroup = p == sardine;
        }
        ctx.Round.SardineId = sardine.Id;
        ctx.Room.SeekerTurns["sardine:" + sardine.Id] = ctx.Room.SeekerTurns.GetValueOrDefault("sardine:" + sardine.Id) + 1;
    }

    public override void OnCaught(ModeContext ctx, PlayerState hider, PlayerState seeker)
    {
        // The hider is never eliminated; the finder joins the group.
        hider.Status = PlayerStatus.Active;
        seeker.InSardineGroup = true;
        seeker.CaughtAtMs = ctx.Now;
    }

    public static List<PlayerState> StillSearching(ModeContext ctx) =>
        ctx.InPlay.Where(p => p.Role == PlayerRole.Seeker && !p.InSardineGroup).ToList();

    public override RoundOutcome? Evaluate(ModeContext ctx)
    {
        var searching = StillSearching(ctx);
        var initialSearchers = ctx.InPlay.Count(p => p.StartRole == PlayerRole.Seeker);
        if (searching.Count <= (initialSearchers > 1 ? 1 : 0))
        {
            var winners = ctx.InPlay.Where(p => p.InSardineGroup).Select(p => p.Id).ToList();
            var loser = searching.FirstOrDefault();
            return new RoundOutcome(WinningSide.Hiders, winners, "The sardines",
                loser == null ? "Everyone found the spot." : $"{loser.Name} was the last to find the spot.");
        }
        return null;
    }

    public override RoundOutcome OnTimeUp(ModeContext ctx)
    {
        var winners = ctx.InPlay.Where(p => p.InSardineGroup).Select(p => p.Id).ToList();
        return new RoundOutcome(WinningSide.Hiders, winners, "The sardines", "Time ran out; everyone still searching loses.");
    }

    public override string Objective(ModeContext ctx, PlayerState p)
    {
        if (p.Id == ctx.Round.SardineId) return "You are the sardine. Hide and wait for others to squeeze in.";
        if (p.InSardineGroup) return "You found the spot! Stay quietly with the group. Don't give it away.";
        return p.Role == PlayerRole.Seeker ? "Find the sardine. Don't be the last one searching." : "Watch the match.";
    }
}

public sealed class HideInPlainSightMode : ClassicMode
{
    public override GameModeId Id => GameModeId.HideInPlainSight;
    public override string Name => "Hide in Plain Sight";
    public override string Summary => "Blend in with glamours, emotes and props. Wrong guesses cost points.";
    public override string HowToPlay =>
        "Hiders disguise themselves with glamours, emotes and the environment so they blend into a crowd or scenery. " +
        "Seekers target who they think is a hider and press Catch. Targeting someone who is not a hider counts as a wrong guess " +
        "and costs points; the host can limit guesses. Great with a themed round (e.g. \"everyone dresses as a guard\").";
    public override bool HasGuessLimit(MatchSettings s) => s.Catch.MaxGuesses > 0;

    public override string Objective(ModeContext ctx, PlayerState p) => p.Role == PlayerRole.Seeker
        ? ctx.Settings.Catch.MaxGuesses > 0
            ? $"Spot the disguised hiders. {Math.Max(0, ctx.Settings.Catch.MaxGuesses - p.GuessesUsed)} guesses left."
            : "Spot the disguised hiders. Wrong guesses cost points."
        : p.Role == PlayerRole.Hider && p.Status == PlayerStatus.Active
            ? "Blend in. Act natural."
            : base.Objective(ctx, p);
}

public sealed class KittyChaosMode : ClassicMode
{
    public override GameModeId Id => GameModeId.KittyChaos;
    public override string Name => "Kitty Chaos";
    public override string Summary => "Hide and seek with random chaos events every 30–90 seconds.";
    public override string HowToPlay =>
        "Classic rules, but hiders may move and random Kitty Chaos events keep firing: jump challenges, forced relocations, " +
        "betrayals, lucky paws and more. Challenges are done by hand and confirmed by the player or the host.";
    public override bool ChaosAlwaysOn => true;
    public override bool AllowsRelocation(MatchSettings s) => true;
}
