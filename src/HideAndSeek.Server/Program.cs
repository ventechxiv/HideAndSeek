using HideAndSeek.Protocol;
using HideAndSeek.Server;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.Section));
builder.Services.AddSingleton(sp =>
{
    var o = sp.GetRequiredService<IOptions<ServerOptions>>().Value;
    var dir = Path.IsPathRooted(o.DataDirectory) ? o.DataDirectory : Path.Combine(builder.Environment.ContentRootPath, o.DataDirectory);
    return new Database(Path.Combine(dir, "hideandseek.db"));
});
builder.Services.AddSingleton<RoomStore>();
builder.Services.AddSingleton<StatsStore>();
builder.Services.AddSingleton<RateLimits>();
builder.Services.AddSingleton<RoomManager>();
builder.Services.AddHostedService<TickService>();
builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 32 * 1024;
    o.EnableDetailedErrors = false;
    o.KeepAliveInterval = TimeSpan.FromSeconds(10);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
    o.MaximumParallelInvocationsPerClient = 1;
});

// Behind a reverse proxy on the same machine (nginx/Caddy), take the client IP from X-Forwarded-For so
// per-IP rate limits apply to players, not to the proxy. By default only loopback proxies are trusted.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto);

var app = builder.Build();
var options = app.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
if (options.Simulation && app.Environment.IsProduction())
    app.Logger.LogWarning("Simulation (bots) is enabled in Production. Disable HideAndSeek:Simulation on public servers.");

app.UseForwardedHeaders();

app.MapHub<GameHub>(ProtocolInfo.HubPath);
app.MapGet("/", () => Results.Text("Hide and Seek synchronization server. Connect with the Hide and Seek Dalamud plugin."));
app.MapGet("/health", (RoomManager rooms) => Results.Json(new
{
    status = "ok",
    protocol = ProtocolInfo.Version,
    rooms = rooms.RoomCount,
    connections = rooms.ConnectionCount,
}));

// Make sure rooms are restored before the first client connects.
_ = app.Services.GetRequiredService<RoomManager>();
app.Run();

/// <summary>Drives room timers (~2 Hz), saves snapshots, prunes old statistics.</summary>
public sealed class TickService(RoomManager rooms, StatsStore stats, IOptions<ServerOptions> options, ILogger<TickService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastSave = DateTime.UtcNow;
        var lastPrune = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await rooms.TickAll();
                if (DateTime.UtcNow - lastSave > TimeSpan.FromSeconds(2))
                {
                    rooms.SaveDirty();
                    lastSave = DateTime.UtcNow;
                }
                if (options.Value.StatsRetentionDays > 0 && DateTime.UtcNow - lastPrune > TimeSpan.FromHours(6))
                {
                    stats.Prune(DateTimeOffset.UtcNow.AddDays(-options.Value.StatsRetentionDays).ToUnixTimeMilliseconds());
                    lastPrune = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Tick failed");
            }
        }
        rooms.SaveDirty();
    }
}

public partial class Program;
