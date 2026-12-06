using System.Collections.Concurrent;
using HideAndSeek.Protocol;
using Microsoft.AspNetCore.SignalR.Client;

namespace HideAndSeek.Plugin.Net;

public enum ConnectionState
{
    Offline,
    Connecting,
    Connected,
    Reconnecting,
}

/// <summary>
/// The plugin's only network component. SignalR callbacks arrive on thread-pool threads: they only swap
/// the latest view and enqueue notices. The UI reads <see cref="View"/> on the draw thread.
/// </summary>
public sealed class GameClient : IDisposable
{
    private readonly PluginSettings settings;
    private readonly Action save;
    private readonly Action<string> logError;
    private HubConnection? connection;
    private volatile RoomView? view;
    private long seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 100; // monotonic across reloads
    private readonly List<long> offsets = new();
    private readonly object offsetLock = new();
    private long serverOffsetMs;

    public GameClient(PluginSettings settings, Action save, Action<string> logError)
    {
        this.settings = settings;
        this.save = save;
        this.logError = logError;
    }

    public ConnectionState State { get; private set; } = ConnectionState.Offline;
    public RoomView? View => view;
    public string IdentitySalt { get; private set; } = "";
    public string LastError { get; set; } = "";
    public bool InRoom => view != null;
    public ConcurrentQueue<Notice> Notices { get; } = new();
    public ConcurrentQueue<string> Removals { get; } = new();
    public event Action? ViewChanged;
    public long RoundTripMs { get; private set; }

    /// <summary>Server time estimate: local UTC + median measured offset.</summary>
    public long ServerNowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + Interlocked.Read(ref serverOffsetMs);

    public static string? ValidateServerUrl(string url, out bool insecure)
    {
        insecure = false;
        if (string.IsNullOrWhiteSpace(url)) return "No server configured. Enter your community's server address in Settings → Connection.";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "The server address must start with https://";
        insecure = uri.Scheme == "http" && !uri.IsLoopback;
        return null;
    }

    private async Task<bool> EnsureConnected()
    {
        if (connection is { State: HubConnectionState.Connected }) return true;
        var error = ValidateServerUrl(settings.ServerUrl, out _);
        if (error != null)
        {
            LastError = error;
            return false;
        }
        if (connection != null) await connection.DisposeAsync();

        var baseUri = new Uri(settings.ServerUrl.TrimEnd('/') + ProtocolInfo.HubPath);
        var builder = new HubConnectionBuilder().WithUrl(baseUri);
        if (settings.AutoReconnect) builder.WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30)]);
        connection = builder.Build();
        connection.On<RoomView>(HubNames.OnView, OnView);
        connection.On<Notice>(HubNames.OnNotice, n => Notices.Enqueue(n));
        connection.On<string>(HubNames.OnRemoved, reason =>
        {
            ClearRoom();
            Removals.Enqueue(reason);
        });
        connection.Reconnecting += _ =>
        {
            State = ConnectionState.Reconnecting;
            return Task.CompletedTask;
        };
        connection.Reconnected += async _ =>
        {
            State = ConnectionState.Connected;
            await ResumeSaved();
        };
        connection.Closed += _ =>
        {
            State = ConnectionState.Offline;
            return Task.CompletedTask;
        };

        State = ConnectionState.Connecting;
        try
        {
            await connection.StartAsync();
            State = ConnectionState.Connected;
            _ = SyncClock();
            return true;
        }
        catch (Exception ex)
        {
            State = ConnectionState.Offline;
            LastError = "Could not reach the server: " + ex.Message;
            logError(LastError);
            return false;
        }
    }

    private void OnView(RoomView v)
    {
        var current = view;
        if (current != null && current.RoomCode == v.RoomCode && v.Version < current.Version) return; // out of order
        view = v;
        if (settings.ResumeRoomCode != v.RoomCode && settings.ResumeToken.Length > 0)
        {
            settings.ResumeRoomCode = v.RoomCode; // host rotated the code
            save();
        }
        ViewChanged?.Invoke();
    }

    /// <summary>Samples round trips and keeps the median offset (robust against a single slow ping).</summary>
    public async Task SyncClock()
    {
        if (connection is not { State: HubConnectionState.Connected }) return;
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var sent = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var server = await connection.InvokeAsync<long>(HubNames.Ping);
                var received = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var rtt = received - sent;
                RoundTripMs = rtt;
                lock (offsetLock)
                {
                    offsets.Add(server + rtt / 2 - received);
                    if (offsets.Count > 15) offsets.RemoveAt(0);
                    var sorted = offsets.OrderBy(x => x).ToList();
                    Interlocked.Exchange(ref serverOffsetMs, sorted[sorted.Count / 2]);
                }
                await Task.Delay(200);
            }
        }
        catch (Exception ex)
        {
            logError("Clock sync failed: " + ex.Message);
        }
    }

    private void Remember(JoinResult r)
    {
        IdentitySalt = r.IdentitySalt;
        settings.ResumeToken = r.Token;
        settings.ResumeRoomCode = r.RoomCode;
        settings.ResumeSavedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        save();
    }

    private void ClearRoom()
    {
        view = null;
        IdentitySalt = "";
        settings.ResumeToken = "";
        settings.ResumeRoomCode = "";
        save();
        ViewChanged?.Invoke();
    }

    public async Task<string?> Create(MatchSettings rules)
    {
        if (!await EnsureConnected()) return LastError;
        try
        {
            var r = await connection!.InvokeAsync<JoinResult>(HubNames.CreateRoom, new CreateRoomRequest
            {
                DisplayName = settings.DisplayName,
                ProfileKey = settings.ProfileKey,
                Settings = rules,
                ShareStats = settings.ShareStats,
                PublicLeaderboard = settings.PublicLeaderboard,
            });
            if (!r.Ok) return LastError = r.Error;
            Remember(r);
            await AfterJoin();
            return null;
        }
        catch (Exception ex) { return LastError = "Create failed: " + ex.Message; }
    }

    public async Task<string?> Join(string code, bool spectate)
    {
        if (!await EnsureConnected()) return LastError;
        try
        {
            var r = await connection!.InvokeAsync<JoinResult>(HubNames.JoinRoom, new JoinRoomRequest
            {
                RoomCode = code,
                DisplayName = settings.DisplayName,
                ProfileKey = settings.ProfileKey,
                AsSpectator = spectate,
                ShareStats = settings.ShareStats,
                PublicLeaderboard = settings.PublicLeaderboard,
            });
            if (!r.Ok) return LastError = r.Error;
            Remember(r);
            await AfterJoin();
            return null;
        }
        catch (Exception ex) { return LastError = "Join failed: " + ex.Message; }
    }

    /// <summary>Re-enters the saved session (after reconnects, plugin reloads, or game restarts within 2 hours).</summary>
    public async Task<string?> ResumeSaved()
    {
        if (settings.ResumeToken.Length == 0) return "No session to resume.";
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - settings.ResumeSavedAtMs > TimeSpan.FromHours(2).TotalMilliseconds)
        {
            ClearRoom();
            return "Your last session expired.";
        }
        if (!await EnsureConnected()) return LastError;
        try
        {
            var r = await connection!.InvokeAsync<JoinResult>(HubNames.Resume, settings.ResumeToken);
            if (!r.Ok)
            {
                ClearRoom();
                return LastError = r.Error;
            }
            Remember(r);
            await AfterJoin();
            return null;
        }
        catch (Exception ex) { return LastError = "Reconnect failed: " + ex.Message; }
    }

    /// <summary>Fired after create/join/resume: the plugin sends identity hash and consent flags.</summary>
    public event Func<Task>? Joined;

    private async Task AfterJoin()
    {
        if (Joined != null) await Joined.Invoke();
    }

    public async Task Leave()
    {
        try
        {
            if (connection is { State: HubConnectionState.Connected }) await connection.InvokeAsync(HubNames.Leave);
        }
        catch (Exception ex) { logError("Leave failed: " + ex.Message); }
        ClearRoom();
    }

    private async Task<string?> Invoke(string method, object arg)
    {
        if (connection is not { State: HubConnectionState.Connected }) return LastError = "Not connected.";
        try
        {
            var r = await connection.InvokeAsync<CommandResult>(method, arg);
            return r.Ok ? null : LastError = r.Error;
        }
        catch (Exception ex) { return LastError = ex.Message; }
    }

    public Task<string?> Player(PlayerAction action, Action<PlayerCommand>? fill = null)
    {
        var cmd = new PlayerCommand { Action = action, Seq = Interlocked.Increment(ref seq) };
        fill?.Invoke(cmd);
        return Invoke(HubNames.Player, cmd);
    }

    public Task<string?> Host(HostAction action, Action<HostCommand>? fill = null)
    {
        var cmd = new HostCommand { Action = action };
        fill?.Invoke(cmd);
        return Invoke(HubNames.Host, cmd);
    }

    public Task<string?> UpdateSettings(MatchSettings s) => Invoke(HubNames.UpdateSettings, s);

    public Task<string?> SetIdentity(string hash) => Invoke(HubNames.SetIdentity, hash);

    public async Task SetStatsConsent(bool share, bool publicBoard)
    {
        if (connection is not { State: HubConnectionState.Connected }) return;
        try { await connection.InvokeAsync<CommandResult>(HubNames.SetStatsConsent, share, publicBoard); }
        catch (Exception ex) { logError(ex.Message); }
    }

    public async Task ReportPosition(PositionReport report)
    {
        if (connection is not { State: HubConnectionState.Connected }) return;
        try { await connection.InvokeAsync(HubNames.ReportPosition, report); }
        catch (Exception) { /* best effort, never logged with coordinates */ }
    }

    public async Task<List<LeaderboardEntry>> Leaderboard(LeaderboardQuery q)
    {
        if (!await EnsureConnected()) return [];
        q.ProfileKey = settings.ProfileKey;
        try { return await connection!.InvokeAsync<List<LeaderboardEntry>>(HubNames.GetLeaderboard, q); }
        catch (Exception ex) { LastError = ex.Message; return []; }
    }

    public async Task<List<MatchHistoryEntry>> History()
    {
        if (!await EnsureConnected()) return [];
        try { return await connection!.InvokeAsync<List<MatchHistoryEntry>>(HubNames.GetHistory, settings.ProfileKey); }
        catch (Exception ex) { LastError = ex.Message; return []; }
    }

    public async Task<string?> ExportMyData()
    {
        if (!await EnsureConnected()) return null;
        try { return await connection!.InvokeAsync<string>(HubNames.ExportMyData, settings.ProfileKey); }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    public async Task<string?> DeleteMyData()
    {
        if (!await EnsureConnected()) return LastError;
        try
        {
            var r = await connection!.InvokeAsync<CommandResult>(HubNames.DeleteMyData, settings.ProfileKey);
            return r.Ok ? null : r.Error;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public async Task Disconnect()
    {
        if (connection != null)
        {
            try { await connection.StopAsync(); } catch (Exception) { }
        }
        State = ConnectionState.Offline;
    }

    public void Dispose()
    {
        var c = connection;
        connection = null;
        if (c != null) _ = c.DisposeAsync().AsTask();
    }
}
