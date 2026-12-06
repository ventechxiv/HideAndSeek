# Privacy

Hide and Seek is designed to collect as little as possible. This page describes exactly what leaves your PC.

## Always sent (needed to play)

| Data | Why | Kept |
|---|---|---|
| Display name you choose | Shown to people in your lobby | While the lobby exists (max ~2 h idle) |
| Ready state, commands (catch, clue, hint requests…) | Playing the game | While the lobby exists |
| A **hash** of `your character name @ home world` salted with a per-lobby random value | Lets a seeker catch you by targeting you in game. The server compares hashes; it never receives your name in plain text | While the lobby exists |
| Hash of your targeted character when you press Catch | Same comparison. If it matches nobody in the lobby, it is discarded | Not stored |
| A random profile key (a GUID created on first run) — the server keeps only its SHA-256 | Links your opt-in statistics together | See statistics |

The plugin never reads or sends account IDs or content IDs, of you or anyone else. Players who are not in your lobby are never sent anywhere (a non-matching target hash is dropped).

## Only with your consent (all off by default except rule warnings)

| Setting | What is sent | Kept |
|---|---|---|
| **Share my position during rounds** | Your own zone id, world id, instance and coordinates, at most every 2 s, only while you are a hider or seeker in a running round | **In server memory only.** Never written to disk, never logged, never sent to any client, deleted when the round ends, when you turn sharing off, or when you disconnect |
| **Save my results** | Per-round results: mode, role, won/lost, points, catches, survival time, awards, display name | Server database, default 365 days (set by the server operator), deletable any time |
| **Show me on the all-time leaderboard** | Makes the above visible to others on the all-time board | Same |
| **Tell the host when I might break a rule** (on by default) | Short text like "Mounted" or "Left the play area" — no coordinates | While the lobby exists |

What seekers can learn from positions: only a coarse band (Freezing / Cold / Warm / Hot / Very Hot), or a sector of the play area ("north-east, toward the edge"). Hint requests are rate-limited per seeker and per room so a group of seekers cannot triangulate exact positions.

## What others in your lobby see

Your display name, ready/connection state, role (except Sardines finds, which stay secret), score, public chaos events, confirmed catches. Clues you write reach seekers without your name. Spectators never receive clues or private event targets. Only the host sees disputes and rule reports.

## Your controls

- Settings → Privacy → **Export my statistics** saves everything stored about your profile to a JSON file.
- **Delete my statistics** removes it from the server permanently.
- Leaving a lobby removes you from it immediately.

## Server operators

Self-hosted servers are run by their operators, not by the plugin author. Operators can configure retention (`StatsRetentionDays`) and must not add logging of positions or tokens. The server's own logs record room codes and errors only.

## Limits

No plugin can stop players from using other tools or simply ignoring the rules. Hide and Seek relies on fair play, consent and host adjudication; it is not cheat-proof.
