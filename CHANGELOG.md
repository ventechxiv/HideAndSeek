# Changelog

## 0.1.0 — 2026-12-06 (unreleased)

First development build. Built against Dalamud API 15 / .NET 10.

- Six modes: Classic, Hide and Sneak, Kitty Infection, Sardines, Hide in Plain Sight, Kitty Chaos.
- 18 data-driven Kitty Chaos events with host configuration, manual triggers and overrules.
- Lobbies with room codes (2–24 players), ready checks, roles (random/manual/rotation), reconnection, host migration, spectators.
- Catch requests with confirm/dispute/host adjudication, cooldowns, immunity, lives.
- Opt-in hints: clues, zone sectors, hot/cold bands, with rate limits against triangulation. Positions are never sent to other players.
- Scoring, 10 awards, tournaments with tie-breaks and a prize tracker, opt-in leaderboards and history with export/delete.
- Presets Casual / Competitive / Kitty Chaos; save, import and export rules.
- Windows: main, lobby, host controls, HUD, results, setup wizard, changelog. Accessibility options and neutral mode.
- Synchronization server (ASP.NET Core + SignalR + SQLite) with restart recovery and rate limits.
- Clues are anonymous: seekers see "Clue from a hider", never the sender's name.
- 81 automated tests. In-game verification still pending (see TESTING.md).
