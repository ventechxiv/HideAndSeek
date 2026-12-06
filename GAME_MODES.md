# Game modes, chaos events and presets

All rules are enforced by the server where the server can know them (phases, timers, roles, catches, lives, scores, chaos). Rules about how you move or emote in game can't be seen by the server; they rely on honour, self-confirmation and the host's decisions. The plugin never moves your character or acts for you.

## Common flow

Lobby → Ready check → Role assignment → Preparation → **Hiding** (seekers wait) → **Seeking** → Round end → Results → next round or Match complete. The host can pause/resume, skip a phase, restart the round, or cancel.

**Catching.** The seeker targets the hider in game (or picks them from the list) and presses **Catch**. The hider gets *Confirm / Dispute*. A dispute, or no answer before the timeout, goes to the host, who approves or rejects. Catch cooldown, spawn immunity, lives, duplicate and simultaneous catches are handled by the server. Optionally the host can require a maximum catch distance; this only applies when **both** players share their position, otherwise the normal confirm flow is used.

**Hints** (host chooses Manual = hand-written clues only / Limited / Enabled): clues written by hiders (shown to seekers as "a hider", never by name), clue requests, timed clues, zone hints (a sector of the play area such as "north-east, near the edge") and hot/cold bands (Freezing → Very Hot). Exact positions are never shown. Hint requests are rate-limited per seeker and per room.

## Modes

| Mode | Rules | Win condition |
|---|---|---|
| **Classic Hide and Seek** | Hiders hide during the countdown and stay put once seeking starts (unless the host allows relocation). | Seekers: catch every hider. Hiders: anyone still hidden when time runs out. |
| **Hide and Sneak** | Like Classic, but hiders may move during seeking, optionally with a relocation cooldown. | Same as Classic. |
| **Kitty Infection** | Each caught hider becomes a seeker immediately. Originally assigned seekers and converted seekers are tracked separately for scoring. | The last hider standing wins; if time runs out, every remaining hider wins. If everyone is infected, the original seekers win. |
| **Sardines** | One player (the sardine) hides; everyone else searches. A finder presses Found on the sardine; after the sardine confirms, the finder silently joins the spot. Finds are never announced: other searchers can't see who has found it. All Found claims go to the sardine, so nobody can probe group membership. | The sardine group wins; the last player still searching loses. |
| **Hide in Plain Sight** | Hiders blend in with glamours, emotes and scenery. Catching someone who is not a hider is a wrong guess and costs points; the host can cap guesses per seeker. Use house rules for themed rounds. | Same as Classic. |
| **Kitty Chaos** | Classic rules, hiders may move, and random chaos events fire every 30–90 s (configurable). | Same as Classic. |

Chaos events can also be switched on in other modes from the rules (except where an event lists otherwise below).

## Chaos events

Each event is a data definition (`src/HideAndSeek.Core/Chaos/ChaosCatalog.cs`): modes, affected role, weight, duration, cooldown, minimum players, conditions, conflicts, how it is judged, reward/penalty, banner text and sound. The host can enable/disable each event, change its weight, set the interval, max simultaneous events, difficulty, whether events may repeat, and targeting (one/several random players or everyone), trigger an event manually (the host is told why one can't fire) and end an event early.

How challenges are judged: **Self-confirm** — affected players press *Done* before the timer ends, otherwise it fails. **Honour** — "don't do X" challenges pass unless the host marks a player as failed. **Clue** — completed by sending a clue. The host can overrule any result.

| Event (neutral name) | Effect | Judged by | Notes |
|---|---|---|---|
| The Floor Is Lava (Forced Relocation) | Selected hiders must find a new spot | Self-confirm | Only modes that allow relocation |
| Curiosity Killed the Cat (Jump Challenge) | Selected hiders jump three times | Self-confirm | |
| Meow for Mercy (Emote Challenge) | Selected hiders perform a shown emote | Self-confirm | |
| Cat Nap (Seeker Freeze) | All seekers stand still for 10 s | Honour | |
| Catnip Overdose (Keep Moving) | Selected hiders keep moving for 10 s | Honour | |
| Dinner Time (Checkpoint Run) | Everyone goes to the host's checkpoint | Self-confirm | Needs a checkpoint and 3+ players. Auto-confirms when your own shared position is inside the checkpoint |
| Betrayal (Switch Sides) | A hider becomes a seeker | — | 4+ players, 2+ hiders |
| Lucky Paw (Shield) | A hider ignores the next catch | — | Target kept secret from seekers |
| Final Meow (Clue Demand) | Every remaining hider sends a clue | Clue | |
| Kitty Stampede (Everyone Relocates) | All hiders change spots | Self-confirm | Only modes that allow relocation |
| Silent Paws (Hider Freeze) | Hiders stay still for 20 s | Honour | |
| Double Trouble (Double Points) | Next catch scores double | — | |
| Blind Hunter (Hint Blackout) | Seeker hints disabled for 60 s | — | |
| Second Chance (Revival) | A caught, out-of-play hider returns | — | Not in Infection or Sardines |
| Hot Pursuit (Hint Boost) | Seeker hints recharge faster for 60 s | — | Needs location hints |
| False Alarm | A joke banner; nothing happens | — | |
| Nine Lives (Extra Life) | A hider gains an extra life this round | — | Target kept secret |
| Last Kitty Standing (Sudden Death) | Final countdown when few hiders remain | — | Once per round |

Conflicting events never run together (e.g. Silent Paws never overlaps a relocation or jump event).

## Presets

| Setting | Casual | Competitive | Kitty Chaos |
|---|---|---|---|
| Hiding time | 60 s | 90 s | 60 s |
| Seeking time | 10 min | 15 min | 10 min |
| Seekers | 1 | 2 | 1 |
| Hider movement | No | No | Yes |
| Mounts / flying | No | No | No |
| Hints | Manual | Limited | Enabled |
| Chaos events | Off | Off | On (every 30–90 s) |
| Lives | 1 | 1 | 2 |
| Rounds | 3 | 5 | 5 |

Presets can be cloned, saved, exported and imported as JSON. A match using changed rules is labelled *customized* on leaderboards.

## Awards

Shown with kitty names, or neutral names if the player chose neutral mode. The host can turn each one off.

| Award | Neutral | Given for |
|---|---|---|
| Sneaky Kitty | Longest Survivor | Longest surviving hider |
| Master Mouser | Top Seeker | Most catches |
| Unlucky Kitty | First Caught | First player caught (not in Sardines) |
| Speed Demon | Fastest Catch | Fastest catch after seeking began |
| Ghost Kitty | Untouchable | Never caught |
| Sleepy Kitty | Most Patient | Longest time standing still (players sharing position only) |
| Chaos Survivor | Challenge Champion | Most chaos challenges completed |
| Lucky Kitty | Luckiest Player | Most helpful chaos events received |
| Escape Artist | Escape Artist | Most catches escaped (shields, lives, overturned catches) |
| Golden Kitty | Tournament Champion | Overall match winner |
