using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Model;
using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;

namespace HideAndSeek.Tests;

/// <summary>A simulated match: one engine, a manual clock, named players. No FFXIV client needed.</summary>
internal sealed class Sim
{
    public ManualClock Clock { get; } = new();
    public GameEngine Engine { get; }
    public Room Room => Engine.Room;
    public Dictionary<string, PlayerState> P { get; } = new();
    private long seq = 1;

    public Sim(MatchSettings? settings = null, int players = 4, int seed = 7, bool simulation = false)
    {
        settings ??= Presets.Create(Presets.Casual);
        settings.Timing.PreparationSeconds = 3;
        Engine = GameEngine.Create("HS-TEST01", settings, Clock, new SeededRandom(seed), simulation);
        for (var i = 0; i < players; i++) Add("Player" + (i + 1));
    }

    public PlayerState Add(string name, bool spectator = false)
    {
        var r = Engine.AddPlayer(name, "", spectator, false, out var p);
        Assert.True(r.Ok, r.Error);
        P[name] = p!;
        return p!;
    }

    public PlayerState Host => Room.Find(Room.HostId)!;

    public EngineResult Do(PlayerState p, PlayerAction action, Action<PlayerCommand>? fill = null)
    {
        var cmd = new PlayerCommand { Seq = seq++, Action = action };
        fill?.Invoke(cmd);
        return Engine.ApplyPlayer(p.Id, cmd);
    }

    public EngineResult HostDo(HostAction action, Action<HostCommand>? fill = null)
    {
        var cmd = new HostCommand { Action = action };
        fill?.Invoke(cmd);
        return Engine.ApplyHost(Room.HostId, cmd);
    }

    public void ReadyAll()
    {
        foreach (var p in Room.Participants.ToList()) Assert.True(Do(p, PlayerAction.SetReady, c => c.Flag = true).Ok);
    }

    public void Advance(double seconds)
    {
        var end = Clock.NowMs + (long)(seconds * 1000);
        while (Clock.NowMs < end)
        {
            Clock.AdvanceSeconds(Math.Min(1, (end - Clock.NowMs) / 1000.0));
            Engine.Tick();
        }
    }

    /// <summary>Starts a match and runs it to the Seeking phase.</summary>
    public void StartToSeeking()
    {
        ReadyAll();
        var r = HostDo(HostAction.StartMatch);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(GamePhase.Preparation, Room.Phase);
        Advance(Room.Settings.Timing.PreparationSeconds + 0.1);
        Assert.Equal(GamePhase.Hiding, Room.Phase);
        Advance(Room.Settings.Timing.HidingSeconds + 0.1);
        Assert.Equal(GamePhase.Seeking, Room.Phase);
    }

    public List<PlayerState> Seekers => Room.Players.Where(p => p.Role == PlayerRole.Seeker && p.Status == PlayerStatus.Active).ToList();
    public List<PlayerState> Hiders => Room.Players.Where(p => p.Role == PlayerRole.Hider && p.Status == PlayerStatus.Active).ToList();

    public EngineResult Catch(PlayerState seeker, PlayerState hider) =>
        Do(seeker, PlayerAction.RequestCatch, c => c.TargetPlayerId = hider.Id);

    public CatchRecord LastCatch => Room.Current!.Catches.Last();

    public EngineResult Confirm(PlayerState hider, bool accept = true) =>
        Do(hider, PlayerAction.RespondCatch, c => { c.TargetPlayerId = LastCatch.Id; c.Flag = accept; });

    /// <summary>Catch and confirm, waiting out cooldowns and immunity.</summary>
    public void CatchAndConfirm(PlayerState seeker, PlayerState hider)
    {
        var wait = Math.Max(seeker.CatchCooldownUntilMs, hider.ImmuneUntilMs) - Clock.NowMs;
        if (wait > 0) Advance(wait / 1000.0 + 0.1);
        var r = Catch(seeker, hider);
        Assert.True(r.Ok, r.Error);
        if (LastCatch.State == CatchState.Pending)
        {
            var c = Do(Room.Find(LastCatch.HiderId)!, PlayerAction.RespondCatch, x => { x.TargetPlayerId = LastCatch.Id; x.Flag = true; });
            Assert.True(c.Ok, c.Error);
        }
    }

    public static PositionReport At(float x, float z, uint territory = 132) => new() { TerritoryId = territory, WorldId = 1, X = x, Z = z };
}
