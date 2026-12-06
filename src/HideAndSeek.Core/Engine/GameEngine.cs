using HideAndSeek.Core.Model;
using HideAndSeek.Core.Modes;
using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

/// <summary>
/// The authoritative game. Every change to a room goes through here: lobby, phases, catches, chaos, hints, scoring.
/// Not thread-safe: the server serializes access per room.
/// </summary>
public sealed partial class GameEngine
{
    public const long HostMigrationAfterMs = 30_000;
    private const int MaxActivity = 60;

    private readonly IClock clock;
    private readonly IRandomSource rng;
    private readonly List<OutgoingNotice> notices = new();

    public GameEngine(Room room, IClock clock, IRandomSource rng)
    {
        Room = room;
        this.clock = clock;
        this.rng = rng;
    }

    public Room Room { get; }
    public PositionCache Positions { get; } = new();
    public bool SimulationEnabled { get; init; }
    /// <summary>Raised when a match round finished, for statistics.</summary>
    public event Action<GameEngine, RoundSummaryView>? RoundCompleted;
    public event Action<GameEngine>? MatchCompleted;

    private long Now => clock.NowMs;
    public long NowMs => clock.NowMs;
    private IGameMode Mode => GameModes.Get(Room.Current?.Mode ?? Room.Settings.Mode);
    public IGameMode CurrentMode => Mode;

    public static GameEngine Create(string code, MatchSettings settings, IClock clock, IRandomSource rng, bool simulation = false)
    {
        SettingsValidator.Normalize(settings);
        var room = new Room
        {
            Code = code,
            IdentitySalt = Ids.NewSecret(),
            CreatedAtMs = clock.NowMs,
            LastActivityMs = clock.NowMs,
            Settings = settings,
            Phase = GamePhase.Lobby,
            PhaseStartedAtMs = clock.NowMs,
        };
        return new GameEngine(room, clock, rng) { SimulationEnabled = simulation };
    }

    public List<OutgoingNotice> DrainNotices()
    {
        var copy = notices.ToList();
        notices.Clear();
        return copy;
    }

    internal ModeContext Ctx() => new(Room, Room.Current ?? new RoundState(), rng, Now);

    private void Changed()
    {
        Room.Version++;
        Room.LastActivityMs = Now;
    }

    private void Log(string text, ActivityVisibility visibility = ActivityVisibility.Public, params string[] playerIds)
    {
        Room.Activity.Add(new ActivityEntry { AtMs = Now, Text = text, Visibility = visibility, PlayerIds = playerIds.ToList() });
        if (Room.Activity.Count > MaxActivity) Room.Activity.RemoveRange(0, Room.Activity.Count - MaxActivity);
    }

    private void Notify(Audience audience, string text, NoticeKind kind = NoticeKind.Info, string playerId = "", string sound = "") =>
        notices.Add(new OutgoingNotice(audience, playerId, new Notice { Kind = kind, Text = text, SoundId = sound }));

    private void Transition(GamePhase to, int seconds)
    {
        if (!PhaseMachine.CanTransition(Room.Phase, to)) throw new InvalidTransitionException(Room.Phase, to);
        Room.Phase = to;
        Room.PhaseStartedAtMs = Now;
        Room.PhaseEndsAtMs = seconds > 0 ? Now + seconds * 1000L : 0;
        Changed();
    }

    private bool IsHost(string playerId) => Room.HostId == playerId;

    // ───────────────────────── Lobby ─────────────────────────

    public EngineResult AddPlayer(string name, string profileHash, bool asSpectator, bool isBot, out PlayerState? player)
    {
        player = null;
        var error = TextRules.ValidateName(name, out var clean);
        if (error != null) return EngineResult.Fail(error);
        if (Room.Locked && !isBot) return EngineResult.Fail("This lobby is locked by the host.");

        var s = Room.Settings.Players;
        var inMatch = Room.Phase is not (GamePhase.Lobby or GamePhase.Completed or GamePhase.Cancelled);
        var observer = asSpectator;
        if (!observer && inMatch && !s.AllowLateJoin)
        {
            if (!s.AllowSpectators) return EngineResult.Fail("A match is running and the host does not allow late joining.");
            observer = true;
        }
        if (observer && !s.AllowSpectators && Room.Players.Count > 0) return EngineResult.Fail("The host does not allow spectators.");
        if (!observer && Room.Participants.Count() >= s.MaxPlayers)
        {
            if (!s.AllowSpectators) return EngineResult.Fail("The lobby is full.");
            observer = true;
        }
        if (Room.Players.Count >= ProtocolInfo.MaxPlayersHardLimit) return EngineResult.Fail("The lobby is full.");

        var unique = clean;
        for (var n = 2; Room.Players.Any(p => string.Equals(p.Name, unique, StringComparison.OrdinalIgnoreCase)); n++)
            unique = TextRules.Clean(clean, ProtocolInfo.MaxNameLength - 3) + " " + n;

        player = new PlayerState
        {
            Id = Ids.NewId(),
            Name = unique,
            ProfileHash = profileHash,
            IsBot = isBot,
            Observer = observer,
            JoinOrder = Room.NextJoinOrder++,
            Role = inMatch ? PlayerRole.Spectator : PlayerRole.Unassigned,
            Status = inMatch ? PlayerStatus.Spectating : PlayerStatus.Active,
            Connected = true,
        };
        Room.Players.Add(player);
        if (string.IsNullOrEmpty(Room.HostId) && !isBot) Room.HostId = player.Id;
        Log(observer ? $"{player.Name} is watching." : $"{player.Name} joined.");
        Changed();
        return EngineResult.Success;
    }

    public EngineResult RemovePlayer(string playerId, string reason)
    {
        var p = Room.Find(playerId);
        if (p == null) return EngineResult.Fail("That player is not in this lobby.");
        Room.Players.Remove(p);
        Positions.Forget(playerId);
        if (Room.Current != null)
        {
            foreach (var c in Room.Current.Catches.Where(c => c.State is CatchState.Pending or CatchState.Disputed && (c.HiderId == playerId || c.SeekerId == playerId)))
            {
                c.State = CatchState.Cancelled;
                c.ResolvedAtMs = Now;
            }
        }
        Log($"{p.Name} {reason}.");
        if (IsHost(playerId)) MigrateHost("the host left");
        Changed();
        if (PhaseMachine.IsHunting(Room.Phase)) CheckRoundEnd(allSeekersGoneMessage: true);
        return EngineResult.Success;
    }

    public void SetConnected(string playerId, bool connected)
    {
        var p = Room.Find(playerId);
        if (p == null || p.Connected == connected) return;
        p.Connected = connected;
        p.DisconnectedAtMs = connected ? 0 : Now;
        if (!connected) Positions.Forget(playerId);
        if (IsHost(playerId)) Room.HostDisconnectedAtMs = connected ? 0 : Now;
        Log(connected ? $"{p.Name} reconnected." : $"{p.Name} disconnected.");
        Changed();
    }

    public EngineResult SetIdentity(string playerId, string identityHash)
    {
        var p = Room.Find(playerId);
        if (p == null) return EngineResult.Fail("Not in this lobby.");
        if (identityHash.Length != 64 || !identityHash.All(Uri.IsHexDigit)) return EngineResult.Fail("Invalid identity.");
        p.IdentityHash = identityHash.ToUpperInvariant();
        return EngineResult.Success;
    }

    private void MigrateHost(string why)
    {
        var next = Room.Players.Where(p => !p.IsBot && p.Connected).OrderBy(p => p.JoinOrder).FirstOrDefault()
                   ?? Room.Players.Where(p => !p.IsBot).OrderBy(p => p.JoinOrder).FirstOrDefault();
        Room.HostId = next?.Id ?? "";
        Room.HostDisconnectedAtMs = next is { Connected: false } ? Now : 0;
        if (next != null)
        {
            Log($"{next.Name} is now the host ({why}).");
            Notify(Audience.Player, "You are now the host.", NoticeKind.Info, next.Id);
        }
    }

    public EngineResult UpdateSettings(string actorId, MatchSettings settings)
    {
        if (!IsHost(actorId)) return EngineResult.Fail("Only the host can change the rules.");
        if (PhaseMachine.IsRoundActive(Room.Phase) || Room.Phase == GamePhase.Paused)
            return EngineResult.Fail("Rules can be changed between rounds, not during one.");
        SettingsMigrator.Migrate(settings);
        var problems = SettingsValidator.Normalize(settings);
        Room.Settings = settings;
        Log("The host updated the rules.");
        Changed();
        return problems.Count == 0 ? EngineResult.Success : EngineResult.Fail("Saved with adjustments: " + string.Join("; ", problems));
    }

    // ───────────────────────── Player commands ─────────────────────────

    public EngineResult ApplyPlayer(string playerId, PlayerCommand cmd)
    {
        var p = Room.Find(playerId);
        if (p == null) return EngineResult.Fail("You are not in this lobby.");
        if (cmd.Seq != 0)
        {
            if (cmd.Seq <= p.LastSeq) return EngineResult.Success; // duplicate or stale retry: already applied
            p.LastSeq = cmd.Seq;
        }

        var result = cmd.Action switch
        {
            PlayerAction.SetReady => SetReady(p, cmd.Flag),
            PlayerAction.RequestCatch => RequestCatch(p, cmd.TargetPlayerId, cmd.TargetIdentity),
            PlayerAction.RespondCatch => RespondCatch(p, cmd.TargetPlayerId, cmd.Flag),
            PlayerAction.SubmitClue => SubmitClue(p, cmd.Text),
            PlayerAction.RequestHint => RequestHint(p, cmd.HintKind),
            PlayerAction.ConfirmChallenge => ConfirmChallenge(p, cmd.Text),
            PlayerAction.Spectate => SetSpectating(p, cmd.Flag),
            PlayerAction.ReportRule => ReportRule(p, cmd.Text),
            PlayerAction.SetPositionSharing => SetPositionSharing(p, cmd.Flag),
            PlayerAction.SetName => Rename(p, cmd.Text),
            _ => EngineResult.Fail("Unknown action."),
        };
        if (result.Ok) Changed();
        return result;
    }

    private EngineResult SetReady(PlayerState p, bool ready)
    {
        if (Room.Phase is not (GamePhase.Lobby or GamePhase.ReadyCheck or GamePhase.Completed or GamePhase.Cancelled))
            return EngineResult.Fail("Ready checks happen before a match.");
        if (p.Observer) return EngineResult.Fail("Spectators don't need to ready up. Switch to playing first.");
        p.Ready = ready;
        if (Room.Phase == GamePhase.ReadyCheck && Room.Participants.All(x => x.Ready)) BeginRound();
        return EngineResult.Success;
    }

    private EngineResult SetSpectating(PlayerState p, bool spectate)
    {
        if (Room.Phase is not (GamePhase.Lobby or GamePhase.Completed or GamePhase.Cancelled))
            return EngineResult.Fail("You can switch between playing and watching in the lobby.");
        if (spectate && !Room.Settings.Players.AllowSpectators) return EngineResult.Fail("The host does not allow spectators.");
        if (!spectate && Room.Participants.Count() >= Room.Settings.Players.MaxPlayers) return EngineResult.Fail("The lobby is full.");
        p.Observer = spectate;
        p.Ready = false;
        Log(spectate ? $"{p.Name} is now watching." : $"{p.Name} is now playing.");
        return EngineResult.Success;
    }

    private EngineResult Rename(PlayerState p, string name)
    {
        if (Room.Phase != GamePhase.Lobby) return EngineResult.Fail("Names can be changed in the lobby.");
        var error = TextRules.ValidateName(name, out var clean);
        if (error != null) return EngineResult.Fail(error);
        if (Room.Players.Any(x => x != p && string.Equals(x.Name, clean, StringComparison.OrdinalIgnoreCase)))
            return EngineResult.Fail("Someone in this lobby already uses that name.");
        Log($"{p.Name} is now called {clean}.");
        p.Name = clean;
        return EngineResult.Success;
    }

    private EngineResult ReportRule(PlayerState p, string rule)
    {
        var clean = TextRules.Clean(rule, 60);
        if (clean.Length == 0) return EngineResult.Fail("Empty report.");
        if (!PhaseMachine.IsRoundActive(Room.Phase)) return EngineResult.Success;
        var recent = Room.Reports.LastOrDefault(r => r.PlayerId == p.Id && r.Rule == clean);
        if (recent != null && Now - recent.AtMs < 30_000) return EngineResult.Success;
        Room.Reports.Add(new RuleReport { AtMs = Now, PlayerId = p.Id, Rule = clean });
        if (Room.Reports.Count > 50) Room.Reports.RemoveAt(0);
        Notify(Audience.Host, $"Possible rule issue: {p.Name} — {clean}", NoticeKind.Warning);
        return EngineResult.Success;
    }

    private EngineResult SetPositionSharing(PlayerState p, bool share)
    {
        p.SharesPosition = share;
        if (!share) Positions.Forget(p.Id);
        return EngineResult.Success;
    }

    public EngineResult ReportPosition(string playerId, PositionReport report)
    {
        var p = Room.Find(playerId);
        if (p == null || !p.SharesPosition) return EngineResult.Fail("Position sharing is off.");
        if (!PhaseMachine.IsRoundActive(Room.Phase) || p.Role is not (PlayerRole.Hider or PlayerRole.Seeker) || p.Status != PlayerStatus.Active)
            return EngineResult.Success; // silently ignored outside play
        Positions.Update(playerId, report, Now);
        return EngineResult.Success;
    }

    // ───────────────────────── Host commands ─────────────────────────

    public EngineResult ApplyHost(string actorId, HostCommand cmd)
    {
        if (!IsHost(actorId)) return EngineResult.Fail("Only the host can do that.");
        var target = string.IsNullOrEmpty(cmd.TargetPlayerId) ? null : Room.Find(cmd.TargetPlayerId);
        EngineResult result;
        try
        {
            result = cmd.Action switch
            {
                HostAction.StartMatch => StartMatch(),
                HostAction.Pause => Pause(),
                HostAction.Resume => Resume(),
                HostAction.RestartRound => RestartRound(),
                HostAction.Cancel => CancelMatch(),
                HostAction.NextRound => Skip(),
                HostAction.EndRound => HostEndRound(),
                HostAction.ReturnToLobby => ReturnToLobby(),
                HostAction.Kick => target == null ? NoTarget() : target.Id == actorId ? EngineResult.Fail("You can't kick yourself.") : RemovePlayer(target.Id, "was removed by the host"),
                HostAction.TransferHost => target == null || target.IsBot ? NoTarget() : TransferHost(target),
                HostAction.AssignRole => target == null ? NoTarget() : AssignRole(target, cmd.Role),
                HostAction.AdjustScore => target == null ? NoTarget() : AdjustScore(target, cmd.Value, cmd.Text),
                HostAction.ResolveCatch => ResolveCatch(cmd.Text, cmd.Flag),
                HostAction.TriggerChaos => TriggerChaosByHost(cmd.Text),
                HostAction.EndChaos => EndChaosByHost(cmd.Text),
                HostAction.SetLocked => SetLocked(cmd.Flag),
                HostAction.MarkPrizeDelivered => MarkPrize(cmd.Value, cmd.Flag),
                HostAction.ResolveChallenge => target == null ? NoTarget() : ResolveChallenge(target, cmd.Text, cmd.Flag),
                HostAction.AddBot => AddBot(),
                HostAction.BotsReady => BotsReady(),
                HostAction.RotateCode => EngineResult.Fail("Code rotation is handled by the server."),
                _ => EngineResult.Fail("Unknown host action."),
            };
        }
        catch (InvalidTransitionException ex)
        {
            result = EngineResult.Fail(ex.Message);
        }
        if (result.Ok) Changed();
        return result;
    }

    private static EngineResult NoTarget() => EngineResult.Fail("Pick a player first.");

    private EngineResult SetLocked(bool locked)
    {
        Room.Locked = locked;
        Log(locked ? "The host locked the lobby." : "The host unlocked the lobby.");
        return EngineResult.Success;
    }

    private EngineResult TransferHost(PlayerState target)
    {
        Room.HostId = target.Id;
        Room.HostDisconnectedAtMs = target.Connected ? 0 : Now;
        Log($"{target.Name} is now the host.");
        Notify(Audience.Player, "You are now the host.", NoticeKind.Info, target.Id);
        return EngineResult.Success;
    }

    private EngineResult AssignRole(PlayerState target, PlayerRole role)
    {
        if (role is not (PlayerRole.Hider or PlayerRole.Seeker or PlayerRole.Unassigned)) return EngineResult.Fail("Choose Hider, Seeker or Random.");
        if (Room.Phase is GamePhase.Lobby or GamePhase.Intermission or GamePhase.RoundResults or GamePhase.Completed or GamePhase.Cancelled or GamePhase.ReadyCheck)
        {
            target.PreferredRole = role;
            return EngineResult.Success;
        }
        if (Room.Phase is GamePhase.Preparation or GamePhase.Hiding && !target.Observer)
        {
            target.Role = role == PlayerRole.Unassigned ? PlayerRole.Hider : role;
            target.StartRole = target.Role;
            target.Status = PlayerStatus.Active;
            target.Lives = target.Role == PlayerRole.Hider ? Room.Settings.Players.Lives : 0;
            Log($"The host made {target.Name} a {target.Role.ToString().ToLowerInvariant()}.");
            return EngineResult.Success;
        }
        return EngineResult.Fail("Roles can be changed before seeking starts.");
    }

    private EngineResult AdjustScore(PlayerState target, int delta, string reason)
    {
        if (delta == 0 || Math.Abs(delta) > 1000) return EngineResult.Fail("Adjust by 1 to 1000 points.");
        var why = TextRules.Clean(reason, 60);
        AddPoints(target, delta);
        Log($"Host adjusted {target.Name}'s score by {delta:+#;-#}{(why.Length > 0 ? " (" + why + ")" : "")}.");
        return EngineResult.Success;
    }

    private EngineResult MarkPrize(int index, bool delivered)
    {
        var prizes = Room.Settings.Tournament.Prizes;
        if (index < 0 || index >= prizes.Count) return EngineResult.Fail("No such prize.");
        prizes[index].Delivered = delivered;
        return EngineResult.Success;
    }

    private void AddPoints(PlayerState p, int amount)
    {
        p.RoundPoints += amount;
        p.Score += amount;
    }
}
