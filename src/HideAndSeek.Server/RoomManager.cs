using System.Collections.Concurrent;
using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Model;
using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace HideAndSeek.Server;

/// <summary>One live room: the engine plus who is connected where. All access goes through <see cref="Gate"/>.</summary>
public sealed class RoomHost(GameEngine engine)
{
    public GameEngine Engine { get; } = engine;
    public object Gate { get; } = new();
    /// <summary>playerId → connectionId</summary>
    public Dictionary<string, string> Connections { get; } = new();
    public bool Dirty { get; set; } = true;
    public long LastSavedVersion { get; set; } = -1;
}

public sealed record Membership(string Code, string PlayerId);

/// <summary>
/// Owns all rooms. Serializes access per room, filters every outgoing view per player
/// (via <see cref="ViewBuilder"/>), routes notices by audience, and persists snapshots.
/// </summary>
public sealed class RoomManager
{
    private readonly ConcurrentDictionary<string, RoomHost> rooms = new();
    private readonly ConcurrentDictionary<string, Membership> byConnection = new();
    /// <summary>SHA-256(token) → membership.</summary>
    private readonly ConcurrentDictionary<string, Membership> byToken = new();
    private readonly IHubContext<GameHub> hub;
    private readonly RoomStore store;
    private readonly StatsStore stats;
    private readonly ServerOptions options;
    private readonly ILogger<RoomManager> log;
    private readonly IClock clock = new SystemClock();
    private readonly IRandomSource rng = new CryptoRandom();

    public RoomManager(IHubContext<GameHub> hub, RoomStore store, StatsStore stats, IOptions<ServerOptions> options, ILogger<RoomManager> log)
    {
        this.hub = hub;
        this.store = store;
        this.stats = stats;
        this.options = options.Value;
        this.log = log;
        Restore();
    }

    public int RoomCount => rooms.Count;
    public int ConnectionCount => byConnection.Count;
    public bool Simulation => options.Simulation;

    private void Restore()
    {
        var cutoff = clock.NowMs - options.IdleRoomMinutes * 60_000L;
        foreach (var room in store.LoadAll(cutoff))
        {
            var engine = new GameEngine(room, clock, rng) { SimulationEnabled = options.Simulation };
            foreach (var p in room.Players.Where(p => !p.IsBot))
            {
                p.Connected = false;
                p.DisconnectedAtMs = clock.NowMs;
                if (!string.IsNullOrEmpty(p.TokenHash)) byToken[p.TokenHash] = new Membership(room.Code, p.Id);
            }
            if (!string.IsNullOrEmpty(room.HostId)) room.HostDisconnectedAtMs = clock.NowMs;
            Attach(engine);
            rooms[room.Code] = new RoomHost(engine);
        }
        if (!rooms.IsEmpty) log.LogInformation("Restored {Count} rooms after restart", rooms.Count);
    }

    private void Attach(GameEngine engine)
    {
        engine.RoundCompleted += (e, summary) =>
        {
            try { stats.RecordRound(e.Room, summary, clock.NowMs); }
            catch (Exception ex) { log.LogError(ex, "Could not record round statistics"); }
        };
        engine.MatchCompleted += e =>
        {
            if (e.Room.MatchRecorded) return;
            e.Room.MatchRecorded = true;
            try { stats.RecordTournamentWin(e.Room, clock.NowMs); }
            catch (Exception ex) { log.LogError(ex, "Could not record tournament result"); }
        };
    }

    public Membership? MembershipOf(string connectionId) => byConnection.GetValueOrDefault(connectionId);

    private static string ProfileHash(string profileKey) =>
        Guid.TryParse(profileKey, out _) ? Ids.Sha256("profile|" + profileKey.ToLowerInvariant()) : "";

    public Task<JoinResult> CreateRoom(string connectionId, CreateRoomRequest req)
    {
        if (req.ProtocolVersion != ProtocolInfo.Version) return Task.FromResult(JoinResult.Fail("Please update the Hide and Seek plugin; the server uses a newer version."));
        if (rooms.Count >= options.MaxRooms) return Task.FromResult(JoinResult.Fail("The server is full right now. Try again later."));
        if (byConnection.ContainsKey(connectionId)) return Task.FromResult(JoinResult.Fail("Leave your current lobby first."));

        var settings = req.Settings != null ? Presets.Clone(req.Settings) : Presets.Create(Presets.Casual);
        string code;
        do code = Ids.NewRoomCode(rng);
        while (rooms.ContainsKey(code));
        var engine = GameEngine.Create(code, settings, clock, rng, options.Simulation);
        Attach(engine);
        var host = new RoomHost(engine);

        JoinResult result;
        lock (host.Gate)
        {
            result = AddMember(host, connectionId, req.DisplayName, req.ProfileKey, false, req.ShareStats, req.PublicLeaderboard);
            if (!result.Ok) return Task.FromResult(result);
            rooms[code] = host;
        }
        log.LogInformation("Room {Code} created", code);
        return Publish(host).ContinueWith(_ => result);
    }

    public async Task<JoinResult> JoinRoom(string connectionId, JoinRoomRequest req)
    {
        if (req.ProtocolVersion != ProtocolInfo.Version) return JoinResult.Fail("Please update the Hide and Seek plugin; the server uses a newer version.");
        if (byConnection.ContainsKey(connectionId)) return JoinResult.Fail("Leave your current lobby first.");
        var code = Ids.NormalizeRoomCode(req.RoomCode);
        // Same message for "no such room" and "wrong code" so codes can't be probed.
        if (!rooms.TryGetValue(code, out var host)) return JoinResult.Fail("No lobby with that code. Check the code with your host.");
        JoinResult result;
        lock (host.Gate) result = AddMember(host, connectionId, req.DisplayName, req.ProfileKey, req.AsSpectator, req.ShareStats, req.PublicLeaderboard);
        if (result.Ok) await Publish(host);
        return result;
    }

    private JoinResult AddMember(RoomHost host, string connectionId, string name, string profileKey, bool spectator, bool shareStats, bool publicBoard)
    {
        var r = host.Engine.AddPlayer(name, ProfileHash(profileKey), spectator, false, out var player);
        if (!r.Ok || player == null) return JoinResult.Fail(r.Error);
        player.StatsConsent = shareStats && player.ProfileHash.Length > 0;
        player.PublicLeaderboard = publicBoard && player.StatsConsent;
        var token = Ids.NewSecret();
        player.TokenHash = Ids.Sha256(token);
        byToken[player.TokenHash] = new Membership(host.Engine.Room.Code, player.Id);
        Bind(host, connectionId, player.Id);
        host.Dirty = true;
        return new JoinResult { Ok = true, Token = token, PlayerId = player.Id, RoomCode = host.Engine.Room.Code, IdentitySalt = host.Engine.Room.IdentitySalt };
    }

    private void Bind(RoomHost host, string connectionId, string playerId)
    {
        if (host.Connections.TryGetValue(playerId, out var old) && old != connectionId)
        {
            byConnection.TryRemove(old, out _);
            _ = hub.Clients.Client(old).SendAsync(HubNames.OnRemoved, "You connected from somewhere else.");
        }
        host.Connections[playerId] = connectionId;
        byConnection[connectionId] = new Membership(host.Engine.Room.Code, playerId);
        host.Engine.SetConnected(playerId, true);
    }

    public async Task<JoinResult> Resume(string connectionId, string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return JoinResult.Fail("Invalid session.");
        var hash = Ids.Sha256(token);
        if (!byToken.TryGetValue(hash, out var m) || !rooms.TryGetValue(m.Code, out var host))
            return JoinResult.Fail("That session has ended.");
        JoinResult result;
        lock (host.Gate)
        {
            var p = host.Engine.Room.Find(m.PlayerId);
            if (p == null || p.TokenHash != hash)
            {
                byToken.TryRemove(hash, out _);
                return JoinResult.Fail("You are no longer in that lobby.");
            }
            Bind(host, connectionId, p.Id);
            result = new JoinResult { Ok = true, Token = token, PlayerId = p.Id, RoomCode = host.Engine.Room.Code, IdentitySalt = host.Engine.Room.IdentitySalt };
        }
        await Publish(host);
        return result;
    }

    public async Task Leave(string connectionId)
    {
        if (!byConnection.TryRemove(connectionId, out var m) || !rooms.TryGetValue(m.Code, out var host)) return;
        lock (host.Gate)
        {
            var p = host.Engine.Room.Find(m.PlayerId);
            if (p != null) byToken.TryRemove(p.TokenHash, out _);
            host.Connections.Remove(m.PlayerId);
            host.Engine.RemovePlayer(m.PlayerId, "left");
            host.Dirty = true;
        }
        await Publish(host);
    }

    public async Task Disconnected(string connectionId)
    {
        if (!byConnection.TryRemove(connectionId, out var m) || !rooms.TryGetValue(m.Code, out var host)) return;
        lock (host.Gate)
        {
            if (host.Connections.TryGetValue(m.PlayerId, out var current) && current == connectionId)
            {
                host.Connections.Remove(m.PlayerId);
                host.Engine.SetConnected(m.PlayerId, false);
                host.Dirty = true;
            }
        }
        await Publish(host);
    }

    /// <summary>Runs an action for the caller's room under its lock, then publishes views.</summary>
    public async Task<CommandResult> WithRoom(string connectionId, Func<GameEngine, string, EngineResult> action)
    {
        var m = MembershipOf(connectionId);
        if (m == null || !rooms.TryGetValue(m.Code, out var host)) return CommandResult.Fail("You are not in a lobby.");
        EngineResult result;
        long before;
        lock (host.Gate)
        {
            before = host.Engine.Room.Version;
            result = action(host.Engine, m.PlayerId);
            if (host.Engine.Room.Version != before) host.Dirty = true;
        }
        if (host.Engine.Room.Version != before || result.Ok) await Publish(host);
        return result.ToCommandResult();
    }

    public async Task<CommandResult> RotateCode(string connectionId)
    {
        var m = MembershipOf(connectionId);
        if (m == null || !rooms.TryGetValue(m.Code, out var host)) return CommandResult.Fail("You are not in a lobby.");
        lock (host.Gate)
        {
            var room = host.Engine.Room;
            if (room.HostId != m.PlayerId) return CommandResult.Fail("Only the host can change the code.");
            string code;
            do code = Ids.NewRoomCode(rng);
            while (rooms.ContainsKey(code));
            var old = room.Code;
            room.Code = code;
            rooms[code] = host;
            rooms.TryRemove(old, out _);
            store.Delete(old);
            foreach (var (pid, conn) in host.Connections) byConnection[conn] = new Membership(code, pid);
            foreach (var p in room.Players.Where(p => p.TokenHash.Length > 0)) byToken[p.TokenHash] = new Membership(code, p.Id);
            room.Version++;
            host.Dirty = true;
        }
        await Publish(host);
        return CommandResult.Success;
    }

    /// <summary>Sends each connected player their own filtered view, then the queued notices.</summary>
    public async Task Publish(RoomHost host)
    {
        var sends = new List<Task>();
        lock (host.Gate)
        {
            var engine = host.Engine;
            var room = engine.Room;
            foreach (var (playerId, conn) in host.Connections)
            {
                if (room.Find(playerId) == null) continue;
                sends.Add(hub.Clients.Client(conn).SendAsync(HubNames.OnView, ViewBuilder.Build(engine, playerId)));
            }
            foreach (var n in engine.DrainNotices())
            {
                foreach (var (playerId, conn) in host.Connections)
                {
                    var p = room.Find(playerId);
                    if (p != null && Matches(n, p, room)) sends.Add(hub.Clients.Client(conn).SendAsync(HubNames.OnNotice, n.Notice));
                }
            }
            // Players kicked from the room get told once.
            foreach (var (playerId, conn) in host.Connections.ToList())
            {
                if (room.Find(playerId) != null) continue;
                host.Connections.Remove(playerId);
                byConnection.TryRemove(conn, out _);
                sends.Add(hub.Clients.Client(conn).SendAsync(HubNames.OnRemoved, "You were removed from the lobby."));
            }
        }
        try { await Task.WhenAll(sends); }
        catch (Exception ex) { log.LogDebug(ex, "A client send failed"); }
    }

    private static bool Matches(OutgoingNotice n, PlayerState p, Room room)
    {
        var sardineGroupMember = room.Current?.Mode == GameModeId.Sardines && p.InSardineGroup;
        return n.Audience switch
        {
            Audience.Everyone => true,
            Audience.Player => n.PlayerId == p.Id,
            Audience.Host => room.HostId == p.Id,
            Audience.Seekers => p.Role == PlayerRole.Seeker && p.Status == PlayerStatus.Active && !sardineGroupMember,
            Audience.Hiders => p.Role == PlayerRole.Hider && p.Status == PlayerStatus.Active || sardineGroupMember,
            _ => false,
        };
    }

    /// <summary>Called by the tick service about twice a second.</summary>
    public async Task TickAll()
    {
        var now = clock.NowMs;
        foreach (var (code, host) in rooms.ToArray())
        {
            bool changed;
            bool close;
            lock (host.Gate)
            {
                changed = host.Engine.Tick();
                if (changed) host.Dirty = true;
                var room = host.Engine.Room;
                var anyoneConnected = room.Players.Any(p => p.Connected && !p.IsBot);
                var emptyFor = anyoneConnected ? 0 : now - room.Players.Where(p => !p.IsBot).Select(p => p.DisconnectedAtMs).DefaultIfEmpty(room.LastActivityMs).Max();
                close = (!anyoneConnected && emptyFor > options.EmptyRoomMinutes * 60_000L) || now - room.LastActivityMs > options.IdleRoomMinutes * 60_000L;
            }
            if (close)
            {
                CloseRoom(code, host);
                continue;
            }
            if (changed) await Publish(host);
        }
    }

    private void CloseRoom(string code, RoomHost host)
    {
        lock (host.Gate)
        {
            rooms.TryRemove(code, out _);
            foreach (var p in host.Engine.Room.Players) byToken.TryRemove(p.TokenHash, out _);
            foreach (var conn in host.Connections.Values)
            {
                byConnection.TryRemove(conn, out _);
                _ = hub.Clients.Client(conn).SendAsync(HubNames.OnRemoved, "The lobby closed after being idle.");
            }
            store.Delete(code);
        }
        log.LogInformation("Room {Code} closed (idle)", code);
    }

    public void SaveDirty()
    {
        foreach (var host in rooms.Values)
        {
            Room? snapshot = null;
            lock (host.Gate)
            {
                if (!host.Dirty || host.LastSavedVersion == host.Engine.Room.Version && !host.Dirty) continue;
                host.Dirty = false;
                host.LastSavedVersion = host.Engine.Room.Version;
                snapshot = host.Engine.Room;
                try { store.Save(snapshot); }
                catch (Exception ex) { log.LogError(ex, "Could not save room snapshot"); }
            }
        }
    }

    public RoomView? ViewFor(string connectionId)
    {
        var m = MembershipOf(connectionId);
        if (m == null || !rooms.TryGetValue(m.Code, out var host)) return null;
        lock (host.Gate) return ViewBuilder.Build(host.Engine, m.PlayerId);
    }

    public List<LeaderboardEntry> RoomLeaderboard(string connectionId)
    {
        var m = MembershipOf(connectionId);
        if (m == null || !rooms.TryGetValue(m.Code, out var host)) return [];
        lock (host.Gate)
        {
            return Core.Scoring.Standings.Compute(host.Engine.Room).Select(s => new LeaderboardEntry
            {
                Rank = s.Rank,
                Name = s.Name,
                Points = s.Points,
                Catches = s.Catches,
                Wins = s.RoundWins,
                Games = host.Engine.Room.History.Count,
                LongestSurvivalMs = s.SurvivalMs,
            }).ToList();
        }
    }

    public void UpdateStatsConsent(string connectionId, bool share, bool publicBoard)
    {
        var m = MembershipOf(connectionId);
        if (m == null || !rooms.TryGetValue(m.Code, out var host)) return;
        lock (host.Gate)
        {
            var p = host.Engine.Room.Find(m.PlayerId);
            if (p == null) return;
            p.StatsConsent = share && p.ProfileHash.Length > 0;
            p.PublicLeaderboard = publicBoard && p.StatsConsent;
            host.Dirty = true;
        }
    }

    public static string HashProfile(string profileKey) => ProfileHash(profileKey);
}
