using HideAndSeek.Protocol;
using static HideAndSeek.Protocol.GamePhase;

namespace HideAndSeek.Core.Engine;

/// <summary>The explicit transition table. Anything not listed is refused.</summary>
public static class PhaseMachine
{
    private static readonly Dictionary<GamePhase, GamePhase[]> Allowed = new()
    {
        [Lobby] = [ReadyCheck, RoleAssignment, Cancelled],
        [ReadyCheck] = [RoleAssignment, Lobby, Paused, Cancelled],
        [RoleAssignment] = [Preparation, Cancelled],
        [Preparation] = [Hiding, Paused, RoleAssignment, Cancelled],
        [Hiding] = [Seeking, Paused, RoleAssignment, Cancelled],
        [Seeking] = [SuddenDeath, RoundResults, Paused, RoleAssignment, Cancelled],
        [SuddenDeath] = [RoundResults, Paused, RoleAssignment, Cancelled],
        [Paused] = [ReadyCheck, Preparation, Hiding, Seeking, SuddenDeath, RoundResults, Intermission, RoleAssignment, Cancelled],
        [RoundResults] = [Intermission, TournamentResults, Completed, RoleAssignment, Paused, Cancelled],
        [Intermission] = [RoleAssignment, Paused, Cancelled],
        [TournamentResults] = [Completed, Lobby],
        [Completed] = [Lobby],
        [Cancelled] = [Lobby],
    };

    public static bool CanTransition(GamePhase from, GamePhase to) =>
        Allowed.TryGetValue(from, out var targets) && Array.IndexOf(targets, to) >= 0;

    public static IReadOnlyList<GamePhase> TargetsOf(GamePhase from) => Allowed.TryGetValue(from, out var t) ? t : [];

    /// <summary>Phases with a running round (catches, chaos and hints are possible in some of them).</summary>
    public static bool IsRoundActive(GamePhase p) => p is Preparation or Hiding or Seeking or SuddenDeath;

    public static bool IsHunting(GamePhase p) => p is Seeking or SuddenDeath;

    public static bool CanPause(GamePhase p) => p is ReadyCheck or Preparation or Hiding or Seeking or SuddenDeath or RoundResults or Intermission;

    public static bool IsFinal(GamePhase p) => p is Completed or Cancelled;
}

public sealed class InvalidTransitionException(GamePhase from, GamePhase to)
    : InvalidOperationException($"Phase change {from} → {to} is not allowed.");
