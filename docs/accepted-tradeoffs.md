# Accepted tradeoffs

Limitations RiftLive has chosen to live with, so nobody reopens them without new facts.
Each says what is lost, why it cannot be fixed here, what was rejected, and what would let the entry be removed.

## T-001 — A visible overlay can cap the game at the display refresh rate

**What is lost.** In borderless mode a topmost window over the game can stop Windows from using
Independent Flip, so DWM composes the frame and the game often sits near the refresh rate. The overlay
now hides itself outright when it has no tips and no badges, but while a badge or a tip is on screen
the window is visible.

**Why it cannot be fixed here.** It is a DWM composition behaviour; a WPF window cannot opt out of it
while staying visible over the game.

**What was rejected.** Requiring exclusive fullscreen (the capture then goes black); DXGI desktop
duplication (tried in a sibling project with no gain on the affected machines); drawing into the game's
swap chain (needs injection, out of bounds).

**What would let this entry be removed.** Windows keeping Independent Flip with a topmost layered
window, or the game offering a mode that does.

## T-002 — Augments are read by OCR, and the chosen one is confirmed by a click

**What is lost.** The augment the player actually took is not known to the app; the player marks it by
clicking its badge (only while the overlay is interactive, Ctrl+Shift+F).

**Why it cannot be fixed here.** Riot exposes neither the offered nor the chosen augments on any API.

**What was rejected.** Reading game memory or injecting into the client; requiring Overwolf.

**What would let this entry be removed.** Riot publishing the offer or the choice.

## T-003 — Badge placement follows the window height, not the real card geometry

**What is lost.** On unusual HUD scales a badge can sit off the card.

**Why it cannot be fixed here.** OCR bounds jitter during the card animations, so placing on them is worse.

**What was rejected.** Full card-frame detection. The frame colour is only an aid: on the title-strip path it is sampled at an estimated card edge to settle two names that score too close, and it answers unknown when the sample is not consistent.

**What would let this entry be removed.** Reliable card-frame detection across resolutions and skins.

## T-004 — Mayhem augment stats may be missing

**What is lost.** Without a prefetched entry a champion shows no win rate next to the grade.

**Why it cannot be fixed here.** The in-game loop is never allowed to go to the network (a sibling
project measured the cost of live scraping), so stats are prefetched during champ select, only for the
champion that was locked.

**What was rejected.** Fetching during the match.

**What would let this entry be removed.** An official Mayhem stats API, or prefetching every champion
without rate limits.

## T-005 — Stat Anvil, elixir and boots hints are heuristics

**What is lost.** They can be wrong. Each states its reason so the player can judge it.

**Why it cannot be fixed here.** No public source ranks Stat Shards, and Riot publishes no Mayhem item
data conditioned on the enemy team.

**What was rejected.** Presenting them as statistics.

**What would let this entry be removed.** Public Mayhem shard and elixir data.

## T-006 — Calibration is per window size

**What is lost.** After a mid-match resize the next read scans the whole band once.

**Why it cannot be fixed here.** The title strips are pixel positions learned from one full scan.

**What was rejected.** Normalised-only positions, which are less accurate on non-16:9 screens.

**What would let this entry be removed.** Card layout detection that does not depend on a calibrated size.

## T-007 — Enemy items are not read

**What is lost.** Hints cannot react to what enemies actually bought (armor, magic resist, healing),
only to their champions' kits.

**Why it cannot be fixed here.** The Live Client API data this app parses gives items only for the local
player.

**What was rejected.** Screen-reading the scoreboard.

**What would let this entry be removed.** The API exposing every player's items.
