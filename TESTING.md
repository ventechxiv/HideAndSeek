# Testing

## Automated tests

```powershell
dotnet test tests/HideAndSeek.Tests
```

81 tests (xunit v3, Microsoft.Testing.Platform). No game client needed.

| File | Covers |
|---|---|
| `EngineTests.cs` | Phase machine transitions (valid/invalid), room codes, name rules, lobby join/leave/kick/lock, ready check, role assignment (random/manual/rotation), host migration, pause/resume, settings validation, preset import/export/migration |
| `GameplayTests.cs` | Every mode end to end with a manual clock: catches, confirm/dispute/timeout, cooldowns, immunity, lives, duplicate and simultaneous catches, Infection conversion, Sardines secrecy, Hide in Plain Sight wrong guesses, scoring, awards, simulated multi-round tournaments with seeker rotation and tie-breaks |
| `ChaosAndHintTests.cs` | All 18 chaos events fire under their conditions, conflicts, manual trigger refusals with reasons, overrule, rewards/penalties; hints: bands only, rate limits and room budget, Blind Hunter/Hot Pursuit, zone sectors; information leaks (spectators get no clues, Sardines finds and secret targets hidden, positions never in any view) |
| `ServerTests.cs` | Real ASP.NET Core server via `WebApplicationFactory` and real SignalR `HubConnection`s: create/join/ready/start, bad codes and protocol versions, token reconnect, kick, clue/position isolation between clients, rate limiting, code rotation, simulated bots playing a round and recording opt-in stats |

`TestSupport.cs` has the `Sim` helper: a room on a `ManualClock` with a seeded RNG, so timers and random events are deterministic.

## Simulation without several game clients

Run the server with Simulation on:

```powershell
dotnet run --project src/HideAndSeek.Server --launch-profile Development
```

Dev-load the plugin, set the server to `http://localhost:5080`, create a lobby, then Host controls → Round tab → **Add simulated player** (repeat) and **Ready all simulated players**. Simulated players accept catches and complete some chaos challenges, so a single game client can play every mode. Never enable Simulation on a public server.

## Testing with friends (Cloudflare quick tunnel)

To let other players reach a server running on your PC, without a VPS or port forwarding:

```powershell
winget install --id Cloudflare.cloudflared -e
tools/Start-TestTunnel.ps1
```

The script starts the server (Development profile, so simulated players are allowed) unless one is already running on port 5080, opens a Cloudflare quick tunnel, and prints an address like `https://random-words.trycloudflare.com`. No Cloudflare account is needed.

Each tester:
1. Dev-loads the plugin DLL you send them (until a release exists).
2. Sets the plugin's server address to the printed `https://…trycloudflare.com` address.
3. Joins with the room code you share.

Limits: the address changes every time the tunnel restarts (testers must update it), it only works while your PC and the script are running, and quick tunnels have no uptime guarantee. Anyone with the address can reach the server, so share it only with testers. Use a real server for public play (SERVER_SETUP.md).

## In-game checklist (manual — not yet done for v0.1.0)

Things the automated tests can't reach because they need the real game:

- [ ] Plugin loads without errors in `/xllog`; `/has`, `/hideandseek` and every subcommand respond.
- [ ] Setup wizard appears on first run; changelog window appears after a version change only.
- [ ] Create a lobby, join from a second client (or add simulated players), ready check, start.
- [ ] HUD matches the mockup: phase, timer counts in sync with the other client, role, objective, players remaining, chaos banner, hint button. HUD scale/lock/opacity settings work.
- [ ] **Catch by target**: target a real player in the lobby and press Catch/`/has catch` → the hider gets the confirm prompt. Target someone not in the lobby → "not in this lobby", nothing sent about them.
- [ ] Rule warnings (mounted, flying, left play area) appear locally and in the host's report list only when the player allowed it.
- [ ] Position sharing on: hot/cold and zone hints give sensible bands; Dinner Time auto-confirms at the checkpoint. Off: hints that need positions say so.
- [ ] Sounds play (and stop when disabled); banner position/duration/animation settings apply.
- [ ] Play area editor "use my position" fills territory, centre and radius.
- [ ] Disconnect (close the game or kill the network) and reconnect → back in the same lobby with the same role. Reload the plugin mid-match → rejoins.
- [ ] Server restart mid-match → clients reconnect, timers continue.
- [ ] Results window, awards, standings, leaderboards, history, export and delete my stats.
- [ ] Colourblind palette, light theme, neutral (non-kitty) names.
- [ ] In PvP areas the plugin refuses commands and stops sending positions, and the main window says why.
- [ ] Unload the plugin: no exceptions, commands removed.

Record results and the game/Dalamud version in CHANGELOG.md when this pass is done.
