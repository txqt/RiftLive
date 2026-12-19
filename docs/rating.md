# Rating

RiftLive ranks the players of one finished game and can label the best on each side. The formula is its own:
it does not reproduce Riot's, WeGame's or any other tool's rating. The code is in `Ratings.cs`, this page
describes exactly what it does.

## Per-game score

For one player, with the player's own team as the comparison set:

```
score = 3·K + 2·A − 1.5·D
      + 8·S(damage to champions)
      + 4·KP
      + 2·S(gold earned)
      +   S(minions + neutral minions)
```

- `K`, `A`, `D` are the player's kills, assists and deaths.
- `S(x)` is the player's share of the team total for `x`: `player / sum(team)`, and `0` when the team total is `0`.
- `KP` (kill participation) is `(K + A) / team kills`, and `0` when the team has no kills.

The weights say that damage is worth the most, then participation, then kills, then gold, then farm, and
that a death costs a kill and a half. The score is a raw number, not capped: a longer, bigger game gives
larger numbers, and only players of the same game are ever compared.

## Labels

1. `MVP` is the highest score among players whose team won (or the highest overall if no winner is marked).
2. `SVP` is the highest score among the players whose team lost, unless it is the same player as the MVP.
3. Everyone else gets `#n` by score, `#1` being the highest; a player already labelled keeps that label.

## Worked example

Two players on opposite teams, both with ten minions+monsters per 100 CS totalling 120 and 80:

| player | K | A | D | damage | gold | farm |
| ------ | - | - | - | ------ | ---- | ---- |
| A (won) | 8 | 4 | 2 | 24,000 | 12,000 | 120 |
| B (lost) | 4 | 2 | 6 | 16,000 | 8,000 | 80 |

Team totals: damage 40,000, gold 20,000, farm 200, kills 12.

For A: `3·8 + 2·4 − 1.5·2 + 8·0.6 + 4·1 + 2·0.6 + 0.6 = 39.6`.
For B: `3·4 + 2·2 − 1.5·6 + 8·0.4 + 4·0.5 + 2·0.4 + 0.4 = 13.4`.

A is labelled `MVP` and B `SVP`. The check `The documented rating example matches the code` in
`Checks/FeatureChecks.cs` builds exactly this game, so this page and the code cannot drift apart
without a failing check.
