using System.Diagnostics;
using System.Text;
using FlipSevenSim;

var mode = args.Length > 0 ? args[0] : "bench";
Directory.CreateDirectory("results");
var sw = Stopwatch.StartNew();

switch (mode)
{
    case "bench":
    {
        var p = new Policy(25, 35);
        var solo = Sim.Solo(p, 2_000_000, 1);
        Console.WriteLine($"solo 2M rounds: {sw.Elapsed.TotalSeconds:F1}s  ppr={Sim.Ppr(solo):F3} bust={Sim.Rate(solo.Busts, solo):P1}");
        sw.Restart();
        var m = Sim.Match(p, p, 4, 200_000, 1);
        Console.WriteLine($"4p 200k games: {sw.Elapsed.TotalSeconds:F1}s  hero win={m.Win:P2} ppr={Sim.Ppr(m.Hero):F3}");
        break;
    }

    // Average points per round for one player alone, over a grid of both stay thresholds.
    case "solo":
    {
        long rounds = args.Length > 1 ? long.Parse(args[1]) : 1_000_000;
        var csv = new StringBuilder("stayAt,stayAtSC,ppr,bustRate,flip7Rate\n");
        var rows = new List<(int t, int tsc, double ppr)>();
        for (int t = 10; t <= 45; t++)
            for (int tsc = t; tsc <= 80; tsc++)
            {
                var s = Sim.Solo(new Policy(t, tsc), rounds, 7);
                csv.AppendLine($"{t},{tsc},{Sim.Ppr(s):F4},{Sim.Rate(s.Busts, s):F5},{Sim.Rate(s.Flip7s, s):F5}");
                rows.Add((t, tsc, Sim.Ppr(s)));
            }
        File.WriteAllText("results/solo_grid.csv", csv.ToString());
        foreach (var r in rows.OrderByDescending(r => r.ppr).Take(10))
            Console.WriteLine($"stay>={r.t,2} SC>={r.tsc,2}  ppr={r.ppr:F3}");
        break;
    }

    // Win rate vs. a field: iterate best response on both thresholds until the field stops moving.
    case "mp":
    {
        int players = int.Parse(args[1]);
        int games = args.Length > 2 ? int.Parse(args[2]) : 200_000;
        var field = new Policy(int.Parse(args.ElementAtOrDefault(3) ?? "26"), int.Parse(args.ElementAtOrDefault(4) ?? "999"));
        var csv = new StringBuilder("iter,param,value,fieldStayAt,fieldStayAtSC,win,ppr,bustRate\n");
        for (int iter = 0; iter < 6; iter++)
        {
            var before = field;
            int bestT = Sweep(iter, "stayAt", 12, 50, v => field with { StayAt = v });
            field = field with { StayAt = bestT };
            int bestSC = Sweep(iter, "stayAtSC", field.StayAt, 999, v => field with { StayAtSC = v }, 3);
            field = field with { StayAtSC = bestSC };
            Console.WriteLine($"[{players}p iter {iter}] field -> {field}  ({sw.Elapsed.TotalSeconds:F0}s)");
            if (field == before) break;
        }
        File.WriteAllText($"results/mp_{players}p.csv", csv.ToString());

        // Steps by 1 (or `step`); past 90 jumps straight to hi, so 999 stands for "never stop".
        int Sweep(int iter, string name, int lo, int hi, Func<int, Policy> make, int step = 1)
        {
            int best = 0; double bestWin = -1;
            for (int v = lo; v <= hi; v = v + step > 90 && v < hi ? hi : v + step)
            {
                var r = Sim.Match(make(v), field, players, games, 11);
                csv.AppendLine($"{iter},{name},{v},{field.StayAt},{field.StayAtSC},{r.Win:F5},{Sim.Ppr(r.Hero):F4},{Sim.Rate(r.Hero.Busts, r.Hero):F5}");
                if (r.Win > bestWin) { bestWin = r.Win; best = v; }
            }
            return best;
        }
        break;
    }

    // Flip Three: when should you play it on yourself? Sweep the self-limit for both metrics.
    case "f3":
    {
        int players = int.Parse(args[1]);
        int games = int.Parse(args[2]);
        var baseline = new Policy(int.Parse(args[3]), int.Parse(args[4]));
        var field = baseline with { F3Limit = int.Parse(args.ElementAtOrDefault(6) ?? "-1"),
                                    F3Kind = (args.ElementAtOrDefault(5) ?? "score") == "cards" ? F3Metric.NumberCount : F3Metric.Score };
        var csv = new StringBuilder("metric,limit,win,ppr,bustRate,f3Self,f3Given\n");
        foreach (var (kind, lo, hi) in new[] { (F3Metric.Score, -1, 60), (F3Metric.NumberCount, -1, 6) })
        {
            for (int lim = lo; lim <= hi; lim++)
            {
                var hero = baseline with { F3Kind = kind, F3Limit = lim };
                var r = Sim.Match(hero, field, players, games, 13);
                csv.AppendLine($"{kind},{lim},{r.Win:F5},{Sim.Ppr(r.Hero):F4},{Sim.Rate(r.Hero.Busts, r.Hero):F5},{r.Hero.F3Self},{r.Hero.F3Given}");
                Console.WriteLine($"{kind,-11} self if <= {lim,2}: win={r.Win:P2} ppr={Sim.Ppr(r.Hero):F2}");
            }
        }
        File.WriteAllText($"results/f3_{players}p_field{(field.F3Kind == F3Metric.Score ? "score" : "cards")}{field.F3Limit}.csv", csv.ToString());
        break;
    }

    // Paired comparison of one Flip Three self-rule against "never", over many seeds, so the noise is measured.
    case "f3cmp":
    {
        int players = int.Parse(args[1]);
        int games = int.Parse(args[2]);
        var field = new Policy(int.Parse(args[3]), int.Parse(args[4]));
        var hero = field with { F3Kind = Enum.Parse<F3Metric>(args[5]), F3Limit = int.Parse(args[6]) };
        int seeds = int.Parse(args.ElementAtOrDefault(7) ?? "10");
        var diffs = new List<double>();
        long selfUses = 0; double gamesTotal = 0, pprDiff = 0;
        for (ulong s = 1; s <= (ulong)seeds; s++)
        {
            var a = Sim.Match(field, field, players, games, 100 + s);
            var b = Sim.Match(hero, field, players, games, 100 + s);
            diffs.Add(b.Win - a.Win);
            pprDiff += Sim.Ppr(b.Hero) - Sim.Ppr(a.Hero);
            selfUses += b.Hero.F3Self;
            gamesTotal += games;
        }
        double mean = diffs.Average();
        double se = Math.Sqrt(diffs.Sum(d => (d - mean) * (d - mean)) / (seeds - 1) / seeds);
        Console.WriteLine($"{players}p {hero.F3Kind}<={hero.F3Limit} vs never: win diff {mean * 100:+0.000;-0.000} pts (�{se * 100:0.000} SE), " +
                          $"ppr diff {pprDiff / seeds:+0.000;-0.000}, self-uses/game {selfUses / gamesTotal:0.000}, " +
                          $"win diff per self-use {mean / (selfUses / gamesTotal) * 100:+0.00;-0.00} pts");
        break;
    }

    // Flip Three targeting: paired comparisons of give-away variants against the baseline (give to most points showing).
    case "f3target":
    {
        int players = int.Parse(args[1]);
        int games = int.Parse(args[2]);
        var field = new Policy(int.Parse(args[3]), int.Parse(args[4]));
        int seeds = int.Parse(args.ElementAtOrDefault(5) ?? "6");
        var variants = new List<(string name, Policy p)>
        {
            ("give by number total", field with { F3TargetBy = F3Target.NumberTotal }),
            ("give to game leader", field with { F3TargetBy = F3Target.Leader }),
        };
        foreach (var by in new[] { F3Target.Score, F3Target.NumberTotal })
            foreach (int own in new[] { 999, 15, 5 })
                foreach (int tot in new[] { 0, 120, 160 })
                    foreach (int lim in new[] { 3, 6, 10, 15, 20 })
                        variants.Add(($"by {by}, keep if target num<={lim}, target total>={tot}, own num<={own}",
                            field with { F3TargetBy = by, F3KeepIfTargetNumAtMost = lim, F3KeepIfTargetTotalAtLeast = tot, F3KeepIfOwnNumAtMost = own }));
        var baseRuns = Enumerable.Range(1, seeds).Select(s => Sim.Match(field, field, players, games, 200 + (ulong)s).Win).ToArray();
        var csv = new StringBuilder("variant,winDiff,se,selfPerGame\n");
        foreach (var (name, hero) in variants)
        {
            var diffs = new double[seeds]; long self = 0;
            for (int s = 0; s < seeds; s++)
            {
                var r = Sim.Match(hero, field, players, games, 201 + (ulong)s);
                diffs[s] = r.Win - baseRuns[s]; self += r.Hero.F3Self;
            }
            double mean = diffs.Average();
            double se = Math.Sqrt(diffs.Sum(d => (d - mean) * (d - mean)) / (seeds - 1) / seeds);
            double perGame = (double)self / ((long)games * seeds);
            csv.AppendLine($"\"{name}\",{mean:F5},{se:F5},{perGame:F4}");
            Console.WriteLine($"{mean * 100,7:+0.000;-0.000} �{se * 100:0.000}  self/game {perGame:0.000}  {name}");
        }
        File.WriteAllText($"results/f3target_{players}p.csv", csv.ToString());
        break;
    }

    // Flip Three as your first card when opponents have no cards either: keep it or give it away?
    // f3empty <players> <games> <T> [seeds]
    case "f3empty":
    {
        int players = int.Parse(args[1]);
        int games = int.Parse(args[2]);
        var field = new Policy(int.Parse(args[3]), 999, F3TargetBy: F3Target.Leader);
        int seeds = int.Parse(args.ElementAtOrDefault(4) ?? "6");
        var variants = new (string name, Policy p)[]
        {
            ("keep if you have no cards", field with { F3Kind = F3Metric.CardsInFront, F3Limit = 0 }),
            ("keep if you and your target have no cards", field with { F3KeepIfEmpty = 1 }),
            ("keep if you and every opponent still in have no cards", field with { F3KeepIfEmpty = 2 }),
        };
        var baseRuns = Enumerable.Range(1, seeds).Select(s => Sim.Match(field, field, players, games, 300 + (ulong)s).Win).ToArray();
        var csv = new StringBuilder("variant,winDiff,se,selfPerGame\n");
        foreach (var (name, hero) in variants)
        {
            var diffs = new double[seeds]; long self = 0;
            for (int s = 0; s < seeds; s++)
            {
                var r = Sim.Match(hero, field, players, games, 300 + (ulong)s);
                diffs[s] = r.Win - baseRuns[s]; self += r.Hero.F3Self;
            }
            double mean = diffs.Average();
            double se = Math.Sqrt(diffs.Sum(d => (d - mean) * (d - mean)) / (seeds - 1) / seeds);
            double perGame = (double)self / ((long)games * seeds);
            csv.AppendLine($"\"{name}\",{mean:F5},{se:F5},{perGame:F4}");
            Console.WriteLine($"{players}p {mean * 100,7:+0.000;-0.000} +/-{se * 100:0.000}  self/game {perGame:0.000}  per keep {mean / perGame * 100:+0.00;-0.00}  {name}");
        }
        File.WriteAllText($"results/f3empty_{players}p.csv", csv.ToString());
        break;
    }

    // Game-state strategy: tune gap bands, danger, must-beat and lock rules by coordinate descent against a
    // field that adopts the tuned strategy after every pass. Then compare tuned vs. simple threshold.
    case "endgame":
    {
        int players = int.Parse(args[1]);
        int games = int.Parse(args[2]);
        int baseT = int.Parse(args[3]);
        int passes = int.Parse(args.ElementAtOrDefault(4) ?? "3");
        var simple = new Policy(baseT, 999, F3TargetBy: F3Target.Leader);
        var field = simple;
        var hero = simple with { GapOffset = new int[7], DangerOffset = 10 }; // offset nonzero so the dangerAt sweep is not flat
        var csv = new StringBuilder("pass,param,value,win\n");
        int[] gapValues = Enumerable.Range(0, 20).Select(i => -14 + 2 * i).ToArray();
        ulong seed = 300;
        for (int pass = 0; pass < passes; pass++)
        {
            seed++;
            hero = Tune("mustBeat", hero.MustBeat ? 1 : 0, [0, 1], v => hero with { MustBeat = v == 1 });
            hero = Tune("lockMargin", hero.LockMargin, [-1, 0, 5, 10, 20, 30, 50], v => hero with { LockMargin = v });
            hero = Tune("dangerAt", hero.DangerAt, [999, 130, 145, 160, 170, 180, 190], v => hero with { DangerAt = v });
            hero = Tune("dangerOffset", hero.DangerOffset, [-10, -5, 0, 5, 10, 15, 20, 30, 40, 60], v => hero with { DangerOffset = v });
            for (int b = 0; b < 7; b++)
            {
                int band = b;
                hero = Tune($"gap {Policy.GapNames[b]}", hero.GapOffset![b], gapValues, v =>
                {
                    var g = (int[])hero.GapOffset!.Clone();
                    g[band] = v;
                    return hero with { GapOffset = g };
                });
            }
            hero = Tune("stayAt", hero.StayAt, Enumerable.Range(baseT - 6, 13).ToArray(), v => hero with { StayAt = v });
            var gain = Sim.Match(hero, field, players, games, seed).Win - Sim.Match(field, field, players, games, seed).Win;
            Console.WriteLine($"[pass {pass}] {hero}\n          vs previous field: {gain * 100:+0.000;-0.000} pts  ({sw.Elapsed.TotalSeconds:F0}s)");
            field = hero;
        }
        File.WriteAllText($"results/endgame_{players}p.csv", csv.ToString());

        // Final check with fresh seeds: tuned among simple players, and simple among tuned players.
        int big = games * 5;
        var a = Sim.Match(hero, simple, players, big, 999);
        var b0 = Sim.Match(simple, simple, players, big, 999);
        var c = Sim.Match(simple, hero, players, big, 998);
        var d = Sim.Match(hero, hero, players, big, 998);
        Console.WriteLine($"tuned vs simple field: {a.Win:P2} (simple in same seat {b0.Win:P2}, fair {1.0 / players:P2})");
        Console.WriteLine($"simple vs tuned field: {c.Win:P2} (tuned in same seat {d.Win:P2})");
        Console.WriteLine($"FINAL {players}p: {hero}");
        break;

        Policy Tune(string name, int current, int[] values, Func<int, Policy> make)
        {
            var results = values.Select(v => (v, win: Sim.Match(make(v), field, players, games, seed).Win)).ToList();
            foreach (var (v, win) in results) csv.AppendLine($"{seed - 300},{name},{v},{win:F5}");
            var cur = results.FirstOrDefault(r => r.v == current);
            var best = results.MaxBy(r => r.win);
            int pick = cur.v == current && cur.win >= best.win ? current : best.v;
            return make(pick);
        }
    }

    // Chance a hand busts on its next card, and within 3 forced cards (Flip Three), by number-card total.
    // Fresh 91-card deck; Second Chance ignored, modifiers and actions count as safe draws.
    // What each game-state rule is worth: drop one at a time from a strategy, and try a rounded table-side version.
    // ablate <players> <games> <T> <gap7 comma list> <dangerAt> <dangerOffset> <lockMargin>
    case "ablate":
    {
        int players = int.Parse(args[1]);
        int games = int.Parse(args[2]);
        int t = int.Parse(args[3]);
        var simple = new Policy(t, 999, F3TargetBy: F3Target.Leader);
        var tuned = simple with
        {
            GapOffset = args[4].Split(',').Select(int.Parse).ToArray(),
            DangerAt = int.Parse(args[5]), DangerOffset = int.Parse(args[6]), MustBeat = true, LockMargin = int.Parse(args[7]),
        };
        var variants = new (string, Policy)[]
        {
            ("tuned", tuned),
            ("- must-beat", tuned with { MustBeat = false }),
            ("- lock the win", tuned with { LockMargin = -1 }),
            ("- danger", tuned with { DangerAt = 999 }),
            ("- gap bands", tuned with { GapOffset = null }),
            ("must-beat only", simple with { MustBeat = true }),
            ("table rule", simple with { GapOffset = [5, 5, 0, 0, 0, -5, -5], DangerAt = 160, DangerOffset = 5, MustBeat = true, LockMargin = 25 }),
            ("simple", simple),
        };
        var csv = new StringBuilder("variant,winVsSimpleField,winVsTunedField\n");
        Console.WriteLine($"{players}p, fair share {1.0 / players:P2}         vs simple field   vs tuned field");
        foreach (var (name, p) in variants)
        {
            var a = Sim.Match(p, simple, players, games, 500).Win;
            var b = Sim.Match(p, tuned, players, games, 501).Win;
            csv.AppendLine($"\"{name}\",{a:F5},{b:F5}");
            Console.WriteLine($"  {name,-16}              {a,8:P2}         {b,8:P2}");
        }
        File.WriteAllText($"results/ablate_{players}p.csv", csv.ToString());
        break;
    }

    case "test":
        return Tests.Run() ? 0 : 1;

    case "busttable":
    {
        var deck = Cards.BuildDeck();
        var next1 = new long[11, 2];
        var next3 = new long[11, 2];
        var rng = new Rng(1);
        for (int trial = 0; trial < 400_000; trial++)
        {
            for (int i = deck.Length - 1; i > 0; i--) { int j = rng.Below(i + 1); (deck[i], deck[j]) = (deck[j], deck[i]); }
            int held = 0, total = 0, count = 0;
            for (int i = 0; ; i++)
            {
                int b = Math.Min(total / 5, 10);
                int seen = held; bool bust3 = false;
                for (int k = 0; k < 3; k++)
                {
                    int c = deck[i + k];
                    if (c > 12) continue;
                    if ((seen & (1 << c)) != 0) { bust3 = true; break; }
                    seen |= 1 << c;
                }
                int d = deck[i];
                next1[b, 0] += d <= 12 && (held & (1 << d)) != 0 ? 1 : 0; next1[b, 1]++;
                next3[b, 0] += bust3 ? 1 : 0; next3[b, 1]++;
                if (d > 12) continue;
                if ((held & (1 << d)) != 0 || count == 6) break;
                held |= 1 << d; total += d; count++;
            }
        }
        var csv = new StringBuilder("numberTotalFrom,numberTotalTo,bustNextCard,bustWithin3\n");
        Console.WriteLine("number total | bust on next card | bust within 3 cards");
        for (int b = 0; b <= 10; b++)
        {
            if (next1[b, 1] == 0) continue;
            double p1 = (double)next1[b, 0] / next1[b, 1], p3 = (double)next3[b, 0] / next3[b, 1];
            csv.AppendLine($"{b * 5},{b * 5 + 4},{p1:F4},{p3:F4}");
            Console.WriteLine($"{b * 5,3}-{b * 5 + 4,-3}      | {p1,6:P1}            | {p3,6:P1}");
        }
        File.WriteAllText("results/busttable.csv", csv.ToString());
        break;
    }

    default:
        Console.Error.WriteLine("modes: bench | solo [rounds] | mp <players> [games] [fieldT] [fieldTSC] | f3 <players> <games> <T> <TSC> [fieldKind] [fieldLimit] | f3cmp <players> <games> <T> <TSC> <metric> <limit> [seeds] | f3target <players> <games> <T> <TSC> [seeds] | busttable");
        return 1;
}
Console.WriteLine($"done in {sw.Elapsed.TotalSeconds:F1}s");
return 0;

static class Sim
{
    const int Chunks = 96;

    public static double Ppr(in PlayerStats s) => (double)s.Points / s.Rounds;
    public static double Rate(long count, in PlayerStats s) => (double)count / s.Rounds;

    public static PlayerStats Solo(Policy p, long rounds, ulong seed)
    {
        var parts = new PlayerStats[Chunks];
        Parallel.For(0, Chunks, c =>
        {
            var g = new Game([p], new Rng(seed * 1_000_003UL + (ulong)c));
            g.NewGame();
            for (long r = 0; r < rounds / Chunks; r++) g.PlayRound(0);
            parts[c] = g.Stats[0];
        });
        var total = new PlayerStats();
        foreach (var s in parts) total.Add(s);
        return total;
    }

    // Hero in seat 0 against (players-1) copies of the field policy. The same seed gives every
    // hero policy the same shuffles (common random numbers), so comparisons across a sweep are sharper.
    public static (double Win, PlayerStats Hero) Match(Policy hero, Policy field, int players, int games, ulong seed)
    {
        var wins = new long[Chunks];
        var parts = new PlayerStats[Chunks];
        Parallel.For(0, Chunks, c =>
        {
            var pols = new Policy[players];
            pols[0] = hero;
            for (int i = 1; i < players; i++) pols[i] = field;
            var rng = new Rng(seed * 1_000_003UL + (ulong)c);
            var g = new Game(pols, rng);
            long w = 0;
            for (int i = 0; i < games / Chunks; i++)
                if (g.PlayGame(rng.Below(players)) == 0) w++;
            wins[c] = w;
            parts[c] = g.Stats[0];
        });
        var total = new PlayerStats();
        foreach (var s in parts) total.Add(s);
        return ((double)wins.Sum() / (games / Chunks * Chunks), total);
    }
}
