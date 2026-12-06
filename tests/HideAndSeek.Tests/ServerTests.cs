using System.Collections.Concurrent;
using HideAndSeek.Protocol;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.Hosting;

namespace HideAndSeek.Tests;

public sealed class ServerFixture : IDisposable
{
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "has-tests-" + Guid.NewGuid().ToString("N"));
    public WebApplicationFactory<Program> Factory { get; }

    public ServerFixture()
    {
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("HideAndSeek:DataDirectory", DataDir);
            b.UseSetting("HideAndSeek:Simulation", "true");
            b.UseSetting("HideAndSeek:JoinAttemptsPerIpPerMinute", "1000");
            b.UseSetting("HideAndSeek:CreateRoomsPerIpPer10Minutes", "1000");
        });
    }

    public void Dispose()
    {
        Factory.Dispose();
        try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>A simulated plugin client: a real SignalR connection to the in-process server.</summary>
internal sealed class TestClient : IAsyncDisposable
{
    public HubConnection Connection { get; }
    public ConcurrentQueue<Notice> Notices { get; } = new();
    public RoomView? View { get; private set; }
    public string? Removed { get; private set; }
    private long seq;

    public TestClient(WebApplicationFactory<Program> factory)
    {
        var server = factory.Server;
        Connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, ProtocolInfo.HubPath), o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();
        Connection.On<RoomView>(HubNames.OnView, v =>
        {
            if (View == null || v.Version >= View.Version) View = v;
        });
        Connection.On<Notice>(HubNames.OnNotice, n => Notices.Enqueue(n));
        Connection.On<string>(HubNames.OnRemoved, r => Removed = r);
    }

    public static async Task<TestClient> Connect(WebApplicationFactory<Program> f)
    {
        var c = new TestClient(f);
        await c.Connection.StartAsync();
        return c;
    }

    public Task<JoinResult> Create(string name, MatchSettings? s = null) =>
        Connection.InvokeAsync<JoinResult>(HubNames.CreateRoom, new CreateRoomRequest { DisplayName = name, ProfileKey = Guid.NewGuid().ToString(), Settings = s, ShareStats = true });

    public Task<JoinResult> Join(string code, string name) =>
        Connection.InvokeAsync<JoinResult>(HubNames.JoinRoom, new JoinRoomRequest { RoomCode = code, DisplayName = name, ProfileKey = Guid.NewGuid().ToString() });

    public Task<CommandResult> Player(PlayerAction a, Action<PlayerCommand>? fill = null)
    {
        var cmd = new PlayerCommand { Action = a, Seq = Interlocked.Increment(ref seq) };
        fill?.Invoke(cmd);
        return Connection.InvokeAsync<CommandResult>(HubNames.Player, cmd);
    }

    public Task<CommandResult> Host(HostAction a, Action<HostCommand>? fill = null)
    {
        var cmd = new HostCommand { Action = a };
        fill?.Invoke(cmd);
        return Connection.InvokeAsync<CommandResult>(HubNames.Host, cmd);
    }

    public async Task<RoomView> WaitFor(Func<RoomView, bool> condition, int timeoutMs = 5000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < end)
        {
            var v = View;
            if (v != null && condition(v)) return v;
            await Task.Delay(20);
        }
        throw new TimeoutException("View condition not met. Last phase: " + View?.Phase);
    }

    public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
}

public class ServerTests(ServerFixture fx) : IClassFixture<ServerFixture>
{
    private static MatchSettings Fast()
    {
        var s = Core.Rules.Presets.Create(Core.Rules.Presets.Casual);
        s.Timing.PreparationSeconds = 0;
        s.Timing.HidingSeconds = 10;
        s.Timing.Rounds = 1;
        return s;
    }

    [Fact]
    public async Task Create_join_ready_and_start_a_match_over_signalr()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        await using var guest = await TestClient.Connect(fx.Factory);
        var created = await host.Create("Host Kitty", Fast());
        Assert.True(created.Ok, created.Error);
        Assert.Matches("^HS-[A-Z2-8]{6}$", created.RoomCode);
        Assert.False(string.IsNullOrEmpty(created.Token));

        var joined = await guest.Join(created.RoomCode.ToLowerInvariant().Replace("-", " "), "Guest Kitty");
        Assert.True(joined.Ok, joined.Error);
        await host.WaitFor(v => v.Players.Count == 2);

        Assert.True((await host.Player(PlayerAction.SetReady, c => c.Flag = true)).Ok);
        Assert.True((await guest.Player(PlayerAction.SetReady, c => c.Flag = true)).Ok);
        var notHost = await guest.Host(HostAction.StartMatch);
        Assert.False(notHost.Ok);
        Assert.True((await host.Host(HostAction.StartMatch)).Ok);

        var hv = await host.WaitFor(v => v.Phase is GamePhase.Preparation or GamePhase.Hiding);
        var gv = await guest.WaitFor(v => v.Phase is GamePhase.Preparation or GamePhase.Hiding);
        Assert.NotEqual(hv.You.Role, gv.You.Role);
        Assert.Contains(host.Notices.Concat(guest.Notices), n => n.Text.Contains("SEEKER"));
        Assert.True(hv.PhaseEndsAtMs > hv.ServerTimeMs);
    }

    [Fact]
    public async Task Wrong_codes_versions_and_bad_input_are_rejected()
    {
        await using var c = await TestClient.Connect(fx.Factory);
        var r = await c.Join("HS-ZZZZZZ", "Nobody");
        Assert.False(r.Ok);
        var old = await c.Connection.InvokeAsync<JoinResult>(HubNames.CreateRoom, new CreateRoomRequest { ProtocolVersion = 0, DisplayName = "Old" });
        Assert.Contains("update", old.Error);
        var noName = await c.Create(" ");
        Assert.False(noName.Ok);
        var notInRoom = await c.Player(PlayerAction.SetReady, x => x.Flag = true);
        Assert.False(notInRoom.Ok);
    }

    [Fact]
    public async Task Reconnect_with_token_restores_the_same_player()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        var created = await host.Create("Host", Fast());
        var guest = await TestClient.Connect(fx.Factory);
        var joined = await guest.Join(created.RoomCode, "Wanderer");
        await guest.DisposeAsync();
        var disc = await host.WaitFor(v => v.Players.Any(p => p.Name == "Wanderer" && !p.Connected));
        Assert.Equal(2, disc.Players.Count);

        await using var back = await TestClient.Connect(fx.Factory);
        var resumed = await back.Connection.InvokeAsync<JoinResult>(HubNames.Resume, joined.Token);
        Assert.True(resumed.Ok, resumed.Error);
        Assert.Equal(joined.PlayerId, resumed.PlayerId);
        await host.WaitFor(v => v.Players.Single(p => p.Name == "Wanderer").Connected);
        var bad = await back.Connection.InvokeAsync<JoinResult>(HubNames.Resume, "not-a-token");
        Assert.False(bad.Ok);
    }

    [Fact]
    public async Task Kicked_players_are_told_and_lose_access()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        await using var guest = await TestClient.Connect(fx.Factory);
        var created = await host.Create("Host", Fast());
        var joined = await guest.Join(created.RoomCode, "Troublemaker");
        Assert.True((await host.Host(HostAction.Kick, c => c.TargetPlayerId = joined.PlayerId)).Ok);
        var end = DateTime.UtcNow.AddSeconds(3);
        while (guest.Removed == null && DateTime.UtcNow < end) await Task.Delay(20);
        Assert.NotNull(guest.Removed);
        Assert.False((await guest.Player(PlayerAction.SetReady, c => c.Flag = true)).Ok);
        var resumed = await guest.Connection.InvokeAsync<JoinResult>(HubNames.Resume, joined.Token);
        Assert.False(resumed.Ok);
    }

    [Fact]
    public async Task Clues_and_positions_never_reach_the_wrong_clients()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        var s = Fast();
        s.Players.SeekerCount = 1;
        s.Timing.HidingSeconds = 10;
        var created = await host.Create("Host", s);
        await using var a = await TestClient.Connect(fx.Factory);
        await using var b = await TestClient.Connect(fx.Factory);
        await a.Join(created.RoomCode, "Alpha");
        await b.Join(created.RoomCode, "Bravo");
        foreach (var c in new[] { host, a, b })
        {
            await c.Player(PlayerAction.SetReady, x => x.Flag = true);
            await c.Player(PlayerAction.SetPositionSharing, x => x.Flag = true);
        }
        await host.Host(HostAction.StartMatch);
        await host.Host(HostAction.NextRound); // skip preparation
        await host.Host(HostAction.NextRound); // skip hiding
        await host.WaitFor(v => v.Phase == GamePhase.Seeking);
        var clients = new[] { host, a, b };
        foreach (var c in clients) await c.WaitFor(v => v.Phase == GamePhase.Seeking);
        var hiders = clients.Where(c => c.View!.You.Role == PlayerRole.Hider).ToList();
        var seeker = clients.Single(c => c.View!.You.Role == PlayerRole.Seeker);
        foreach (var h in hiders)
            await h.Connection.InvokeAsync(HubNames.ReportPosition, new PositionReport { TerritoryId = 132, X = 777.25f, Z = -333.5f });

        Assert.True((await hiders[0].Player(PlayerAction.SubmitClue, x => x.Text = "Near the big tree")).Ok);
        await seeker.WaitFor(v => v.Clues.Count == 1);
        await Task.Delay(200);
        Assert.Empty(hiders[1].View!.Clues);
        foreach (var c in clients)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(c.View);
            Assert.DoesNotContain("777.25", json);
            Assert.DoesNotContain("-333.5", json);
        }
    }

    [Fact]
    public async Task Rapid_fire_commands_are_rate_limited()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        await host.Create("Spammer", Fast());
        var results = new List<CommandResult>();
        for (var i = 0; i < 60; i++) results.Add(await host.Player(PlayerAction.SetReady, c => c.Flag = i % 2 == 0));
        Assert.Contains(results, r => r.Error.Contains("too quickly"));
    }

    [Fact]
    public async Task Host_can_rotate_the_room_code()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        var created = await host.Create("Host", Fast());
        Assert.True((await host.Host(HostAction.RotateCode)).Ok);
        var v = await host.WaitFor(x => x.RoomCode != created.RoomCode);
        await using var late = await TestClient.Connect(fx.Factory);
        Assert.False((await late.Join(created.RoomCode, "Old Code")).Ok);
        Assert.True((await late.Join(v.RoomCode, "New Code")).Ok);
    }

    [Fact]
    public async Task Simulated_bots_play_a_round_and_stats_are_recorded()
    {
        await using var host = await TestClient.Connect(fx.Factory);
        var s = Fast();
        s.Players.SeekerCount = 1;
        s.Timing.SeekingSeconds = 60;
        var profile = Guid.NewGuid().ToString();
        var created = await host.Connection.InvokeAsync<JoinResult>(HubNames.CreateRoom,
            new CreateRoomRequest { DisplayName = "Host", ProfileKey = profile, Settings = s, ShareStats = true, PublicLeaderboard = true });
        Assert.True(created.Ok);
        for (var i = 0; i < 3; i++) Assert.True((await host.Host(HostAction.AddBot)).Ok);
        await host.Player(PlayerAction.SetReady, x => x.Flag = true);
        await host.Host(HostAction.StartMatch);
        await host.Host(HostAction.NextRound);
        await host.Host(HostAction.NextRound);
        await host.WaitFor(v => v.Phase == GamePhase.Seeking);
        Assert.True((await host.Host(HostAction.EndRound)).Ok);
        await host.WaitFor(v => v.Phase == GamePhase.RoundResults && v.LastRound != null);

        var history = await host.Connection.InvokeAsync<List<MatchHistoryEntry>>(HubNames.GetHistory, profile);
        Assert.Single(history);
        var board = await host.Connection.InvokeAsync<List<LeaderboardEntry>>(HubNames.GetLeaderboard,
            new LeaderboardQuery { Scope = LeaderboardScope.Personal, ProfileKey = profile });
        Assert.Equal(1, board.Single().Games);
        var export = await host.Connection.InvokeAsync<string>(HubNames.ExportMyData, profile);
        Assert.Contains("rounds", export);
        Assert.True((await host.Connection.InvokeAsync<CommandResult>(HubNames.DeleteMyData, profile)).Ok);
        Assert.Empty(await host.Connection.InvokeAsync<List<MatchHistoryEntry>>(HubNames.GetHistory, profile));
    }
}
