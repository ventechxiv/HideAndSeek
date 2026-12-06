using HideAndSeek.Protocol;
using static HideAndSeek.Protocol.GameModeId;

namespace HideAndSeek.Core.Chaos;

/// <summary>How an event's challenge is judged. Movement/emotes cannot be verified for other players, so people or the host decide.</summary>
public enum ChallengeKind
{
    /// <summary>No challenge: the event only changes the game (shield, conversion, double points…).</summary>
    None,
    /// <summary>Affected players press "Done" before the timer ends, otherwise it fails. Host can overrule.</summary>
    SelfConfirm,
    /// <summary>"Don't do X" challenges: completed at the end unless the host marks a player as failed.</summary>
    Honor,
    /// <summary>Completed by submitting a clue while the event runs.</summary>
    ClueSubmitted,
}

[Flags]
public enum ChaosCondition
{
    None = 0,
    RequiresCheckpoint = 1,
    RequiresCaughtHider = 2,
    RequiresTwoHiders = 4,
    RequiresLocationHints = 8,
    RequiresRevivalMode = 16,
    RequiresFewHiders = 32,
    RequiresRelocationMode = 64,
}

public enum ChaosEffect
{
    Challenge,
    Betrayal,
    LuckyPaw,
    NineLives,
    DoubleTrouble,
    BlindHunter,
    HotPursuit,
    SecondChance,
    FalseAlarm,
    SuddenDeath,
}

/// <summary>One data-driven chaos event. Add new events by adding a definition; the engine is generic.</summary>
public sealed record ChaosEventDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string NeutralName { get; init; }
    public required string Description { get; init; }
    public required string Notification { get; init; }
    public IReadOnlyList<GameModeId> Modes { get; init; } = AllModesExceptSardines;
    public PlayerRole AffectedRole { get; init; } = PlayerRole.Hider;
    /// <summary>How many players are picked when targeting selected players (Everyone = all of the role).</summary>
    public int Targets { get; init; } = 1;
    /// <summary>Always targets everyone of the role regardless of the host's targeting setting.</summary>
    public bool AlwaysEveryone { get; init; }
    public int Weight { get; init; } = 10;
    public int DurationSeconds { get; init; } = 30;
    public int CooldownSeconds { get; init; } = 120;
    public int MinPlayers { get; init; } = 2;
    public ChaosCondition Conditions { get; init; }
    public IReadOnlyList<string> ConflictsWith { get; init; } = [];
    public ChallengeKind Challenge { get; init; }
    public ChaosEffect Effect { get; init; } = ChaosEffect.Challenge;
    public int Reward { get; init; }
    public int Penalty { get; init; }
    /// <summary>Counts toward the Lucky Kitty award for the affected player.</summary>
    public bool Beneficial { get; init; }
    /// <summary>Hide affected names from seekers and spectators.</summary>
    public bool SecretTargets { get; init; }
    /// <summary>Game chat sound effect number (1–16), 0 = none.</summary>
    public int Sound { get; init; } = 7;

    public static readonly IReadOnlyList<GameModeId> AllModes = [Classic, HideAndSneak, KittyInfection, Sardines, HideInPlainSight, KittyChaos];
    public static readonly IReadOnlyList<GameModeId> AllModesExceptSardines = [Classic, HideAndSneak, KittyInfection, HideInPlainSight, KittyChaos];
}

public static class ChaosCatalog
{
    public static readonly IReadOnlyList<string> Emotes =
        ["/dance", "/cheer", "/wave", "/clap", "/bow", "/joy", "/beckon", "/lookout", "/panic", "/surprised", "/huh", "/pose"];

    public static readonly IReadOnlyList<ChaosEventDefinition> All =
    [
        new()
        {
            Id = "floor_is_lava", Name = "The Floor Is Lava", NeutralName = "Forced Relocation",
            Description = "Leave your current hiding spot and find a new one before the timer ends.",
            Notification = "The floor is lava! Selected hiders must relocate.",
            Modes = [HideAndSneak, KittyChaos, HideInPlainSight, KittyInfection], Conditions = ChaosCondition.RequiresRelocationMode,
            DurationSeconds = 45, CooldownSeconds = 150, Challenge = ChallengeKind.SelfConfirm, Reward = 25, Penalty = 10,
            ConflictsWith = ["silent_paws", "kitty_stampede", "dinner_time"],
        },
        new()
        {
            Id = "curiosity", Name = "Curiosity Killed the Cat", NeutralName = "Jump Challenge",
            Description = "Jump three times before the timer expires!",
            Notification = "Curiosity Killed the Cat: selected hiders must jump three times.",
            DurationSeconds = 30, CooldownSeconds = 90, Challenge = ChallengeKind.SelfConfirm, Reward = 25, Penalty = 10,
            ConflictsWith = ["silent_paws"],
        },
        new()
        {
            Id = "meow_for_mercy", Name = "Meow for Mercy", NeutralName = "Emote Challenge",
            Description = "Perform the emote shown before the timer expires.",
            Notification = "Meow for Mercy: selected hiders must perform an emote.",
            DurationSeconds = 30, CooldownSeconds = 90, Challenge = ChallengeKind.SelfConfirm, Reward = 25, Penalty = 10,
            ConflictsWith = ["silent_paws"],
        },
        new()
        {
            Id = "cat_nap", Name = "Cat Nap", NeutralName = "Seeker Freeze",
            Description = "Seekers must stay completely still for 10 seconds.",
            Notification = "Cat Nap! Seekers must freeze for 10 seconds.",
            Modes = ChaosEventDefinition.AllModes, AffectedRole = PlayerRole.Seeker, AlwaysEveryone = true,
            DurationSeconds = 10, CooldownSeconds = 120, Challenge = ChallengeKind.Honor, Reward = 10, Penalty = 10,
            ConflictsWith = ["dinner_time", "hot_pursuit"],
        },
        new()
        {
            Id = "catnip_overdose", Name = "Catnip Overdose", NeutralName = "Keep Moving",
            Description = "Keep moving for 10 seconds without stopping.",
            Notification = "Catnip Overdose! Selected hiders must keep moving for 10 seconds.",
            DurationSeconds = 10, CooldownSeconds = 120, Challenge = ChallengeKind.Honor, Reward = 15, Penalty = 10,
            ConflictsWith = ["silent_paws"],
        },
        new()
        {
            Id = "dinner_time", Name = "Dinner Time", NeutralName = "Checkpoint Run",
            Description = "Travel to the checkpoint before the timer ends.",
            Notification = "Dinner Time! Everyone to the checkpoint!",
            Modes = ChaosEventDefinition.AllModes, AffectedRole = PlayerRole.Unassigned, AlwaysEveryone = true,
            Conditions = ChaosCondition.RequiresCheckpoint, DurationSeconds = 90, CooldownSeconds = 300, MinPlayers = 3,
            Challenge = ChallengeKind.SelfConfirm, Reward = 25, Penalty = 15,
            ConflictsWith = ["silent_paws", "cat_nap", "floor_is_lava", "kitty_stampede", "catnip_overdose"],
        },
        new()
        {
            Id = "betrayal", Name = "Betrayal", NeutralName = "Switch Sides",
            Description = "A hider switches sides and becomes a seeker.",
            Notification = "Betrayal! A hider has joined the seekers.",
            Modes = [Classic, HideAndSneak, HideInPlainSight, KittyChaos], Conditions = ChaosCondition.RequiresTwoHiders,
            DurationSeconds = 10, CooldownSeconds = 240, MinPlayers = 4, Effect = ChaosEffect.Betrayal, Weight = 6,
        },
        new()
        {
            Id = "lucky_paw", Name = "Lucky Paw", NeutralName = "Shield",
            Description = "A hider is protected from their next catch.",
            Notification = "A hider found a Lucky Paw.",
            DurationSeconds = 10, CooldownSeconds = 150, Effect = ChaosEffect.LuckyPaw, Beneficial = true, SecretTargets = true,
        },
        new()
        {
            Id = "final_meow", Name = "Final Meow", NeutralName = "Clue Demand",
            Description = "Remaining hiders must send a clue about their hiding spot.",
            Notification = "Final Meow! Every hider must give the seekers a clue.",
            Modes = ChaosEventDefinition.AllModes, AlwaysEveryone = true,
            DurationSeconds = 60, CooldownSeconds = 240, Challenge = ChallengeKind.ClueSubmitted, Reward = 10, Penalty = 20,
        },
        new()
        {
            Id = "kitty_stampede", Name = "Kitty Stampede", NeutralName = "Everyone Relocates",
            Description = "Every hider must change hiding spots.",
            Notification = "Kitty Stampede! All hiders must change spots.",
            Modes = [HideAndSneak, KittyChaos, HideInPlainSight, KittyInfection], Conditions = ChaosCondition.RequiresRelocationMode,
            AlwaysEveryone = true, DurationSeconds = 60, CooldownSeconds = 240, Challenge = ChallengeKind.SelfConfirm, Reward = 20, Penalty = 15,
            ConflictsWith = ["silent_paws", "floor_is_lava", "dinner_time"], Weight = 7,
        },
        new()
        {
            Id = "silent_paws", Name = "Silent Paws", NeutralName = "Hider Freeze",
            Description = "Hiders must stay completely still for 20 seconds.",
            Notification = "Silent Paws! Hiders must not move.",
            Modes = ChaosEventDefinition.AllModes, AlwaysEveryone = true,
            DurationSeconds = 20, CooldownSeconds = 150, Challenge = ChallengeKind.Honor, Reward = 10, Penalty = 15,
            ConflictsWith = ["floor_is_lava", "kitty_stampede", "catnip_overdose", "curiosity", "meow_for_mercy", "dinner_time"],
        },
        new()
        {
            Id = "double_trouble", Name = "Double Trouble", NeutralName = "Double Points",
            Description = "The next successful catch is worth double points.",
            Notification = "Double Trouble! The next catch scores double.",
            Modes = ChaosEventDefinition.AllModes, AffectedRole = PlayerRole.Seeker, AlwaysEveryone = true,
            DurationSeconds = 120, CooldownSeconds = 180, Effect = ChaosEffect.DoubleTrouble,
        },
        new()
        {
            Id = "blind_hunter", Name = "Blind Hunter", NeutralName = "Hint Blackout",
            Description = "Seekers cannot use hints for a while.",
            Notification = "Blind Hunter! Seeker hints are disabled for 60 seconds.",
            Modes = ChaosEventDefinition.AllModes, AffectedRole = PlayerRole.Seeker, AlwaysEveryone = true,
            DurationSeconds = 60, CooldownSeconds = 180, Effect = ChaosEffect.BlindHunter,
            ConflictsWith = ["hot_pursuit"],
        },
        new()
        {
            Id = "second_chance", Name = "Second Chance", NeutralName = "Revival",
            Description = "A caught hider returns to the game.",
            Notification = "Second Chance! A caught hider is back in the game.",
            Modes = [Classic, HideAndSneak, HideInPlainSight, KittyChaos],
            Conditions = ChaosCondition.RequiresCaughtHider | ChaosCondition.RequiresRevivalMode,
            DurationSeconds = 10, CooldownSeconds = 240, Effect = ChaosEffect.SecondChance, Beneficial = true, Weight = 6,
        },
        new()
        {
            Id = "hot_pursuit", Name = "Hot Pursuit", NeutralName = "Hint Boost",
            Description = "Seekers get hot/cold hints much more often for a while.",
            Notification = "Hot Pursuit! Seeker hints recharge faster for 60 seconds.",
            Modes = ChaosEventDefinition.AllModes, AffectedRole = PlayerRole.Seeker, AlwaysEveryone = true,
            Conditions = ChaosCondition.RequiresLocationHints,
            DurationSeconds = 60, CooldownSeconds = 180, Effect = ChaosEffect.HotPursuit,
            ConflictsWith = ["blind_hunter", "cat_nap"],
        },
        new()
        {
            Id = "false_alarm", Name = "False Alarm", NeutralName = "False Alarm",
            Description = "Nothing happens. Probably.",
            Notification = "", Modes = ChaosEventDefinition.AllModes, AffectedRole = PlayerRole.Unassigned, AlwaysEveryone = true,
            DurationSeconds = 8, CooldownSeconds = 180, Effect = ChaosEffect.FalseAlarm, Weight = 4,
        },
        new()
        {
            Id = "nine_lives", Name = "Nine Lives", NeutralName = "Extra Life",
            Description = "A hider gains an extra life for the rest of the round.",
            Notification = "Nine Lives! A hider gained an extra life.",
            DurationSeconds = 10, CooldownSeconds = 180, Effect = ChaosEffect.NineLives, Beneficial = true, SecretTargets = true,
        },
        new()
        {
            Id = "last_kitty_standing", Name = "Last Kitty Standing", NeutralName = "Sudden Death",
            Description = "Sudden death: the remaining hiders must survive the final countdown.",
            Notification = "Last Kitty Standing! Sudden death begins.",
            Modes = [Classic, HideAndSneak, HideInPlainSight, KittyChaos, KittyInfection], AlwaysEveryone = true,
            Conditions = ChaosCondition.RequiresFewHiders, DurationSeconds = 10, CooldownSeconds = 9999,
            Effect = ChaosEffect.SuddenDeath, Weight = 15, Sound = 11,
        },
    ];

    public static readonly IReadOnlyList<string> FalseAlarmTexts =
    [
        "Mandatory Nap Time! …just kidding.",
        "A wild Moogle has stolen everyone's catnip! (It gave it back.)",
        "Everyone must immediately become a cat. Oh wait, you already are.",
        "Seekers' eyes are now 12% more sparkly. No other effect.",
        "Breaking: the floor is NOT lava. Carry on.",
    ];

    public static ChaosEventDefinition? Find(string id) => All.FirstOrDefault(e => e.Id == id);
}
