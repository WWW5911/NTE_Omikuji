using NteOmikuji.Core.Mapping;

namespace NteOmikuji.Core.Analysis;

/// <summary>Every score a box's draws could have reached, with its chance, and the score actually reached.</summary>
/// <param name="Distribution">Scores in thousandths of value × Annulith, mapped to their probability.</param>
public sealed record MysteryOutcome(IReadOnlyDictionary<long, double> Distribution, long Observed, int Pulls);

/// <summary>
/// Scores a Mystery Box exactly. Each draw takes one prize out of the box, with odds of
/// count × weight over the same for everything left, so every way the draws can go is
/// worked out at once rather than sampled.
/// </summary>
/// <remarks>
/// A box drawn to the end always gives everything, so luck lies only in what came early.
/// Each valued prize scores its value times the Annulith still to be spent after it came,
/// up to the last draw made: a prize on draw t of n scores value × (cost of draws t..n).
/// The total is ranked against every outcome of the same number of draws, ties counting half,
/// which is how the other pools are ranked too. Costs rise with each draw, so a prize that
/// keeps the player paying the dearest draws counts for more than its draw number alone.
/// </remarks>
public static class MysteryBoxModel
{
    /// <summary>Combined distributions are kept to this many steps, which is finer than any difference a player would notice.</summary>
    private const int CombinedSteps = 4000;

    /// <summary>Scores are kept to a thousandth of an Annulith, so equal outcomes compare as equal.</summary>
    private const double ScoreScale = 1000;

    /// <param name="values">What each valued reward is worth. Rewards missing from it, or worth 0, do not count.</param>
    /// <param name="draws">The rewards drawn from this box, in order.</param>
    /// <returns>Null when nothing is valued, nothing was drawn, or the draws do not fit the box.</returns>
    public static LuckScore? Score(MysteryBoxDefinition box, IReadOnlyDictionary<string, double> values, IReadOnlyList<string> draws) =>
        Outcome(box, values, draws) is { } outcome ? Rank(outcome.Distribution, outcome.Observed, outcome.Pulls) : null;

    /// <summary>The whole distribution behind <see cref="Score"/>, so several boxes can be ranked together.</summary>
    public static MysteryOutcome? Outcome(MysteryBoxDefinition box, IReadOnlyDictionary<string, double> values, IReadOnlyList<string> draws)
    {
        var n = draws.Count;
        if (n == 0 || n > MysteryBoxTable.BoxSize || values.Values.All(value => value <= 0))
        {
            return null;
        }
        var remaining = Enumerable.Range(1, n).Select(draw => box.CostOf(n) - box.CostOf(draw - 1)).ToArray();
        var lookup = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (reward, value) in values)
        {
            lookup[reward] = value;
        }
        var groups = GroupsOf(box, reward => lookup.GetValueOrDefault(reward) is var value && value > 0 ? value : 0);
        if (groups.All(group => group.Value == 0))
        {
            return null;
        }

        // The score of what was actually drawn.
        long observed = 0;
        for (var draw = 1; draw <= n; draw++)
        {
            if (lookup.GetValueOrDefault(draws[draw - 1]) is var value && value > 0)
            {
                observed += Points(value, remaining[draw - 1]);
            }
        }

        var states = new Dictionary<int, Dictionary<long, double>> { [Encode(groups, groups.Select(group => group.Count).ToArray())] = new() { [0] = 1.0 } };
        for (var draw = 1; draw <= n; draw++)
        {
            var next = new Dictionary<int, Dictionary<long, double>>();
            foreach (var (code, scores) in states)
            {
                var left = Decode(groups, code);
                var total = 0.0;
                for (var i = 0; i < groups.Count; i++)
                {
                    total += left[i] * groups[i].Weights[draw - 1];
                }
                if (total <= 0)
                {
                    continue;
                }
                for (var i = 0; i < groups.Count; i++)
                {
                    var chance = left[i] * groups[i].Weights[draw - 1] / total;
                    if (chance <= 0)
                    {
                        continue;
                    }
                    left[i]--;
                    var target = Encode(groups, left);
                    left[i]++;
                    var add = groups[i].Value > 0 ? Points(groups[i].Value, remaining[draw - 1]) : 0;
                    if (!next.TryGetValue(target, out var into))
                    {
                        next[target] = into = [];
                    }
                    foreach (var (score, probability) in scores)
                    {
                        into[score + add] = into.GetValueOrDefault(score + add) + probability * chance;
                    }
                }
            }
            states = next;
        }

        var distribution = new Dictionary<long, double>();
        foreach (var scores in states.Values)
        {
            foreach (var (score, probability) in scores)
            {
                distribution[score] = distribution.GetValueOrDefault(score) + probability;
            }
        }
        return distribution.Count == 0 ? null : new MysteryOutcome(distribution, observed, n);
    }

    /// <summary>
    /// Ranks the sum of several boxes' scores against every sum they could have made together. Boxes are
    /// drawn independently, so the distribution of the sum is the convolution of theirs. Scores share one
    /// unit, value × Annulith, so a box that took more spending weighs more, as it should.
    /// </summary>
    public static LuckScore? Combine(IReadOnlyList<MysteryOutcome> outcomes)
    {
        if (outcomes.Count == 0)
        {
            return null;
        }
        if (outcomes.Count == 1)
        {
            return Rank(outcomes[0].Distribution, outcomes[0].Observed, outcomes[0].Pulls);
        }
        // Sums are kept on a grid of equal steps so the convolution stays small.
        var span = outcomes.Sum(outcome => Math.Max(0, outcome.Distribution.Keys.Max()));
        var step = Math.Max(1, (long)Math.Ceiling(span / (double)CombinedSteps));
        var total = new double[] { 1.0 };
        long observed = 0;
        foreach (var outcome in outcomes)
        {
            var part = new double[(Math.Max(0, outcome.Distribution.Keys.Max()) / step) + 1];
            foreach (var (score, probability) in outcome.Distribution)
            {
                part[Math.Max(0, score) / step] += probability;
            }
            var sum = new double[total.Length + part.Length - 1];
            for (var i = 0; i < total.Length; i++)
            {
                if (total[i] == 0)
                {
                    continue;
                }
                for (var j = 0; j < part.Length; j++)
                {
                    sum[i + j] += total[i] * part[j];
                }
            }
            total = sum;
            observed += Math.Max(0, outcome.Observed) / step;
        }
        var grid = new Dictionary<long, double>();
        for (var i = 0; i < total.Length; i++)
        {
            if (total[i] > 0)
            {
                grid[i] = total[i];
            }
        }
        return Rank(grid, observed, outcomes.Sum(outcome => outcome.Pulls));
    }

    /// <summary>The share of outcomes scoring lower, with ties counting half.</summary>
    private static LuckScore? Rank(IReadOnlyDictionary<long, double> distribution, long observed, int pulls)
    {
        double worse = 0, tied = 0, all = 0;
        foreach (var (score, probability) in distribution)
        {
            all += probability;
            if (score < observed)
            {
                worse += probability;
            }
            else if (score == observed)
            {
                tied += probability;
            }
        }
        return all <= 0 ? null : new LuckScore(0, pulls, 0, 0, (worse + (tied / 2)) / all);
    }

    /// <summary>The Annulith a player spends on average until the first of <paramref name="grandPrizes"/> comes, or null when none is in the box.</summary>
    public static double? ExpectedCostToFirst(MysteryBoxDefinition box, IReadOnlyCollection<string> grandPrizes)
    {
        var groups = GroupsOf(box, reward => grandPrizes.Contains(reward, StringComparer.OrdinalIgnoreCase) ? 1 : 0);
        if (groups.All(group => group.Value == 0))
        {
            return null;
        }
        // Only boxes still without a grand prize are followed; the rest have stopped paying toward it.
        var states = new Dictionary<int, double> { [Encode(groups, groups.Select(group => group.Count).ToArray())] = 1.0 };
        double expected = 0, found = 0;
        for (var draw = 1; draw <= MysteryBoxTable.BoxSize && states.Count > 0; draw++)
        {
            var next = new Dictionary<int, double>();
            foreach (var (code, probability) in states)
            {
                var left = Decode(groups, code);
                var total = 0.0;
                for (var i = 0; i < groups.Count; i++)
                {
                    total += left[i] * groups[i].Weights[draw - 1];
                }
                if (total <= 0)
                {
                    continue;
                }
                for (var i = 0; i < groups.Count; i++)
                {
                    var chance = probability * left[i] * groups[i].Weights[draw - 1] / total;
                    if (chance <= 0)
                    {
                        continue;
                    }
                    if (groups[i].Value > 0)
                    {
                        expected += chance * box.CostOf(draw);
                        found += chance;
                        continue;
                    }
                    left[i]--;
                    var target = Encode(groups, left);
                    left[i]++;
                    next[target] = next.GetValueOrDefault(target) + chance;
                }
            }
            states = next;
        }
        return found > 0 ? expected / found : null;
    }

    private static long Points(double value, int cost) => (long)Math.Round(value * cost * ScoreScale);

    private sealed record Group(int Count, IReadOnlyList<double> Weights, double Value);

    /// <summary>
    /// Valued prizes are followed one by one. Prizes worth nothing that share the same weights on every
    /// draw cannot be told apart, so each such set is followed as one, which keeps the states few.
    /// </summary>
    private static List<Group> GroupsOf(MysteryBoxDefinition box, Func<string, double> valueOf)
    {
        var groups = new List<Group>();
        var plain = new Dictionary<string, int>();
        foreach (var prize in box.Prizes)
        {
            var value = valueOf(prize.RewardId);
            if (value > 0)
            {
                groups.Add(new Group(prize.Count, prize.Weights, value));
                continue;
            }
            var key = string.Join(';', prize.Weights.Select(weight => weight.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
            if (plain.TryGetValue(key, out var at))
            {
                groups[at] = groups[at] with { Count = groups[at].Count + prize.Count };
            }
            else
            {
                plain[key] = groups.Count;
                groups.Add(new Group(prize.Count, prize.Weights, 0));
            }
        }
        return groups;
    }

    private static int Encode(List<Group> groups, int[] left)
    {
        var code = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            code = (code * (groups[i].Count + 1)) + left[i];
        }
        return code;
    }

    private static int[] Decode(List<Group> groups, int code)
    {
        var left = new int[groups.Count];
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            left[i] = code % (groups[i].Count + 1);
            code /= groups[i].Count + 1;
        }
        return left;
    }
}
