namespace HideAndSeek.Protocol;

public enum GamePhase
{
    Lobby,
    ReadyCheck,
    RoleAssignment,
    Preparation,
    Hiding,
    Seeking,
    Paused,
    SuddenDeath,
    RoundResults,
    Intermission,
    TournamentResults,
    Completed,
    Cancelled,
}

public enum PlayerRole
{
    Unassigned,
    Hider,
    Seeker,
    Spectator,
}

public enum PlayerStatus
{
    /// <summary>In play (hider still hidden, or an active seeker).</summary>
    Active,
    /// <summary>Caught this round; what happens next depends on the mode.</summary>
    Caught,
    /// <summary>Watching (late joiner, caught player who became a spectator, or an observer).</summary>
    Spectating,
}

public enum GameModeId
{
    Classic,
    HideAndSneak,
    KittyInfection,
    Sardines,
    HideInPlainSight,
    KittyChaos,
}

public enum SeekerSelection
{
    Random,
    Manual,
    Rotate,
}

public enum CaughtOutcome
{
    BecomeSpectator,
    BecomeSeeker,
    StayOut,
}

public enum HintLevel
{
    Manual,
    Limited,
    Enabled,
}

public enum CatchState
{
    Pending,
    Confirmed,
    Disputed,
    Rejected,
    Cancelled,
}

public enum ProximityBand
{
    Freezing,
    Cold,
    Warm,
    Hot,
    VeryHot,
}

public enum HintKind
{
    HotCold,
    Zone,
    Clue,
}

public enum BoundaryShape
{
    None,
    Circle,
    Rectangle,
}

public enum ChaosTargetMode
{
    Everyone,
    SelectedPlayers,
}

public enum ChaosDifficulty
{
    Gentle,
    Normal,
    Wild,
}

public enum ActivityVisibility
{
    Public,
    Seekers,
    Hiders,
    Host,
    Player,
}

public enum NoticeKind
{
    Info,
    Success,
    Warning,
    Error,
    Chaos,
}

public enum RulesetClass
{
    Standard,
    Customized,
}
