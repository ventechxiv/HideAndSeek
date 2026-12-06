namespace HideAndSeek.Protocol;

/// <summary>Every host-configurable rule. Sent to clients, saved as presets, validated by the server.</summary>
public sealed class MatchSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string PresetName { get; set; } = "Casual";
    public GameModeId Mode { get; set; } = GameModeId.Classic;
    public TimingRules Timing { get; set; } = new();
    public PlayerRules Players { get; set; } = new();
    public MovementRules Movement { get; set; } = new();
    public CatchRules Catch { get; set; } = new();
    public HintRules Hints { get; set; } = new();
    public ChaosRules Chaos { get; set; } = new();
    public ScoringRules Scoring { get; set; } = new();
    public AwardRules Awards { get; set; } = new();
    public PlayArea Area { get; set; } = new();
    public TournamentRules Tournament { get; set; } = new();
}

public sealed class TimingRules
{
    public int PreparationSeconds { get; set; } = 10;
    public int HidingSeconds { get; set; } = 60;
    public int SeekingSeconds { get; set; } = 600;
    public int Rounds { get; set; } = 3;
    public int IntermissionSeconds { get; set; } = 30;
    public int RoundResultsSeconds { get; set; } = 20;
    public int ReadyCheckSeconds { get; set; } = 30;
    public int SuddenDeathSeconds { get; set; } = 120;
}

public sealed class PlayerRules
{
    public int MaxPlayers { get; set; } = 24;
    public int SeekerCount { get; set; } = 1;
    public SeekerSelection Assignment { get; set; } = SeekerSelection.Random;
    public bool HidersCanRelocate { get; set; }
    public int RelocationCooldownSeconds { get; set; }
    public int Lives { get; set; } = 1;
    public CaughtOutcome WhenCaught { get; set; } = CaughtOutcome.BecomeSpectator;
    public bool AllowLateJoin { get; set; }
    public bool AllowSpectators { get; set; } = true;
    public int DisconnectGraceSeconds { get; set; } = 90;
}

/// <summary>Voluntary rules. The plugin never blocks controls; it can only report possible violations.</summary>
public sealed class MovementRules
{
    public bool Mounts { get; set; }
    public bool Flying { get; set; }
    public bool Sprint { get; set; } = true;
    public bool Teleport { get; set; }
    public bool ZoneTransitions { get; set; }
    public bool IndoorHiding { get; set; } = true;
    public bool FurnitureHiding { get; set; } = true;
    public string Notes { get; set; } = "";
}

public sealed class CatchRules
{
    /// <summary>Hider must confirm (or host adjudicates). When false, a catch is confirmed immediately unless proximity validation fails.</summary>
    public bool RequireConfirmation { get; set; } = true;
    public int ConfirmTimeoutSeconds { get; set; } = 45;
    public int SeekerCooldownSeconds { get; set; } = 5;
    public int ImmunitySeconds { get; set; } = 15;
    /// <summary>Maximum catch distance in yalms, used only when both players opted into position sharing. 0 disables.</summary>
    public float MaxDistance { get; set; }
    /// <summary>0 = unlimited.</summary>
    public int MaxGuesses { get; set; }
    public int IncorrectGuessPenalty { get; set; } = 10;
}

public sealed class HintRules
{
    public HintLevel Level { get; set; } = HintLevel.Manual;
    /// <summary>Master switch for hot/cold and zone hints (both need opted-in positions).</summary>
    public bool LocationHints { get; set; }
    public int HotColdCooldownSeconds { get; set; } = 60;
    /// <summary>Room-wide cap per minute, so several seekers cannot triangulate together.</summary>
    public int HotColdRoomLimitPerMinute { get; set; } = 3;
    public float VeryHotWithin { get; set; } = 10;
    public float HotWithin { get; set; } = 25;
    public float WarmWithin { get; set; } = 50;
    public float ColdWithin { get; set; } = 100;
    /// <summary>0 = no timed clue requests.</summary>
    public int TimedClueIntervalSeconds { get; set; }
    public bool LastHiderAssistance { get; set; } = true;
}

public sealed class ChaosRules
{
    public bool Enabled { get; set; }
    public int MinIntervalSeconds { get; set; } = 30;
    public int MaxIntervalSeconds { get; set; } = 90;
    public int MaxSimultaneous { get; set; } = 2;
    public ChaosDifficulty Difficulty { get; set; } = ChaosDifficulty.Normal;
    public bool AllowRepeats { get; set; } = true;
    public ChaosTargetMode Targeting { get; set; } = ChaosTargetMode.SelectedPlayers;
    /// <summary>Hiders left at which Last Kitty Standing may trigger sudden death.</summary>
    public int SuddenDeathHiderThreshold { get; set; } = 1;
    /// <summary>Per-event overrides keyed by event id. Missing = catalog default.</summary>
    public Dictionary<string, ChaosEventOverride> Events { get; set; } = new();
}

public sealed class ChaosEventOverride
{
    public bool Enabled { get; set; } = true;
    /// <summary>Selection weight; null = catalog default.</summary>
    public int? Weight { get; set; }
}

public sealed class ScoringRules
{
    public int Catch { get; set; } = 50;
    public int SurvivalPerMinute { get; set; } = 10;
    public int RoundWin { get; set; } = 100;
    public int FinalHider { get; set; } = 50;
    public int SeekerWin { get; set; } = 75;
    public int HiderWin { get; set; } = 75;
    public int QuickCatchBonus { get; set; } = 25;
    public int QuickCatchWithinSeconds { get; set; } = 60;
    public int ChallengeComplete { get; set; } = 25;
    public int ChallengeFailed { get; set; } = 10;
    public int LeftArea { get; set; } = 15;
    public int RuleViolation { get; set; } = 25;
}

public sealed class AwardRules
{
    public bool Enabled { get; set; } = true;
    public bool ThemedNames { get; set; } = true;
    public List<string> Disabled { get; set; } = new();
}

public sealed class PlayArea
{
    /// <summary>0 = anywhere.</summary>
    public uint TerritoryId { get; set; }
    public string TerritoryName { get; set; } = "";
    /// <summary>0 = any world.</summary>
    public uint WorldId { get; set; }
    public BoundaryShape Shape { get; set; } = BoundaryShape.None;
    public float CenterX { get; set; }
    public float CenterZ { get; set; }
    public float Radius { get; set; } = 100;
    public float MinX { get; set; }
    public float MinZ { get; set; }
    public float MaxX { get; set; }
    public float MaxZ { get; set; }
    /// <summary>Optional vertical band (housing floors, multi-level zones). Both 0 = no limit.</summary>
    public float MinY { get; set; }
    public float MaxY { get; set; }
    public List<Checkpoint> Checkpoints { get; set; } = new();
    public List<uint> ExtraTerritories { get; set; } = new();
}

public sealed class Checkpoint
{
    public string Name { get; set; } = "";
    public uint TerritoryId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Radius { get; set; } = 8;
}

public sealed class TournamentRules
{
    /// <summary>Empty = every round uses <see cref="MatchSettings.Mode"/>.</summary>
    public List<GameModeId> ModeRotation { get; set; } = new();
    public bool RandomizeModes { get; set; }
    public bool RotateSeekers { get; set; } = true;
    public List<Prize> Prizes { get; set; } = new();
}

/// <summary>Records an intended reward only. Nothing is transferred automatically.</summary>
public sealed class Prize
{
    public int Place { get; set; } = 1;
    public string Description { get; set; } = "";
    public bool Delivered { get; set; }
}
