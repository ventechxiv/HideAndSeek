using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Model;

/// <summary>
/// Authoritative room state. Plain serializable data so the server can snapshot it and restore it
/// after a restart. Positions are deliberately NOT stored here (see <see cref="Engine.PositionCache"/>).
/// </summary>
public sealed class Room
{
    public string Code { get; set; } = "";
    public string IdentitySalt { get; set; } = "";
    public string HostId { get; set; } = "";
    public long CreatedAtMs { get; set; }
    public long LastActivityMs { get; set; }
    public bool Locked { get; set; }
    public long Version { get; set; }

    public MatchSettings Settings { get; set; } = new();
    public GamePhase Phase { get; set; } = GamePhase.Lobby;
    public GamePhase PausedPhase { get; set; }
    public long PhaseStartedAtMs { get; set; }
    public long PhaseEndsAtMs { get; set; }
    public long PausedRemainingMs { get; set; }
    public long HostDisconnectedAtMs { get; set; }

    public int Round { get; set; }
    public int NextJoinOrder { get; set; }
    public List<PlayerState> Players { get; set; } = new();
    public RoundState? Current { get; set; }
    public RoundSummaryView? LastRound { get; set; }
    public List<RoundSummaryView> History { get; set; } = new();
    public List<ActivityEntry> Activity { get; set; } = new();
    public List<RuleReport> Reports { get; set; } = new();
    public Dictionary<string, int> SeekerTurns { get; set; } = new();
    public int ModeRotationIndex { get; set; }
    /// <summary>Set once the final standings were written to statistics.</summary>
    public bool MatchRecorded { get; set; }
    public string ChampionId { get; set; } = "";

    public PlayerState? Find(string id) => Players.Find(p => p.Id == id);

    public IEnumerable<PlayerState> Participants => Players.Where(p => !p.Observer);
}

public sealed class PlayerState
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProfileHash { get; set; } = "";
    public string IdentityHash { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public bool IsBot { get; set; }
    /// <summary>Joined to watch; never assigned a playing role.</summary>
    public bool Observer { get; set; }
    public bool StatsConsent { get; set; }
    public bool PublicLeaderboard { get; set; }
    public int JoinOrder { get; set; }
    public bool Ready { get; set; }
    public bool Connected { get; set; } = true;
    public long DisconnectedAtMs { get; set; }
    public long LastSeq { get; set; }
    public bool SharesPosition { get; set; }

    /// <summary>Host's manual pick for the next role assignment (Manual mode).</summary>
    public PlayerRole PreferredRole { get; set; }
    public PlayerRole Role { get; set; }
    public PlayerRole StartRole { get; set; }
    public PlayerStatus Status { get; set; }
    public int Lives { get; set; }
    public int TempLives { get; set; }
    public bool Shield { get; set; }
    public long ImmuneUntilMs { get; set; }
    public long CatchCooldownUntilMs { get; set; }
    public long HintReadyAtMs { get; set; }
    public long ZoneHintReadyAtMs { get; set; }
    public long ClueReadyAtMs { get; set; }
    public long ClueRequestReadyAtMs { get; set; }
    public bool CluesRequested { get; set; }
    public int GuessesUsed { get; set; }
    public long CaughtAtMs { get; set; }
    public bool InSardineGroup { get; set; }
    public long ConvertedAtMs { get; set; }

    // Per round counters
    public int RoundPoints { get; set; }
    public int Catches { get; set; }
    public long FastestCatchMs { get; set; }
    public int ChallengesCompleted { get; set; }
    public int ChaosBenefits { get; set; }
    public int Escapes { get; set; }
    public bool WasCaughtThisRound { get; set; }

    // Match (tournament) totals
    public int Score { get; set; }
    public int TotalCatches { get; set; }
    public int RoundWins { get; set; }
    public long TotalSurvivalMs { get; set; }
}

public sealed class RoundState
{
    public int Number { get; set; }
    public GameModeId Mode { get; set; }
    public long HidingStartedAtMs { get; set; }
    public long SeekingStartedAtMs { get; set; }
    public long EndedAtMs { get; set; }
    public List<CatchRecord> Catches { get; set; } = new();
    public List<ClueEntry> Clues { get; set; } = new();
    public List<ChaosInstance> Chaos { get; set; } = new();
    public Dictionary<string, long> ChaosCooldownUntil { get; set; } = new();
    public List<string> ChaosFired { get; set; } = new();
    public long NextChaosAtMs { get; set; }
    public long NextTimedClueAtMs { get; set; }
    public bool DoubleTrouble { get; set; }
    public long BlindHunterUntilMs { get; set; }
    public long HotPursuitUntilMs { get; set; }
    public List<long> HotColdUses { get; set; } = new();
    public Dictionary<string, HintResultView> Hints { get; set; } = new();
    public string FirstCaughtId { get; set; } = "";
    public string SardineId { get; set; } = "";
    public int InitialHiders { get; set; }
    public bool SuddenDeath { get; set; }
    public int ChaosChallengesCompleted { get; set; }
    public Dictionary<string, long> LongestStillMs { get; set; } = new();
}

public sealed class CatchRecord
{
    public string Id { get; set; } = "";
    public string SeekerId { get; set; } = "";
    public string HiderId { get; set; } = "";
    public CatchState State { get; set; }
    public long CreatedAtMs { get; set; }
    public long ExpiresAtMs { get; set; }
    public long ResolvedAtMs { get; set; }
    public bool? DistanceOk { get; set; }
    public string Note { get; set; } = "";
}

public sealed class ChaosInstance
{
    public string InstanceId { get; set; } = "";
    public string EventId { get; set; } = "";
    public long StartedAtMs { get; set; }
    public long EndsAtMs { get; set; }
    public List<string> Affected { get; set; } = new();
    public List<string> Completed { get; set; } = new();
    public List<string> Failed { get; set; } = new();
    public bool Resolved { get; set; }
    /// <summary>Event-specific detail, e.g. the emote for Meow for Mercy or the checkpoint name.</summary>
    public string Detail { get; set; } = "";
    public bool Fake { get; set; }
}

public sealed class ClueEntry
{
    public long AtMs { get; set; }
    public string FromId { get; set; } = "";
    public string Text { get; set; } = "";
    public HintKind Kind { get; set; } = HintKind.Clue;
}

public sealed class ActivityEntry
{
    public long AtMs { get; set; }
    public string Text { get; set; } = "";
    public ActivityVisibility Visibility { get; set; }
    /// <summary>For <see cref="ActivityVisibility.Player"/>: who may see it.</summary>
    public List<string> PlayerIds { get; set; } = new();
}

public sealed class RuleReport
{
    public long AtMs { get; set; }
    public string PlayerId { get; set; } = "";
    public string Rule { get; set; } = "";
}
