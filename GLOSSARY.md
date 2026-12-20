# Glossary

The project's own words. Each term names one concept with one home in the code, so reviews and
issues can use it without re-explaining. Add a term only when it is load-bearing.

## Modules

- **Match** (`Match.cs`) — one parsed sample of the Live Client feed: teams, players, the local player, items and defenses. It is a snapshot, not a game.
- **Roster** (`History.cs`) — the loading-screen view of the game the League client is about to start: teams, picks, party, mastery and rank details.
- **MatchHistory** (`History.cs`) — fetches the recent finished games from the League client, merges verified results and retains ranks and live snapshots.
- **TeamStats** (`TeamStats.cs`) — pure aggregation over finished games: damage split, farm/damage pace and team damage estimates. Built from `FinishedGame[]`, never from a client.
- **Result** (`History.cs`) — one finished game plus the local player's row in it.
- **DraftSession** (`LeagueClient.cs`) — one champ-select frame: both teams, actions, timer, bans, trades and the local player's turn.
- **Queues** (`Queues.cs`) — the queue, mode and lane vocabulary: ids and tokens in, stable keys or display text out.
- **Failure** (`Failure.cs`) — the app-wide classification of an exception by what a caller can do about it (`Cancelled`, `ClientGone`, `Unavailable`, `Malformed`, `Storage`, `Rejected`, `Unexpected`), not by its cause.
- **LiveSession** (`LiveSession.cs`) — one match's lifecycle around the League client, reported as `LiveEvent`s: session started, roster loaded, game ended, ranked result, history ready, results released.
- **LobbySession** (`LobbySession.cs`) — the lobby poll state: current client and phase, queue list, revision guard, resolved names.
- **AugmentSession** (`AugmentSession.cs`) — the Mayhem augment decisions: the shown offer, the confirmed augment, elixir clock, badge grades, pick order and hint lines.

## Terms

- **Seam** — a place where behaviour can change without editing in that place. One adapter means a hypothetical seam; two adapters mean a real one.
- **Deep module** — a module whose interface is small relative to the behaviour behind it.
- **Accepted tradeoff** (`docs/accepted-tradeoffs.md`) — a known limit the project chose to live with; do not reopen it without new facts.
