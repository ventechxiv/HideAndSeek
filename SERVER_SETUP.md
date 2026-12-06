# Synchronization server setup

Every player in a lobby connects to the same server (`HideAndSeek.Server`, ASP.NET Core + SignalR + SQLite). It holds the authoritative game state, the timers and the rule checks. It is small: one process, one SQLite file, no other services.

> **Status:** this project does not run a public server yet. A community or event organizer has to host one, or a central server has to be decided on (see Costs).

## Quick start (local / LAN test)

```powershell
dotnet run --project src/HideAndSeek.Server --launch-profile Development
```

This listens on `http://localhost:5080` with **Simulation on** (host tools can add simulated players). `GET /health` returns `{"status":"ok","protocol":1,...}`. In the plugin, Settings → Server → `http://localhost:5080`.

## Production deployment (Linux VPS)

1. Publish:
   ```powershell
   dotnet publish src/HideAndSeek.Server -c Release -o publish/server
   ```
   Copy `publish/server` to e.g. `/opt/hideandseek` (requires the ASP.NET Core 10 runtime on the server, or publish with `--self-contained -r linux-x64`).

2. systemd unit `/etc/systemd/system/hideandseek.service`:
   ```ini
   [Unit]
   Description=Hide and Seek server
   After=network.target

   [Service]
   WorkingDirectory=/opt/hideandseek
   ExecStart=/usr/bin/dotnet /opt/hideandseek/HideAndSeek.Server.dll --urls http://127.0.0.1:5080
   Environment=ASPNETCORE_ENVIRONMENT=Production
   Environment=HideAndSeek__DataDirectory=/var/lib/hideandseek
   User=hideandseek
   Restart=always
   RestartSec=5

   [Install]
   WantedBy=multi-user.target
   ```
   Create the user and data folder (`useradd -r hideandseek`, `mkdir -p /var/lib/hideandseek && chown hideandseek /var/lib/hideandseek`), then `systemctl enable --now hideandseek`.

3. **TLS reverse proxy** (required for public servers — players connect with `https://`). Caddy example (`/etc/caddy/Caddyfile`), which gets a certificate automatically and supports WebSockets:
   ```
   hs.example.org {
       reverse_proxy 127.0.0.1:5080
   }
   ```
   nginx works too; it needs `proxy_http_version 1.1`, `proxy_set_header Upgrade $http_upgrade`, `proxy_set_header Connection "upgrade"`, `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for` and a `proxy_read_timeout` above 30 s.

   The server reads the client IP from `X-Forwarded-For` only when the proxy is on the same machine (loopback), so per-IP rate limits work behind Caddy/nginx and can't be spoofed by clients. If the proxy runs elsewhere (another container/host), add it to `ForwardedHeadersOptions.KnownProxies` in `Program.cs`.

4. Players set the server address to `https://hs.example.org`.

A Windows server works the same way (`HideAndSeek.Server.exe --urls ...` as a service, IIS or Caddy in front).

## Configuration

`appsettings.json` → section `HideAndSeek`, or environment variables `HideAndSeek__<Name>`.

| Setting | Default | |
|---|---|---|
| `DataDirectory` | `data` | Folder for `hideandseek.db` (room snapshots + opt-in statistics). Relative to the app folder |
| `Simulation` | `false` | Allows simulated players. **Keep off on any public server** (the server logs a warning if it's on in Production) |
| `MaxRooms` | 2000 | |
| `EmptyRoomMinutes` | 30 | Close rooms with nobody connected |
| `IdleRoomMinutes` | 120 | Close rooms with no activity; their codes expire |
| `StatsRetentionDays` | 365 | Opt-in statistics older than this are deleted (0 = keep) |
| `CreateRoomsPerIpPer10Minutes` | 6 | |
| `JoinAttemptsPerIpPerMinute` | 20 | Slows down room-code guessing |
| `CommandsPerSecond` / `CommandBurst` | 10 / 30 | Per-connection command rate |

Messages are capped at 32 KB. Logging uses the standard `Logging` section; the server never logs positions, tokens or identity hashes.

## Restarts and backups

Room state is saved to SQLite every ~2 s, and rooms are restored on start, so players reconnect to the same lobby after a restart (timers continue from absolute timestamps). Positions are memory-only and are not restored; clients resend them.

Back up `hideandseek.db` (it holds statistics). Stop the service or use `sqlite3 hideandseek.db ".backup backup.db"`.

## Costs

Rough guide (check current prices):

| Option | Monthly | Notes |
|---|---|---|
| Small VPS (1 vCPU, 1–2 GB RAM) | ~$5–10 | Enough for many concurrent lobbies (each room is a few KB; positions every 2 s per sharing player) |
| Domain name | ~$1 (≈$12/year) | Needed for a TLS certificate; or use a free subdomain service |
| TLS certificate | Free | Let's Encrypt via Caddy/certbot |
| Home PC / LAN | Free | Fine for a private group; needs port forwarding or a tunnel for remote players |

A central server for all players would also need: uptime monitoring (`/health`), backups, a privacy contact, and someone responsible for moderation reports. That decision is open (ROADMAP Phase 2).

## Updating

Protocol changes bump `ProtocolInfo.Version`; clients with a different version are told to update. Update the server and the plugin together when the protocol changes.
