# FlipSevenSim 🎴

**Finds a simple, card-counting-free strategy for Flip 7 by simulating millions of games to 200, and boils it down to six rules you can use at the table.**
A fixed "stop at N points" number, adjustments for the score, and where your Flip Three should go, each measured in
win rate against players who don't use it. The full rule set wins 54.2% of 2-player games and 28.7% of 4-player games.
[`guide.html`](guide.html) puts the rules, charts and tables on one page (download it and open it in a browser).

![The strategy guide](docs/screenshot.png)

## Rules modelled
- 91-card deck: number cards 0–12 (n copies of n, one 0), +2/+4/+6/+8/+10, x2, 3 Flip Three, 3 Second Chance.
  Freeze cards removed.
- Score = number total (doubled by x2) + modifiers, +15 for seven different numbers (ends the round).
- One deck per game, never reshuffled between rounds; the discard pile is shuffled back in only when the deck runs out.
  Played cards (Flip Three included) stay on the table until the round ends; a used Second Chance and the duplicate
  it absorbed are discarded at once.
- Flip Three during Flip Three resolves afterwards, by its target; Second Chance drawn while holding one passes to
  another active player.
- Game to 200; ties at the top play another round.

## Results
### Simple threshold
| Players | Stop at (no Second Chance) | With Second Chance |
|---|---|---|
| 1 (avg points per round) | 25–26 (≈21.5 pts/round) | always draw |
| 2 | 25–26 | always draw |
| 3 | 28–29 | always draw |
| 4 | 29 | always draw |
| 5 | 29–31 | always draw |
| 6 | 30 | always draw |

### Game-state rule (`endgame`, `ablate`)
Table rule: base threshold from the table above, then
- behind the best opponent by 40+: +5; ahead by 40+: −5
- any opponent at 160+: +5
- an opponent has stopped and will finish at 200+: keep drawing until you pass them (must-beat)
- you are at 200+ and 25+ ahead of every opponent's total + points showing: stop (lock the win)

Win rate against simple-threshold players, 4M games (`results/ablate_<n>p.csv`, log in `results/ablate_log.txt`):

| | 2p | 3p | 4p | 5p | 6p |
|---|---|---|---|---|---|
| fair share / simple threshold | 50.0% | 33.3% | 25.0% | 20.0% | 16.7% |
| must-beat only | 52.5% | 35.6% | 27.3% | 22.1% | 18.7% |
| **table rule** | **54.2%** | **37.5%** | **28.7%** | **23.2%** | **19.7%** |
| fully tuned (`endgame`) | 54.6% | 37.3% | 28.5% | 23.1% | 19.9% |

Dropping one rule from the tuned strategy costs about: must-beat −1.8 to −2.0, lock the win −0.7 to −1.5,
gap bands −0.1 to −0.6, danger 0 to −0.3 points of win rate. Tuned strategies (`results/endgame_log.txt`) agree on
danger 160:+5, must-beat on, lock margin 20–30, and lower thresholds when ahead (−2 to −12, more with more players).

### Flip Three
Never play it on yourself when an opponent is still in. Every "self if score ≤ X" or
"self if ≤ K cards" rule lost win rate at every table size (−2 to −3 points of win rate for always-self).
Even as your first card, keeping it costs ≈0.1 pts of win rate per game (6–12 SE, `results/f3_firstcard.txt`),
and still ≈0.25 pts per keep when the opponents have no cards either (`results/f3empty_log.txt`).
Keeping it when the best target has a very low number total (≤ 3–6) is a wash; higher cut-offs lose.
With 4 players, giving it to the game leader (among opponents still in) beats giving it to the one with
the most points showing by +0.14 pts of win rate (±0.03).

Rule of thumb: chance to bust on the next card ≈ your number total ÷ 91 (`results/busttable.csv`).

## Running
```
dotnet build -c Release
dotnet bin/Release/net10.0/FlipSevenSim.dll bench
dotnet bin/Release/net10.0/FlipSevenSim.dll test                              # exits 1 on any failure
dotnet bin/Release/net10.0/FlipSevenSim.dll solo [rounds]                       # results/solo_grid.csv
dotnet bin/Release/net10.0/FlipSevenSim.dll mp <players> [games] [T] [TSC]      # results/mp_<n>p.csv
dotnet bin/Release/net10.0/FlipSevenSim.dll f3 <players> <games> <T> <TSC>      # results/f3_*.csv
dotnet bin/Release/net10.0/FlipSevenSim.dll f3cmp <players> <games> <T> <TSC> <metric> <limit> [seeds]
dotnet bin/Release/net10.0/FlipSevenSim.dll f3target <players> <games> <T> <TSC> [seeds]   # results/f3target_<n>p.csv
dotnet bin/Release/net10.0/FlipSevenSim.dll f3empty <players> <games> <T> [seeds]     # results/f3empty_<n>p.csv
dotnet bin/Release/net10.0/FlipSevenSim.dll endgame <players> <games> <T> [passes]          # results/endgame_<n>p.csv
dotnet bin/Release/net10.0/FlipSevenSim.dll ablate <players> <games> <T> <gap7> <dangerAt> <dangerOff> <lock>
dotnet bin/Release/net10.0/FlipSevenSim.dll busttable                         # results/busttable.csv
```
Run times (12 cores unless noted): test ≈ 1 s; solo grid at 1M rounds ≈ 3.5 min on one core; mp sweep at
200k games ≈ 3–7 min per player count on one core; f3 sweep at 1M games ≈ 20–80 s; f3target at 500k×6 ≈ 2 min (2p)
/ 4 min (4p); endgame at 1M games, 3 passes ≈ 5 min (2p) / 16 min (4p); ablate at 4M games ≈ 1 min (2p) / 2 min (4p);
f3empty at 1M×6 ≈ 1–7.5 min (2p–6p).
All CPU-only, small memory.

## Files
| File | What it is |
|---|---|
| `Game.cs` | Cards, deck, the `Policy` record (every strategy knob), and the game engine |
| `Program.cs` | The modes above |
| `Tests.cs` | The `test` mode: scripted rounds, exact-vs-simulated bust chance, card and seat checks |
| `guide.html` | The strategy guide page |
| `results/` | CSVs and logs from every run quoted here |

## Contributing

This is a personal tool, published as-is, and doesn't take issues or pull requests. Fork it and make it your own. 🎴

## License

MIT — see [LICENSE](LICENSE). © 2026 RelentlessOldMan.
