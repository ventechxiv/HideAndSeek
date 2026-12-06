# Hide and Seek

A multiplayer hide-and-seek minigame plugin for Final Fantasy XIV (Dalamud), for friends, Free Companies, community groups and event organizers.

- Private lobbies with short room codes — no party needed, works across worlds and data centres.
- Six modes: **Classic**, **Hide and Sneak**, **Kitty Infection**, **Sardines**, **Hide in Plain Sight**, **Kitty Chaos**.
- **Kitty Chaos**: 18 random events (The Floor Is Lava, Curiosity Killed the Cat, Betrayal, Lucky Paw, Last Kitty Standing…).
- Fair catches: the seeker targets the player in game and presses Catch; the hider confirms or the host decides.
- Opt-in hints (clues, zone, hot/cold bands), scoring, awards, tournaments, prize tracker, leaderboards.
- Neutral mode for players who prefer no kitty theming.

The plugin **never** moves your character, targets anyone for you, uses actions, or blocks your controls. Movement rules are voluntary.

## Install (players)

1. Until a public repository exists, add the custom repository your community gives you in Dalamud Settings → Experimental → Custom Plugin Repositories, or dev-load the DLL (below).
2. Run `/has`. The setup wizard asks for a display name, the server address, and privacy choices.
3. Create a lobby and share the code, or `/has join HS-XXXXXX`.

Everyone in a lobby must use the same synchronization server. See [SERVER_SETUP.md](SERVER_SETUP.md).

## Commands

| Command | |
|---|---|
| `/hideandseek`, `/has` | Main window |
| `/has join CODE` | Join a lobby |
| `/has leave` | Leave the lobby |
| `/has ready` | Toggle ready |
| `/has catch` | Catch your current target (seekers) |
| `/has hint [zone\|clue]` | Hot/cold hint, zone hint, or ask for a clue |
| `/has hud` | Show/hide the HUD |
| `/has host` | Host controls |
| `/has lobby` | Lobby window |
| `/has settings` | Settings |

## Build (developers)

Requires the .NET 10 SDK and XIVLauncher with Dalamud (dev hooks at `%AppData%\XIVLauncher\addon\Hooks\dev`).

```powershell
dotnet build HideAndSeek.slnx -c Debug
dotnet test tests/HideAndSeek.Tests
dotnet run --project src/HideAndSeek.Server --launch-profile Development
```

Dev-load `src/HideAndSeek.Plugin/bin/Debug/HideAndSeek.dll` (Dalamud Settings → Experimental → Dev Plugin Locations), then set the server to `http://localhost:5080` in the plugin. The Development server allows simulated players (host controls → Add simulated player), so one game client can test a full match.

A Release build produces `src/HideAndSeek.Plugin/bin/Release/HideAndSeek/latest.zip` (DalamudPackager).

## Documentation

- [ARCHITECTURE.md](ARCHITECTURE.md) — verified platform facts, design, authority model, privacy design, known limitations
- [ROADMAP.md](ROADMAP.md) — feature checklist and status per phase
- [GAME_MODES.md](GAME_MODES.md) — rules of every mode and chaos event
- [SERVER_SETUP.md](SERVER_SETUP.md) — hosting, deployment, costs, configuration
- [PRIVACY.md](PRIVACY.md) — what is collected, why, and for how long
- [TESTING.md](TESTING.md) — automated tests, simulation, in-game checklist
- [CHANGELOG.md](CHANGELOG.md)

## Status

v0.1.0: all modes, chaos events, server and UI are built; the engine and server are covered by 81 automated tests. The plugin UI and in-game reads still need an in-game pass (TESTING.md). Not affiliated with or approved by Square Enix. Not submitted to the official Dalamud repository; eligibility is not claimed.

## Licences of dependencies

| Dependency | Licence |
|---|---|
| Dalamud, Dalamud.NET.Sdk, FFXIVClientStructs, Lumina | AGPL-3.0 / MIT (provided by the Dalamud environment) |
| Microsoft.AspNetCore.SignalR.Client, ASP.NET Core | MIT |
| Microsoft.Data.Sqlite, SQLitePCLRaw | MIT / Apache-2.0; SQLite is public domain |
| xunit.v3, Microsoft.AspNetCore.Mvc.Testing (tests only) | Apache-2.0 / MIT |

Choose a licence for this project before publishing (AGPL-3.0 is the common choice for Dalamud plugins because Dalamud itself is AGPL).
