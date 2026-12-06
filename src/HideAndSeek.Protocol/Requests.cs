namespace HideAndSeek.Protocol;

public static class ProtocolInfo
{
    /// <summary>Bumped on breaking hub changes. The server refuses older clients with a readable message.</summary>
    public const int Version = 1;
    public const string HubPath = "/hub";
    public const int MaxNameLength = 24;
    public const int MaxClueLength = 140;
    public const int MaxPlayersHardLimit = 48;
}

public sealed class CreateRoomRequest
{
    public int ProtocolVersion { get; set; } = ProtocolInfo.Version;
    public string DisplayName { get; set; } = "";
    public string ProfileKey { get; set; } = "";
    public MatchSettings? Settings { get; set; }
    /// <summary>Opt-in: store this player's results for leaderboards and history.</summary>
    public bool ShareStats { get; set; }
    /// <summary>Opt-in: appear on the all-time board (requires ShareStats).</summary>
    public bool PublicLeaderboard { get; set; }
}

public sealed class JoinRoomRequest
{
    public int ProtocolVersion { get; set; } = ProtocolInfo.Version;
    public string RoomCode { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ProfileKey { get; set; } = "";
    public bool AsSpectator { get; set; }
    public bool ShareStats { get; set; }
    public bool PublicLeaderboard { get; set; }
}

public sealed class JoinResult
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public string Token { get; set; } = "";
    public string PlayerId { get; set; } = "";
    public string RoomCode { get; set; } = "";
    /// <summary>Salt for the name@world identity hash (see ARCHITECTURE §5).</summary>
    public string IdentitySalt { get; set; } = "";

    public static JoinResult Fail(string error) => new() { Ok = false, Error = error };
}

public sealed class CommandResult
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";

    public static readonly CommandResult Success = new() { Ok = true };
    public static CommandResult Fail(string error) => new() { Ok = false, Error = error };
}

/// <summary>Own position, only sent with opt-in. Never relayed to other clients.</summary>
public sealed class PositionReport
{
    public uint TerritoryId { get; set; }
    public uint WorldId { get; set; }
    public uint Instance { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

public enum HostAction
{
    StartMatch,
    Pause,
    Resume,
    RestartRound,
    Cancel,
    NextRound,
    EndRound,
    ReturnToLobby,
    Kick,
    TransferHost,
    AssignRole,
    AdjustScore,
    ResolveCatch,
    TriggerChaos,
    EndChaos,
    SetLocked,
    RotateCode,
    MarkPrizeDelivered,
    ResolveChallenge,
    AddBot,
    BotsReady,
}

public sealed class HostCommand
{
    public HostAction Action { get; set; }
    public string TargetPlayerId { get; set; } = "";
    public int Value { get; set; }
    public string Text { get; set; } = "";
    public PlayerRole Role { get; set; }
    public bool Flag { get; set; }
}

public enum PlayerAction
{
    SetReady,
    RequestCatch,
    RespondCatch,
    SubmitClue,
    RequestHint,
    ConfirmChallenge,
    Spectate,
    ReportRule,
    SetPositionSharing,
    SetName,
}

public sealed class PlayerCommand
{
    /// <summary>Per-player increasing number. Duplicates and stale numbers are ignored.</summary>
    public long Seq { get; set; }
    public PlayerAction Action { get; set; }
    public bool Flag { get; set; }
    public string TargetPlayerId { get; set; } = "";
    /// <summary>Hash of the targeted character (catch by in-game target).</summary>
    public string TargetIdentity { get; set; } = "";
    public string Text { get; set; } = "";
    public HintKind HintKind { get; set; }
}

public enum LeaderboardScope
{
    Room,
    Personal,
    AllTime,
}

public sealed class LeaderboardQuery
{
    public LeaderboardScope Scope { get; set; }
    public GameModeId? Mode { get; set; }
    public RulesetClass? Ruleset { get; set; }
    public string ProfileKey { get; set; } = "";
}

public sealed class LeaderboardEntry
{
    public int Rank { get; set; }
    public string Name { get; set; } = "";
    public int Games { get; set; }
    public int Wins { get; set; }
    public int SeekerWins { get; set; }
    public int HiderWins { get; set; }
    public int Catches { get; set; }
    public long LongestSurvivalMs { get; set; }
    public long AverageSurvivalMs { get; set; }
    public long FastestCatchMs { get; set; }
    public int ChaosCompleted { get; set; }
    public int CurrentStreak { get; set; }
    public int LongestStreak { get; set; }
    public int TournamentWins { get; set; }
    public int Awards { get; set; }
    public int Points { get; set; }
}

public sealed class MatchHistoryEntry
{
    public long EndedAtMs { get; set; }
    public string RoomCode { get; set; } = "";
    public GameModeId Mode { get; set; }
    public RulesetClass Ruleset { get; set; }
    public string PresetName { get; set; } = "";
    public int Round { get; set; }
    public string Winner { get; set; } = "";
    public bool YouWon { get; set; }
    public PlayerRole YourRole { get; set; }
    public int YourPoints { get; set; }
    public string Awards { get; set; } = "";
}

/// <summary>Names of the hub methods (server side) and client callbacks, kept in one place.</summary>
public static class HubNames
{
    public const string CreateRoom = nameof(CreateRoom);
    public const string JoinRoom = nameof(JoinRoom);
    public const string Resume = nameof(Resume);
    public const string Leave = nameof(Leave);
    public const string SetIdentity = nameof(SetIdentity);
    public const string Player = nameof(Player);
    public const string Host = nameof(Host);
    public const string UpdateSettings = nameof(UpdateSettings);
    public const string ReportPosition = nameof(ReportPosition);
    public const string Ping = nameof(Ping);
    public const string GetLeaderboard = nameof(GetLeaderboard);
    public const string GetHistory = nameof(GetHistory);
    public const string ExportMyData = nameof(ExportMyData);
    public const string DeleteMyData = nameof(DeleteMyData);
    public const string SetStatsConsent = nameof(SetStatsConsent);

    public const string OnView = nameof(OnView);
    public const string OnNotice = nameof(OnNotice);
    public const string OnRemoved = nameof(OnRemoved);
}
