namespace FlipSevenSim;

// Card codes: 0..12 number cards, 13..17 = +2,+4,+6,+8,+10, 18 = x2, 19 = Flip Three, 20 = Second Chance.
// Freeze cards are left out of the deck entirely.
public static class Cards
{
    public const int Plus2 = 13, Plus10 = 17, X2 = 18, FlipThree = 19, SecondChance = 20;

    public static int[] BuildDeck()
    {
        var deck = new List<int> { 0 };
        for (int n = 1; n <= 12; n++)
            for (int i = 0; i < n; i++) deck.Add(n);
        for (int c = Plus2; c <= Plus10; c++) deck.Add(c);
        deck.Add(X2);
        for (int i = 0; i < 3; i++) deck.Add(FlipThree);
        for (int i = 0; i < 3; i++) deck.Add(SecondChance);
        return deck.ToArray(); // 79 numbers + 6 modifiers + 3 Flip Three + 3 Second Chance = 91
    }
}

public enum F3Metric { Score, NumberCount, CardsInFront }
public enum F3Target { Score, NumberTotal, Leader }

public sealed record Policy(
    int StayAt,              // stop drawing once round score >= this (no Second Chance held)
    int StayAtSC,            // same, while holding a Second Chance
    F3Metric F3Kind = F3Metric.Score,
    int F3Limit = -1,        // play Flip Three on yourself if metric <= limit (-1 = never)
    F3Target F3TargetBy = F3Target.Score,  // which opponent gets it: most points showing, highest number total, or game leader
    int F3KeepIfTargetNumAtMost = -1,      // ...but keep it yourself if that opponent's number total is this low (-1 = off)
    int F3KeepIfTargetTotalAtLeast = 0,    //    and only if their game total is at least this
    int F3KeepIfOwnNumAtMost = 999,        //    and only if your own number total is at most this
    int F3KeepIfEmpty = 0,   // keep it when you have no cards and: 1 = the opponent you'd give it to has none, 2 = no active opponent has any
    // Game-state adjustments (all off by default):
    int[]? GapOffset = null,  // added to StayAt by band of (your total - best opponent total), see GapBand
    int DangerAt = 999,       // if the best opponent total is at least this...
    int DangerOffset = 0,     //    ...add this to StayAt (this may be the last round)
    bool MustBeat = false,    // keep drawing while a stopped opponent will finish >= 200 ahead of you
    int LockMargin = -1)      // stop once you reach 200 and lead everyone's total + showing by this much (-1 = off)
{
    public static readonly int[] GapEdges = [-75, -40, -15, 15, 40, 75]; // 7 bands: <=-75 ... >75
    public static readonly string[] GapNames = ["75+ behind", "40-75 behind", "15-40 behind", "within 15", "15-40 ahead", "40-75 ahead", "75+ ahead"];

    public static int GapBand(int gap)
    {
        int b = 0;
        while (b < GapEdges.Length && gap > GapEdges[b]) b++;
        return b;
    }

    public override string ToString() =>
        $"stay>={StayAt}/SC>={StayAtSC}, F3 self if {F3Kind}<={F3Limit}, give by {F3TargetBy}, " +
        $"keep if target num<={F3KeepIfTargetNumAtMost} & total>={F3KeepIfTargetTotalAtLeast} & own num<={F3KeepIfOwnNumAtMost}" +
        (GapOffset is null ? "" : $", gap offsets [{string.Join(",", GapOffset)}]") +
        (F3KeepIfEmpty > 0 ? $", keep if empty {F3KeepIfEmpty}" : "") + $", danger {DangerAt}:+{DangerOffset}, mustBeat {MustBeat}, lock {LockMargin}";
}

public struct PlayerStats
{
    public long Rounds, Points, Busts, Flip7s, F3Self, F3Given, F3Received;
    public void Add(in PlayerStats o)
    {
        Rounds += o.Rounds; Points += o.Points; Busts += o.Busts; Flip7s += o.Flip7s;
        F3Self += o.F3Self; F3Given += o.F3Given; F3Received += o.F3Received;
    }
}

// xoshiro256** — fast, seedable, one per thread.
public sealed class Rng
{
    ulong s0, s1, s2, s3;
    public Rng(ulong seed)
    {
        s0 = SplitMix(ref seed); s1 = SplitMix(ref seed); s2 = SplitMix(ref seed); s3 = SplitMix(ref seed);
    }
    static ulong SplitMix(ref ulong x)
    {
        ulong z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
    public ulong Next()
    {
        ulong result = ulong.RotateLeft(s1 * 5, 7) * 9;
        ulong t = s1 << 17;
        s2 ^= s0; s3 ^= s1; s1 ^= s2; s0 ^= s3; s2 ^= t; s3 = ulong.RotateLeft(s3, 45);
        return result;
    }
    public int Below(int n) => (int)((Next() >> 32) * (ulong)n >> 32);
}

public sealed class Game
{
    public const int WinScore = 200;
    const int Flip7Bonus = 15;
    static readonly int[] FullDeck = Cards.BuildDeck();

    readonly int n;
    readonly Policy[] pol;
    readonly Rng rng;

    readonly int[] draw = new int[FullDeck.Length];
    int drawCount;
    readonly int[] discard = new int[FullDeck.Length];
    int discardCount;

    // Per-player round state.
    readonly int[] heldMask, numCount, numSum, plus;
    readonly bool[] x2, hasSC, active, busted;
    readonly int[][] front;      // cards laid in front of each player this round (SC tracked by flag)
    readonly int[] frontCount;
    bool roundOver;

    public readonly int[] Total;
    public readonly PlayerStats[] Stats;

    public Game(Policy[] policies, Rng rng)
    {
        n = policies.Length;
        pol = policies;
        this.rng = rng;
        heldMask = new int[n]; numCount = new int[n]; numSum = new int[n]; plus = new int[n];
        x2 = new bool[n]; hasSC = new bool[n]; active = new bool[n]; busted = new bool[n];
        front = new int[n][];
        for (int i = 0; i < n; i++) front[i] = new int[FullDeck.Length];
        frontCount = new int[n];
        Total = new int[n];
        Stats = new PlayerStats[n];
    }

    public void NewGame()
    {
        scripted = false;
        Array.Copy(FullDeck, draw, FullDeck.Length);
        drawCount = FullDeck.Length;
        discardCount = 0;
        Shuffle(draw, drawCount);
        Array.Clear(Total);
    }

    void Shuffle(int[] a, int count)
    {
        for (int i = count - 1; i > 0; i--)
        {
            int j = rng.Below(i + 1);
            (a[i], a[j]) = (a[j], a[i]);
        }
    }

    // The deck is never reshuffled between rounds; only when it runs dry is the discard pile shuffled in.
    int Draw()
    {
        if (drawCount == 0)
        {
            if (discardCount == 0 || scripted) return -1;
            Array.Copy(discard, draw, discardCount);
            drawCount = discardCount;
            discardCount = 0;
            Shuffle(draw, drawCount);
        }
        return draw[--drawCount];
    }

    // Test hooks: a scripted draw pile (first element drawn first; the round ends when it runs out, no reshuffle),
    // and the number of cards in the draw + discard piles (all 91 between rounds).
    bool scripted;
    public void StackDeck(params int[] topFirst)
    {
        scripted = true;
        drawCount = topFirst.Length;
        for (int i = 0; i < drawCount; i++) draw[drawCount - 1 - i] = topFirst[i];
        discardCount = 0;
        Array.Clear(Total);
    }
    public int PileCount => drawCount + discardCount;

    public int Score(int p) =>
        busted[p] ? 0 : numSum[p] * (x2[p] ? 2 : 1) + plus[p] + (numCount[p] == 7 ? Flip7Bonus : 0);

    // Plays a full game to 200; returns the winner's seat.
    public int PlayGame(int firstDealer)
    {
        NewGame();
        int dealer = firstDealer;
        for (int round = 0; round < 1000; round++)
        {
            PlayRound(dealer);
            dealer = (dealer + 1) % n;
            int best = -1, bestSeat = -1; bool tie = false;
            for (int p = 0; p < n; p++)
            {
                if (Total[p] > best) { best = Total[p]; bestSeat = p; tie = false; }
                else if (Total[p] == best) tie = true;
            }
            if (best >= WinScore && !tie) return bestSeat;
        }
        throw new InvalidOperationException("game did not finish");
    }

    public void PlayRound(int dealer)
    {
        for (int p = 0; p < n; p++)
        {
            heldMask[p] = numCount[p] = numSum[p] = plus[p] = frontCount[p] = 0;
            x2[p] = hasSC[p] = busted[p] = false;
            active[p] = true;
        }
        roundOver = false;

        // Deal: every player gets one card, action cards resolved as they come.
        for (int k = 1; k <= n && !roundOver; k++)
        {
            int p = (dealer + k) % n;
            if (active[p]) Hit(p);
        }

        // Turns: each active player hits or stays until nobody is left or someone flips 7.
        while (!roundOver)
        {
            bool anyone = false;
            for (int k = 1; k <= n && !roundOver; k++)
            {
                int p = (dealer + k) % n;
                if (!active[p]) continue;
                anyone = true;
                if (WantsCard(p)) Hit(p);
                else active[p] = false;
            }
            if (!anyone) break;
        }

        for (int p = 0; p < n; p++)
        {
            int s = Score(p);
            Total[p] += s;
            ref var st = ref Stats[p];
            st.Rounds++;
            st.Points += s;
            if (busted[p]) st.Busts++;
            if (numCount[p] == 7) st.Flip7s++;
            for (int i = 0; i < frontCount[p]; i++) discard[discardCount++] = front[p][i];
            if (hasSC[p]) discard[discardCount++] = Cards.SecondChance;
        }
    }

    bool WantsCard(int p)
    {
        var pp = pol[p];
        int s = Score(p), mine = Total[p] + s;
        int bestOppTotal = 0, bestOppFinal = 0, stoppedFinal = -1;
        for (int q = 0; q < n; q++)
        {
            if (q == p) continue;
            int fin = Total[q] + Score(q);
            bestOppTotal = Math.Max(bestOppTotal, Total[q]);
            bestOppFinal = Math.Max(bestOppFinal, fin);
            if (!active[q] && !busted[q] && fin >= WinScore) stoppedFinal = Math.Max(stoppedFinal, fin);
        }

        // A stopped opponent will end the game at or above 200: stopping behind them is a certain loss.
        if (pp.MustBeat && stoppedFinal >= 0 && mine <= stoppedFinal) return true;
        if (pp.LockMargin >= 0 && mine >= WinScore && mine - bestOppFinal >= pp.LockMargin) return false;

        if (hasSC[p]) return s < pp.StayAtSC;
        int t = pp.StayAt;
        if (pp.GapOffset is { } g) t += g[Policy.GapBand(Total[p] - bestOppTotal)];
        if (bestOppTotal >= pp.DangerAt) t += pp.DangerOffset;
        return s < t;
    }

    void Hit(int p)
    {
        int c = Draw();
        if (c < 0) { roundOver = true; return; }
        int pending = 0;
        Receive(p, c, ref pending, inFlipThree: false);
    }

    void Receive(int p, int c, ref int pendingF3, bool inFlipThree)
    {
        if (c <= 12)
        {
            int bit = 1 << c;
            if ((heldMask[p] & bit) != 0)
            {
                if (hasSC[p])
                {
                    hasSC[p] = false;
                    discard[discardCount++] = Cards.SecondChance;
                    discard[discardCount++] = c;
                }
                else
                {
                    busted[p] = true;
                    active[p] = false;
                    front[p][frontCount[p]++] = c;
                }
                return;
            }
            heldMask[p] |= bit;
            numSum[p] += c;
            front[p][frontCount[p]++] = c;
            if (++numCount[p] == 7) roundOver = true;
        }
        else if (c <= Cards.Plus10)
        {
            plus[p] += 2 * (c - 12);
            front[p][frontCount[p]++] = c;
        }
        else if (c == Cards.X2)
        {
            x2[p] = true;
            front[p][frontCount[p]++] = c;
        }
        else if (c == Cards.SecondChance)
        {
            if (!hasSC[p]) { hasSC[p] = true; return; }
            // Already holding one: pass it to another active player without one, else discard.
            for (int k = 1; k < n; k++)
            {
                int q = (p + k) % n;
                if (active[q] && !hasSC[q]) { hasSC[q] = true; return; }
            }
            discard[discardCount++] = c;
        }
        else // Flip Three: stays on the table until the round ends (laid down after choosing a target)
        {
            if (inFlipThree) pendingF3++;
            else PlayFlipThree(p);
            front[p][frontCount[p]++] = c;
        }
    }

    void PlayFlipThree(int drawer)
    {
        int t = ChooseFlipThreeTarget(drawer);
        if (t == drawer) Stats[drawer].F3Self++;
        else { Stats[drawer].F3Given++; Stats[t].F3Received++; }

        int pending = 0;
        for (int i = 0; i < 3 && active[t] && !roundOver; i++)
        {
            int c = Draw();
            if (c < 0) { roundOver = true; return; }
            Receive(t, c, ref pending, inFlipThree: true);
        }
        // Flip Threes revealed during the three are resolved afterwards by the target, if still in.
        for (; pending > 0 && active[t] && !roundOver; pending--) PlayFlipThree(t);
    }

    bool Empty(int q) => frontCount[q] == 0 && !hasSC[q];

    int ChooseFlipThreeTarget(int drawer)
    {
        var pp = pol[drawer];
        int metric = pp.F3Kind switch
        {
            F3Metric.Score => Score(drawer),
            F3Metric.NumberCount => numCount[drawer],
            _ => frontCount[drawer] + (hasSC[drawer] ? 1 : 0), // 0 = this Flip Three is your first card
        };
        if (metric <= pp.F3Limit) return drawer;

        int best = -1;
        long bestKey = long.MinValue;
        for (int k = 1; k < n; k++)
        {
            int q = (drawer + k) % n;
            if (!active[q]) continue;
            long key = pp.F3TargetBy switch
            {
                F3Target.Score => Score(q) * 10_000L + Total[q],
                F3Target.NumberTotal => numSum[q] * 10_000L + Score(q),
                _ => Total[q] * 10_000L + Score(q),
            };
            if (key > bestKey) { bestKey = key; best = q; }
        }
        if (best < 0) return drawer;

        if (pp.F3KeepIfEmpty > 0 && Empty(drawer))
        {
            bool keep = Empty(best);
            if (pp.F3KeepIfEmpty == 2)
                for (int k = 1; k < n && keep; k++) { int q = (drawer + k) % n; if (active[q] && !Empty(q)) keep = false; }
            if (keep) return drawer;
        }

        // A target with a low number total is unlikely to bust and may reach seven cards: maybe keep it.
        if (numSum[best] <= pp.F3KeepIfTargetNumAtMost && Total[best] >= pp.F3KeepIfTargetTotalAtLeast
            && numSum[drawer] <= pp.F3KeepIfOwnNumAtMost)
            return drawer;
        return best;
    }
}
