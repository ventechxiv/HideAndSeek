# Hide and Seek — Roadmap and feature checklist

Legend: **Done** = built and covered by automated tests · **Built** = implemented, needs an in-game check · **Fallback** = requested behaviour limited by the game/platform; a safe alternative is built and the full version stays here · **Planned** = not built yet.

Status as of 2026-12-06 (v0.1.0). Automated: 81 tests passing (engine, chaos, hints, information leaks, simulated tournaments, real SignalR server).

## Phase 1 — Foundation
| Item | Status |
|---|---|
| Verify Dalamud API 15 / .NET 10 / packages / restrictions | Done (ARCHITECTURE §1) |
| Solution: Plugin, Core, Server, Protocol, Tests | Done |
| Core models, authoritative state machine (13 states, validated transitions) | Done |
| Versioned plugin settings with migration + broken-file backup | Built |
| Initial ImGui windows | Built |
| Automated tests | Done |

## Phase 2 — Multiplayer
| Item | Status |
|---|---|
| ASP.NET Core SignalR server, per-room locking, tick loop | Done |
| Create / join by room code (HS-XXXXXX, 887M codes), rotate code, lock lobby | Done |
| Ready checks (unready players become spectators at timeout) | Done |
| Roles: random, manual (host picks), rotation | Done |
| Synchronized timers (absolute server timestamps + median clock offset) | Built |
| Reconnection (token resume, auto-reconnect, plugin reload resume ≤2 h) | Done (server), Built (plugin) |
| Host migration after 30 s disconnect; manual transfer | Done |
| Server restart recovery (SQLite room snapshots) | Built — restore path not covered by a test yet |
| Central hosting | **Decision needed**: no public server is run by this project yet (see SERVER_SETUP.md costs) |

## Phase 3 — Classic gameplay
| Item | Status |
|---|---|
| Classic mode | Done |
| Catch request → hider confirm / dispute → host adjudication; timeout → host | Done |
| Catch by in-game target (salted name@world hash) or from list | Done (server), Built (plugin target read) |
| Cooldowns, immunity, lives, duplicate + simultaneous catch resolution | Done |
| Round results, scoring, survival points | Done |
| In-game HUD (mockup layout) | Built |
| Full multiplayer match | Done with simulated clients; **in-game check pending** |

## Phase 4 — Additional modes
| Item | Status |
|---|---|
| Hide and Sneak (relocation, cooldown, optional catch distance) | Done |
| Kitty Infection (conversion, original vs converted, last hider wins) | Done |
| Sardines (secret finds; all "Found" claims go to the sardine to prevent probing) | Done |
| Hide in Plain Sight (wrong-guess penalty, guess limit, themed rounds via house rules) | Done |
| Mode-specific objectives and scoring | Done |

## Phase 5 — Kitty Chaos
| Item | Status |
|---|---|
| Data-driven event definitions (id, name, modes, roles, weight, duration, cooldown, min players, conditions, conflicts, completion, penalty, reward, notification, sound) | Done |
| All 18 initial events | Done (each fires under its conditions in tests) |
| Host config: interval, per-event enable/weight, max simultaneous, difficulty, repeats, targeting | Done |
| Manual trigger with reason when refused; end event early | Done |
| Conflict prevention (e.g. Silent Paws vs relocation events) | Done |
| Banner notifications (position, duration, animation), sounds | Built |
| Movement/emote verification | **Fallback**: self-confirm or honour + host override. Dinner Time auto-confirms locally when your own position is inside the checkpoint |

## Phase 6 — Advanced
| Item | Status |
|---|---|
| Manual clues, clue requests, timed clues | Done |
| Zone hints (coarse sector of the play area), hot/cold bands | Done |
| Rate limits: per seeker + room-wide budget against triangulation; Blind Hunter / Hot Pursuit / last-hider boost | Done |
| Optional proximity catch validation (both players opt in) | Done |
| Play area: territory, extra territories, circle/rectangle, height band, checkpoints, local leave warnings + host report | Built |
| Visual boundary editor on the map | **Planned** (fallback: "use my position" editor) |
| Housing ward/plot specific areas | **Planned** (fallback: territory id + extra territories + host review) |
| Spectator mode (no clues, no positions, no secret targets) | Done |
| Rule presets: built-in, saved, import/export JSON | Done (core), Built (UI) |
| Tournament: rounds, mode rotation/random, seeker rotation, tie-breaks, bonus points, champion | Done |
| Prize tracker (record + delivered flag only) | Done |
| Awards (10, themed or neutral, individually toggleable) | Done |
| Leaderboards: lobby, personal, all-time opt-in; mode and standard/customized filters | Done |
| "Current tournament" board | Done via lobby standings |
| Friends / community group boards | **Planned** (needs a group concept on the server) |
| Match history, export and delete own data | Done |
| Sleepy Kitty (stationary time) | Built — only for players sharing position |

## Phase 7 — Public release preparation
| Item | Status |
|---|---|
| Docs: README, ARCHITECTURE, ROADMAP, CHANGELOG, PRIVACY, SERVER_SETUP, GAME_MODES, TESTING | Done |
| Changelog window after updates | Built |
| First-time setup wizard | Built |
| Accessibility: UI/HUD scale, colourblind palette, light/dark, text labels on every colour | Built |
| Localization infrastructure (`Loc.T`, `loc/<lang>.json`) | Built for HUD labels; **remaining UI strings still to be wrapped** |
| Project licence (MIT) and dependency licences | Done (see README) |
| Release packaging (DalamudPackager `latest.zip`) | Built (Release build) |
| Custom repository JSON / official repo submission | **Planned**. Official repository eligibility is **not** claimed: it needs review by the Dalamud plugin approval team, which is subjective, and this plugin depends on an external server |
| In-game verification of every window and the target/identity read | **Pending** |

## Known gaps to revisit
- Second Chance only revives caught hiders who are out of play (not ones who became seekers).
- Spectator chat is not built (announcements are the activity log). Planned with moderation in mind.
- Hotkeys are limited to a fixed key list with Ctrl.
