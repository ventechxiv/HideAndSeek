# Hide and Seek — Architecture

Written 2026-12-06 before feature code, kept current as the code changes.

## 1. Verified platform facts

Checked on this machine, not assumed:

| Item | Value | How verified |
|---|---|---|
| Dalamud | 15.0.4.2 (API 15) | `%AppData%\XIVLauncher\addon\Hooks\dev\Dalamud.deps.json` |
| Runtime | .NET 10 (`net10.0`, `Microsoft.WindowsDesktop.App`) | `Dalamud.runtimeconfig.json` |
| Plugin SDK | `Dalamud.NET.Sdk/15.0.0` (latest on nuget.org) | nuget.org flat container |
| SignalR client / server | `Microsoft.AspNetCore.SignalR.Client` 10.0.15; server is in the ASP.NET Core 10 shared framework | nuget.org |
| SQLite | `Microsoft.Data.Sqlite` 10.0.15 | nuget.org |
| Local player | `IObjectTable.LocalPlayer`, `IPlayerState.CharacterName/HomeWorld/CurrentWorld` | Dalamud.xml |
| Target | `ITargetManager.Target` → `IPlayerCharacter.Name`, `.HomeWorld` (RowRef<World>) | Dalamud.xml |
| Zone | `IClientState.TerritoryType`, `.MapId`, `.Instance`, `TerritoryChanged` | Dalamud.xml |
| Movement flags | `ConditionFlag.Mounted`, `InFlight`, `Jumping`, `Diving`, `BetweenAreas` | Dalamud.xml |
| Keys | `IKeyState[VirtualKey]` (read only) | Dalamud.xml |
| Sound | `UIGlobals.PlayChatSoundEffect` (ClientStructs) | symbol present in FFXIVClientStructs.dll, signature confirmed by compile |
| Toasts | `INotificationManager.AddNotification` | Dalamud.xml |

Dalamud plugin rules (dalamud.dev, *Plugin Restrictions*) that shape the design:

- No automatic interaction with game servers; nothing is sent to the game on the player's behalf. The plugin only reads local state and talks to **its own** service.
- No collecting account IDs of other characters "in any form". We never read or send `ContentId`. Target matching uses a salted hash of `name@homeworld` (see §5).
- No advantage in competitive/PvP content. The plugin refuses to run match features in PvP territories (`IClientState.IsPvP`).
- Official repository eligibility is **not** claimed; review is subjective. See ROADMAP Phase 7.

## 2. Solution layout

```
HideAndSeek.Protocol   DTOs and enums shared by server and plugin. No logic, no dependencies.
HideAndSeek.Core       The game: state machine, modes, catches, chaos engine, hints, scoring,
                       awards, tournaments, role-filtered views. Pure C#, deterministic
                       (injected clock + RNG). No Dalamud, no ASP.NET.
HideAndSeek.Server     ASP.NET Core + SignalR. Rooms, tokens, rate limits, tick loop,
                       SQLite stats + room snapshots. Hosts Core as the authority.
HideAndSeek.Plugin     Dalamud plugin: ImGui windows, HUD, commands, SignalR client,
                       local game reads (framework thread only), local settings.
HideAndSeek.Tests      xunit v3: Core unit tests, simulated multiplayer matches,
                       in-process server tests over real SignalR (TestServer).
```

Dependency direction: `Plugin → Core → Protocol`, `Server → Core → Protocol`. Core never references Dalamud or ASP.NET.

## 3. Authority model

The **server is the only authority**. Clients send *intents* (ready, request catch, submit clue, host commands). The server validates the actor's permissions and the current phase, applies the change through `GameEngine`, and pushes a **per-player filtered** `RoomView` to every connection in the room.

- A client can never set its own role, score, lives, phase or winner. There is no message for it.
- Every command carries a per-player sequence number; the engine ignores duplicates and stale sequence numbers (idempotent retries after reconnect).
- Every `RoomView` carries a monotonically increasing `Version`; clients drop older views (out-of-order delivery).
- Timers are absolute server timestamps (`PhaseEndsAtMs`). Clients estimate `serverOffset` from `Ping` round trips (median of the last samples), so a client's countdown never drifts away from the server's. Pausing stores the remaining milliseconds.

## 4. Game engine (Core)

```
GameEngine            Entry point: Apply(command, actor, now) and Tick(now). Holds no I/O.
  PhaseMachine        Explicit transition table for the 13 states; anything else throws.
  IGameMode           Classic, HideAndSneak, KittyInfection, Sardines, HideInPlainSight, KittyChaos
  CatchService        Requests, confirmation, disputes, cooldowns, immunity, lives, duplicates
  ChaosEngine         Data-driven ChaosEventDefinition catalog, weighted scheduler, conflicts
  HintService         Clues, zone hints, hot/cold bands, rate limits, last-hider boost
  ScoringService      Points ledger with reasons; AwardCalculator at round end
  TournamentService   Cumulative standings, mode rotation, seeker rotation, tie-breaks, prizes
  ViewBuilder         Builds the RoomView a specific player is allowed to see
```

`Room` is plain serializable data, so the server can snapshot it to SQLite and restore after a restart. Positions are **not** part of `Room`; they live in a separate in-memory `PositionCache` that is never serialized.

### State machine

```
Lobby → ReadyCheck → RoleAssignment → Preparation → Hiding → Seeking ⇄ SuddenDeath
                                                            ↘            ↘
                                                             RoundResults → Intermission → RoleAssignment …
                                                             RoundResults → TournamentResults → Completed
Any running phase ⇄ Paused   ·   any non-final phase → Cancelled   ·   Completed/Cancelled → Lobby (rematch)
```

## 5. Identity and privacy

- **Player id**: random server-issued GUID per room membership.
- **Profile key**: random GUID created by the plugin on first run and kept in its config. Used only to attach opt-in statistics to the same person across matches. Not derived from any game identifier.
- **Target matching**: the plugin sends `SHA-256(roomSalt + lowercase(name@homeworldId))` for itself on join, and the same hash of its current target when catching. The server compares hashes. Names of non-participants never leave the PC; a hash of a bystander's name is compared and discarded, never stored.
- **Positions**: only with explicit opt-in (off by default), only while the player is a Hider or Seeker in a running round, at most every 2 s, kept in memory on the server, cleared at round end, never logged, never in any `RoomView`. Seekers only ever receive a proximity *band*.
- **Session tokens**: 256-bit random, sent once, stored server-side as SHA-256 hashes.

## 6. Networking

- SignalR hub at `/hub`, JSON protocol, WebSockets preferred. TLS is terminated by Kestrel or a reverse proxy; the plugin warns on any non-HTTPS server other than localhost.
- Max message 32 KB; per-connection token bucket; per-IP limits on room creation and join attempts.
- Room codes: `HS-` + 6 characters from a 31-letter unambiguous alphabet (≈ 887 million codes). The mockup's 4-digit code was too guessable for public rooms. Codes expire with the room (idle 2 h) and the host can rotate the code.
- Reconnection: `WithAutomaticReconnect` + `Resume(token)`. Disconnected players keep their slot for the configured grace period. A disconnected host is replaced after 30 s by the longest-connected player (host migration).
- Server restart: rooms are snapshotted to SQLite after every change (debounced) and restored on startup; clients resume with their tokens.

## 7. Plugin

- **Framework thread only** for game reads (`IFramework.Update`): own identity, position, territory, target, conditions.
- SignalR callbacks run on the thread pool; they only swap the latest `RoomView` into a field and enqueue notices. Drawing reads that field.
- Windows: Main (tabs), Lobby, Host panel, HUD, Results, Setup wizard, Changelog. Chaos toasts draw inside a borderless overlay window.
- Settings: versioned JSON with explicit migrations (`PluginSettings.Version`).
- The plugin never moves the character, targets anyone, uses actions, or blocks controls. Movement rules are voluntary; local detection only *reports* possible violations to the host.

## 8. Known limitations (kept on the roadmap)

| Requested | Limitation | Fallback |
|---|---|---|
| Verified jumps / emotes / "remain stationary" | No reliable per-action verification for other players | Self-confirmation; host adjudicates disputes. Local client can measure own movement for Silent Paws / Cat Nap / Catnip as advisory info |
| Catch distance | Needs both players' positions | Only when both opted in; otherwise confirmation by hider or host |
| Housing interiors / indoor rules | Housing ward/plot ids not verified yet | Territory id + host review |
| Boundary editor | Map-overlay drawing not built | Numeric editor + "use my position" for centres/corners |
| Cheat-proofing | Impossible: players can ignore rules or use other tools | Fair play, consent, host adjudication |
