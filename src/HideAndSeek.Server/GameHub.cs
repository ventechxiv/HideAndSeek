using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using HideAndSeek.Core.Engine;
using HideAndSeek.Protocol;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace HideAndSeek.Server;

/// <summary>Per-connection token buckets and per-IP fixed windows for expensive calls.</summary>
public sealed class RateLimits(IOptions<ServerOptions> options)
{
    private readonly ServerOptions o = options.Value;
    private readonly ConcurrentDictionary<string, TokenBucketRateLimiter> commands = new();

    private readonly PartitionedRateLimiter<string> creates = PartitionedRateLimiter.Create<string, string>(ip =>
        RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.Value.CreateRoomsPerIpPer10Minutes,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0,
        }));

    private readonly PartitionedRateLimiter<string> joins = PartitionedRateLimiter.Create<string, string>(ip =>
        RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.Value.JoinAttemptsPerIpPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));

    public bool AllowCommand(string connectionId)
    {
        var bucket = commands.GetOrAdd(connectionId, _ => new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = o.CommandBurst,
            TokensPerPeriod = o.CommandsPerSecond,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        }));
        using var lease = bucket.AttemptAcquire();
        return lease.IsAcquired;
    }

    public bool AllowCreate(string ip)
    {
        using var lease = creates.AttemptAcquire(ip);
        return lease.IsAcquired;
    }

    public bool AllowJoin(string ip)
    {
        using var lease = joins.AttemptAcquire(ip);
        return lease.IsAcquired;
    }

    public void Forget(string connectionId)
    {
        if (commands.TryRemove(connectionId, out var bucket)) bucket.Dispose();
    }
}

/// <summary>
/// The SignalR endpoint. Thin: validates and rate-limits input, then hands it to <see cref="RoomManager"/>.
/// Clients never receive anything but their own filtered <see cref="RoomView"/> and notices.
/// </summary>
public sealed class GameHub(RoomManager rooms, StatsStore stats, RateLimits limits, ILogger<GameHub> log) : Hub
{
    private string Ip => Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    private static readonly CommandResult Slow = CommandResult.Fail("You're sending commands too quickly.");

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        limits.Forget(Context.ConnectionId);
        await rooms.Disconnected(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public Task<JoinResult> CreateRoom(CreateRoomRequest req)
    {
        if (req == null) return Task.FromResult(JoinResult.Fail("Invalid request."));
        if (!limits.AllowCreate(Ip)) return Task.FromResult(JoinResult.Fail("You've created a lot of lobbies. Try again in a few minutes."));
        return rooms.CreateRoom(Context.ConnectionId, req);
    }

    public Task<JoinResult> JoinRoom(JoinRoomRequest req)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.RoomCode) || req.RoomCode.Length > 20) return Task.FromResult(JoinResult.Fail("Enter a room code."));
        if (!limits.AllowJoin(Ip)) return Task.FromResult(JoinResult.Fail("Too many join attempts. Wait a minute and try again."));
        return rooms.JoinRoom(Context.ConnectionId, req);
    }

    public Task<JoinResult> Resume(string token)
    {
        if (!limits.AllowJoin(Ip)) return Task.FromResult(JoinResult.Fail("Too many attempts. Wait a minute and try again."));
        return rooms.Resume(Context.ConnectionId, token);
    }

    public Task Leave() => rooms.Leave(Context.ConnectionId);

    public Task<CommandResult> SetIdentity(string identityHash)
    {
        if (!limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(Slow);
        return rooms.WithRoom(Context.ConnectionId, (e, id) => e.SetIdentity(id, identityHash ?? ""));
    }

    public Task<CommandResult> Player(PlayerCommand cmd)
    {
        if (cmd == null) return Task.FromResult(CommandResult.Fail("Invalid command."));
        if (!limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(Slow);
        if (cmd.Text?.Length > 500) return Task.FromResult(CommandResult.Fail("Text too long."));
        return rooms.WithRoom(Context.ConnectionId, (e, id) => e.ApplyPlayer(id, cmd));
    }

    public Task<CommandResult> Host(HostCommand cmd)
    {
        if (cmd == null) return Task.FromResult(CommandResult.Fail("Invalid command."));
        if (!limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(Slow);
        if (cmd.Action == HostAction.RotateCode) return rooms.RotateCode(Context.ConnectionId);
        return rooms.WithRoom(Context.ConnectionId, (e, id) => e.ApplyHost(id, cmd));
    }

    public Task<CommandResult> UpdateSettings(MatchSettings settings)
    {
        if (settings == null) return Task.FromResult(CommandResult.Fail("Invalid settings."));
        if (!limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(Slow);
        return rooms.WithRoom(Context.ConnectionId, (e, id) => e.UpdateSettings(id, settings));
    }

    /// <summary>Opt-in position. Never echoed, never logged. Throttled by the position cache (1/s).</summary>
    public Task ReportPosition(PositionReport report)
    {
        if (report == null || !limits.AllowCommand(Context.ConnectionId)) return Task.CompletedTask;
        return rooms.WithRoom(Context.ConnectionId, (e, id) =>
        {
            e.ReportPosition(id, report);
            return EngineResult.Fail("no-publish"); // position updates never trigger a broadcast
        });
    }

    public long Ping() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public RoomView? GetView() => rooms.ViewFor(Context.ConnectionId);

    public Task<List<LeaderboardEntry>> GetLeaderboard(LeaderboardQuery q)
    {
        if (q == null || !limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(new List<LeaderboardEntry>());
        if (q.Scope == LeaderboardScope.Room) return Task.FromResult(rooms.RoomLeaderboard(Context.ConnectionId));
        var hash = RoomManager.HashProfile(q.ProfileKey ?? "");
        return Task.FromResult(stats.Leaderboard(q, hash));
    }

    public Task<List<MatchHistoryEntry>> GetHistory(string profileKey)
    {
        var hash = RoomManager.HashProfile(profileKey ?? "");
        if (hash.Length == 0 || !limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(new List<MatchHistoryEntry>());
        return Task.FromResult(stats.History(hash));
    }

    public Task<string> ExportMyData(string profileKey)
    {
        var hash = RoomManager.HashProfile(profileKey ?? "");
        if (hash.Length == 0 || !limits.AllowCommand(Context.ConnectionId)) return Task.FromResult("{}");
        return Task.FromResult(stats.Export(hash));
    }

    public Task<CommandResult> DeleteMyData(string profileKey)
    {
        var hash = RoomManager.HashProfile(profileKey ?? "");
        if (hash.Length == 0) return Task.FromResult(CommandResult.Fail("No profile."));
        if (!limits.AllowCommand(Context.ConnectionId)) return Task.FromResult(Slow);
        var removed = stats.Delete(hash);
        log.LogInformation("Deleted statistics on request ({Rows} rows)", removed);
        return Task.FromResult(CommandResult.Success);
    }

    public Task<CommandResult> SetStatsConsent(bool share, bool publicBoard)
    {
        rooms.UpdateStatsConsent(Context.ConnectionId, share, publicBoard);
        return Task.FromResult(CommandResult.Success);
    }
}
