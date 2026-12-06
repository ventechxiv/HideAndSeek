namespace HideAndSeek.Protocol;

/// <summary>
/// Everything one player is allowed to know about the room. Built per player by the server;
/// never contains positions, other players' private clues, or roles the viewer may not see.
/// </summary>
public sealed class RoomView
{
    public long Version { get; set; }
    public long ServerTimeMs { get; set; }
    public string RoomCode { get; set; } = "";
    public string HostId { get; set; } = "";
    public string YouId { get; set; } = "";
    public bool IsHost { get; set; }
    public bool Locked { get; set; }
    public GamePhase Phase { get; set; }
    /// <summary>The phase that was interrupted when <see cref="Phase"/> is Paused.</summary>
    public GamePhase PausedPhase { get; set; }
    public long PhaseStartedAtMs { get; set; }
    /// <summary>0 = phase has no timer.</summary>
    public long PhaseEndsAtMs { get; set; }
    public long PausedRemainingMs { get; set; }
    public int Round { get; set; }
    public int TotalRounds { get; set; }
    public GameModeId Mode { get; set; }
    public MatchSettings Settings { get; set; } = new();
    public RulesetClass Ruleset { get; set; }
    public List<PlayerView> Players { get; set; } = new();
    public int HidersLeft { get; set; }
    public int SeekerCount { get; set; }
    public SelfView You { get; set; } = new();
    public List<ChaosView> ActiveChaos { get; set; } = new();
    public List<CatchView> Catches { get; set; } = new();
    public List<ActivityView> Activity { get; set; } = new();
    public List<ClueView> Clues { get; set; } = new();
    public HintResultView? LastHint { get; set; }
    public RoundSummaryView? LastRound { get; set; }
    public List<StandingView> Standings { get; set; } = new();
    public List<RuleReportView> RuleReports { get; set; } = new();
    public bool SimulationEnabled { get; set; }
}

public sealed class PlayerView
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsHost { get; set; }
    public bool IsBot { get; set; }
    public bool Ready { get; set; }
    public bool Connected { get; set; }
    /// <summary>Unassigned when the viewer may not know this player's role.</summary>
    public PlayerRole Role { get; set; }
    public PlayerStatus Status { get; set; }
    public int Score { get; set; }
    /// <summary>-1 when hidden from the viewer.</summary>
    public int Lives { get; set; } = -1;
    public bool SharesPosition { get; set; }
    /// <summary>Joined to watch (never assigned a playing role).</summary>
    public bool Watching { get; set; }
}

public sealed class SelfView
{
    public PlayerRole Role { get; set; }
    public PlayerStatus Status { get; set; }
    public int Lives { get; set; }
    public int Score { get; set; }
    public string Objective { get; set; } = "";
    public long ImmuneUntilMs { get; set; }
    public long CatchCooldownUntilMs { get; set; }
    public long HintReadyAtMs { get; set; }
    public bool CanRequestHint { get; set; }
    /// <summary>-1 = unlimited.</summary>
    public int GuessesLeft { get; set; } = -1;
    public bool Shielded { get; set; }
    public bool CluesRequested { get; set; }
    /// <summary>Sardines: you have found the hiding spot and are now hiding with the group.</summary>
    public bool InSardineGroup { get; set; }
    public List<string> SardineGroup { get; set; } = new();
}

public sealed class ChaosView
{
    public string InstanceId { get; set; } = "";
    public string EventId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string AffectedText { get; set; } = "";
    public bool AffectsYou { get; set; }
    public bool NeedsYourConfirmation { get; set; }
    public bool YouCompleted { get; set; }
    public long StartedAtMs { get; set; }
    public long EndsAtMs { get; set; }
    public int Reward { get; set; }
    public int Penalty { get; set; }
    public string SoundId { get; set; } = "";
}

public sealed class CatchView
{
    public string Id { get; set; } = "";
    public string SeekerId { get; set; } = "";
    public string SeekerName { get; set; } = "";
    public string HiderId { get; set; } = "";
    public string HiderName { get; set; } = "";
    public CatchState State { get; set; }
    public long CreatedAtMs { get; set; }
    public long ExpiresAtMs { get; set; }
    /// <summary>null = not checked (no consent), true/false = within/outside the catch distance.</summary>
    public bool? DistanceOk { get; set; }
    public string Note { get; set; } = "";
}

public sealed class ActivityView
{
    public long AtMs { get; set; }
    public string Text { get; set; } = "";
}

public sealed class ClueView
{
    public long AtMs { get; set; }
    public string From { get; set; } = "";
    public string Text { get; set; } = "";
    public HintKind Kind { get; set; }
}

public sealed class HintResultView
{
    public long AtMs { get; set; }
    public HintKind Kind { get; set; }
    public ProximityBand? Band { get; set; }
    public string Text { get; set; } = "";
}

public sealed class RuleReportView
{
    public long AtMs { get; set; }
    public string PlayerId { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string Rule { get; set; } = "";
}

public sealed class RoundSummaryView
{
    public int Round { get; set; }
    public GameModeId Mode { get; set; }
    public string Winner { get; set; } = "";
    public string Reason { get; set; } = "";
    public long DurationMs { get; set; }
    public List<PlayerRoundResult> Results { get; set; } = new();
    public List<AwardView> Awards { get; set; } = new();
    public int ChaosEventsFired { get; set; }
    public int ChaosChallengesCompleted { get; set; }
}

public sealed class PlayerRoundResult
{
    public string PlayerId { get; set; } = "";
    public string Name { get; set; } = "";
    public PlayerRole StartRole { get; set; }
    public PlayerRole EndRole { get; set; }
    public bool Won { get; set; }
    public long SurvivalMs { get; set; }
    public int Catches { get; set; }
    public long FastestCatchMs { get; set; }
    public int Points { get; set; }
    public int ChallengesCompleted { get; set; }
    public bool WasCaught { get; set; }
}

public sealed class AwardView
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class StandingView
{
    public int Rank { get; set; }
    public string PlayerId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Points { get; set; }
    public int Catches { get; set; }
    public int RoundWins { get; set; }
    public long SurvivalMs { get; set; }
}

public sealed class Notice
{
    public NoticeKind Kind { get; set; }
    public string Text { get; set; } = "";
    public string SoundId { get; set; } = "";
}
