namespace FlipSevenSim;

// `test` mode: scripted rule checks, exact-vs-simulated checks and invariants. Returns false on any failure.
public static class Tests
{
    const int P4 = 14, X2 = Cards.X2, F3 = Cards.FlipThree, SC = Cards.SecondChance;
    static int failures;

    public static bool Run()
    {
        failures = 0;
        DeckComposition();
        ScriptedRounds();
        ExactThreeCardBust();
        CardConservation();
        SeatSymmetry();
        SoloRegression();
        Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
        return failures == 0;
    }

    static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) failures++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  " + detail : "")}");
    }

    static void DeckComposition()
    {
        var deck = Cards.BuildDeck();
        bool numbers = Enumerable.Range(1, 12).All(n => deck.Count(c => c == n) == n) && deck.Count(c => c == 0) == 1;
        Check("deck: 91 cards, n copies of n, one 0, 6 modifiers, 3 Flip Three, 3 Second Chance",
            deck.Length == 91 && numbers && deck.Count(c => c >= Cards.Plus2 && c <= X2) == 6
            && deck.Count(c => c == F3) == 3 && deck.Count(c => c == SC) == 3);
    }

    // Two seats, dealer = seat 1, so seat 0 is dealt first. Draw pile runs out -> round ends.
    static Game Round(Policy p0, Policy? p1, int[] cards, Action<Game>? setup = null)
    {
        var g = new Game(p1 is null ? [p0] : [p0, p1], new Rng(1));
        g.StackDeck(cards);
        setup?.Invoke(g);
        g.PlayRound(p1 is null ? 0 : 1);
        return g;
    }

    static void ScriptedRounds()
    {
        var always = new Policy(999, 999);
        var stayNow = new Policy(0, 0);

        var g = Round(always, stayNow, [5, 3, X2, P4, 7]);
        Check("score: (5+7) x2 + 4 = 28; x2 doubles numbers only", g.Score(0) == 28 && g.Score(1) == 3, $"got {g.Score(0)}, {g.Score(1)}");

        g = Round(always, stayNow, [5, 3, 5]);
        Check("duplicate number busts to 0", g.Score(0) == 0 && g.Stats[0].Busts == 1 && g.Score(1) == 3);

        g = Round(always, stayNow, [0, 3, 1, 2, 4, 5, 6, 7, 9]);
        Check("Flip 7: 0+1+2+4+5+6+7 + 15 = 40, round ends", g.Score(0) == 40 && g.Stats[0].Flip7s == 1 && g.PileCount == 8 + 1,
            $"got {g.Score(0)}");

        g = Round(always, stayNow, [SC, 3, 5, 5, 6]);
        Check("Second Chance absorbs a duplicate", g.Score(0) == 11 && g.Stats[0].Busts == 0, $"got {g.Score(0)}");

        g = Round(always, stayNow, [F3, 2, 4, 2, 8]);
        Check("Flip Three given to opponent, who busts on its third card",
            g.Score(0) == 8 && g.Score(1) == 0 && g.Stats[0].F3Given == 1 && g.Stats[1].Busts == 1);

        g = Round(always, null, [F3, 1, 2, 3]);
        Check("Flip Three forced on yourself when alone", g.Score(0) == 6 && g.Stats[0].F3Self == 1, $"got {g.Score(0)}");

        g = Round(always, stayNow, [F3, 1, F3, 2, 4, 5, 6, 9]);
        Check("Flip Three inside Flip Three resolves afterwards, by its target",
            g.Score(0) == 15 && g.Score(1) == 12 && g.Stats[1].F3Given == 1, $"got {g.Score(0)}, {g.Score(1)}");

        g = Round(always, always, [SC, 4, SC, 4, 9, 5]);
        Check("second Second Chance passes to an active opponent (who then survives a duplicate)",
            g.Score(0) == 9 && g.Score(1) == 9 && g.Stats[1].Busts == 0, $"got {g.Score(0)}, {g.Score(1)}");

        // Seat 0 stops at 195 + 7 = 202 before seat 1 decides.
        var mustBeat = new Policy(5, 999, MustBeat: true);
        g = Round(stayNow, mustBeat, [7, 6, 8], gg => { gg.Total[0] = 195; gg.Total[1] = 190; });
        Check("must-beat keeps drawing past the threshold (196 <= 202)", g.Score(1) == 14, $"got {g.Score(1)}");
        g = Round(stayNow, mustBeat with { MustBeat = false }, [7, 6, 8], gg => { gg.Total[0] = 195; gg.Total[1] = 190; });
        Check("without must-beat it stops at the threshold", g.Score(1) == 6, $"got {g.Score(1)}");

        var lockWin = new Policy(50, 999, LockMargin: 0);
        g = Round(lockWin, stayNow, [6, 1, 7], gg => { gg.Total[0] = 195; gg.Total[1] = 100; });
        Check("lock-the-win stops at 201 while ahead", g.Score(0) == 6, $"got {g.Score(0)}");
    }

    // P(some number repeats within 3 draws from a fresh deck): exact enumeration vs. Monte Carlo.
    static void ExactThreeCardBust()
    {
        var deck = Cards.BuildDeck();
        var count = new double[14]; // 0..12 numbers, 13 = everything else
        foreach (int c in deck) count[c <= 12 ? c : 13]++;
        double total = deck.Length, noDup = 0;
        for (int a = 0; a < 14; a++)
            for (int b = 0; b < 14; b++)
                for (int c = 0; c < 14; c++)
                {
                    double ca = count[a], cb = count[b] - (b == a ? 1 : 0), cc = count[c] - (c == a ? 1 : 0) - (c == b ? 1 : 0);
                    if (ca <= 0 || cb <= 0 || cc <= 0) continue;
                    bool dup = (a < 13 && a == b) || (c < 13 && (c == a || c == b));
                    if (!dup) noDup += ca / total * cb / (total - 1) * cc / (total - 2);
                }
        double exact = 1 - noDup;

        var rng = new Rng(5);
        const int trials = 2_000_000;
        int busts = 0;
        for (int t = 0; t < trials; t++)
        {
            // partial Fisher-Yates: only the first 3 positions are needed
            for (int i = 0; i < 3; i++) { int j = i + rng.Below(deck.Length - i); (deck[i], deck[j]) = (deck[j], deck[i]); }
            int x = deck[0], y = deck[1], z = deck[2];
            if ((x <= 12 && x == y) || (z <= 12 && (z == x || z == y))) busts++;
        }
        double mc = (double)busts / trials, se = Math.Sqrt(exact * (1 - exact) / trials);
        Check("3-card bust from empty hand: exact vs Monte Carlo", Math.Abs(mc - exact) < 4 * se, $"exact {exact:P3}, MC {mc:P3}");
    }

    static void CardConservation()
    {
        var pol = new Policy(29, 999, F3TargetBy: F3Target.Leader, GapOffset: [10, 5, 0, 0, 0, -3, -5], MustBeat: true, LockMargin: 0);
        var g = new Game([pol, pol, pol, pol, pol, pol], new Rng(3));
        bool ok = true;
        for (int game = 0; game < 2000 && ok; game++)
        {
            g.NewGame();
            for (int r = 0; r < 30 && ok; r++) { g.PlayRound(r % 6); ok = g.PileCount == 91; }
        }
        Check("all 91 cards accounted for after every round (6 players, 60k rounds)", ok);
    }

    static void SeatSymmetry()
    {
        var p = new Policy(29, 999);
        var r = Sim.Match(p, p, 4, 400_000, 17);
        double se = Math.Sqrt(0.25 * 0.75 / 400_000);
        Check("identical strategies win 1/4 of 4-player games", Math.Abs(r.Win - 0.25) < 4 * se, $"got {r.Win:P2}");
    }

    static void SoloRegression()
    {
        var s = Sim.Solo(new Policy(26, 999), 2_000_000, 7);
        double ppr = Sim.Ppr(s);
        Check("solo stop-at-26 averages 21.53 points per round (+/-0.06)", Math.Abs(ppr - 21.53) < 0.06, $"got {ppr:F3}");
    }
}
