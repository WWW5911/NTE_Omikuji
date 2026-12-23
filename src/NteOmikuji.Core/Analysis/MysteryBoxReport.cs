using NteOmikuji.Core.Mapping;

namespace NteOmikuji.Core.Analysis;

/// <summary>One Mystery Box with its prizes and both luck scores, as the page and the share image show it.</summary>
/// <param name="Box">The box's weights and prices, or null when the table has none, so luck cannot be judged.</param>
/// <param name="Main">Luck on the grand prizes alone.</param>
/// <param name="Combined">Luck on the grand and minor prizes together, when any minor prize is worth something.</param>
/// <param name="ExpectedCost">Annulith spent on average until the first grand prize.</param>
public sealed record MysteryBoxReport(
    MysteryBoxPool Pool,
    MysteryBoxDefinition? Box,
    IReadOnlyList<string> Grand,
    IReadOnlyList<string> Minor,
    LuckScore? Main,
    LuckScore? Combined,
    bool HasMinorValue,
    double? ExpectedCost,
    MysteryOutcome? MainOutcome = null,
    MysteryOutcome? CombinedOutcome = null,
    bool Manual = false)
{
    /// <summary>The draw a prize first came on, or null when it has not come.</summary>
    public int? DrawOf(string rewardId) =>
        Pool.Draws.FirstOrDefault(draw => draw.Row.RewardId.Equals(rewardId, StringComparison.OrdinalIgnoreCase))?.Number;
}

/// <summary>Luck across every Mystery Box drawn from.</summary>
/// <param name="Boxes">How many boxes the scores cover.</param>
public sealed record MysteryBoxOverall(LuckScore? Main, LuckScore? Combined, int Boxes, int Pulls, bool HasMinorValue);

public static class MysteryBoxReports
{
    /// <summary>
    /// Ranks all boxes together. A box whose minor prizes are worth nothing counts with its grand prize
    /// score in the combined one, so both cover the same boxes.
    /// </summary>
    public static MysteryBoxOverall Overall(IReadOnlyList<MysteryBoxReport> reports)
    {
        var scored = reports.Where(report => report.MainOutcome is not null).ToList();
        var hasMinor = scored.Any(report => report.HasMinorValue);
        return new MysteryBoxOverall(
            MysteryBoxModel.Combine(scored.Select(report => report.MainOutcome!).ToList()),
            hasMinor ? MysteryBoxModel.Combine(scored.Select(report => report.CombinedOutcome ?? report.MainOutcome!).ToList()) : null,
            scored.Count,
            scored.Sum(report => report.Pool.Pulls),
            hasMinor);
    }

    /// <param name="value">What a prize of a pool is worth, given the pool and reward IDs.</param>
    /// <param name="manual">Boxes typed in by hand. One whose pool was also captured is left out, since the capture is exact.</param>
    /// <returns>
    /// Boxes newest first, in the order they came out. A box the table does not list yet is taken to be
    /// newer than all it does; rows saved before requests named their box come last.
    /// </returns>
    public static IReadOnlyList<MysteryBoxReport> Build(
        IEnumerable<HistoryRow> rows,
        MysteryBoxTable boxes,
        Func<string, IReadOnlyCollection<string>?> grandPrizes,
        Func<string, IReadOnlyCollection<string>?> minorPrizes,
        Func<string, string, double> value,
        IReadOnlyList<ManualMysteryBox>? manual = null)
    {
        var captured = MysteryBoxAnalyzer.Pools(rows, grandPrizes, minorPrizes);
        var capturedIds = captured.Select(pool => pool.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var typed = (manual ?? [])
            .Where(box => box.EffectivePulls > 0 && !capturedIds.Contains(box.Pool))
            .SelectMany(box => MysteryBoxAnalyzer.Pools(MysteryBoxManual.Rows(box), grandPrizes, minorPrizes));
        return captured.Select(pool => (Pool: pool, Manual: false)).Concat(typed.Select(pool => (Pool: pool, Manual: true)))
            .Select((entry, index) => (entry.Pool, entry.Manual, Seen: index))
            .OrderBy(entry => entry.Pool.Id.Length == 0 ? 2 : boxes.OrderOf(entry.Pool.Id) is null ? 0 : 1)
            .ThenByDescending(entry => boxes.OrderOf(entry.Pool.Id) ?? -1)
            .ThenBy(entry => entry.Seen)
            .Select(entry => Report(entry.Pool, boxes, grandPrizes, minorPrizes, value) with { Manual = entry.Manual })
            .ToList();
    }

    private static MysteryBoxReport Report(
        MysteryBoxPool pool,
        MysteryBoxTable boxes,
        Func<string, IReadOnlyCollection<string>?> grandPrizes,
        Func<string, IReadOnlyCollection<string>?> minorPrizes,
        Func<string, string, double> value)
    {
        var named = pool.Id.Length > 0;
        var grand = named ? grandPrizes(pool.Id)?.ToList() ?? [] : [];
        var minor = named ? minorPrizes(pool.Id)?.ToList() ?? [] : [];
        var box = named ? boxes.Find(pool.Id) : null;
        if (box is null || grand.Count == 0)
        {
            return new MysteryBoxReport(pool, box, grand, minor, null, null, false, null);
        }
        var draws = pool.Draws.Select(draw => draw.Row.RewardId).ToList();
        Dictionary<string, double> ValuesOf(IEnumerable<string> rewards)
        {
            var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var reward in rewards)
            {
                values[reward] = value(pool.Id, reward);
            }
            return values;
        }
        var hasMinor = minor.Any(reward => value(pool.Id, reward) > 0);
        var main = MysteryBoxModel.Outcome(box, ValuesOf(grand), draws);
        var combined = hasMinor ? MysteryBoxModel.Outcome(box, ValuesOf(grand.Concat(minor)), draws) : null;
        return new MysteryBoxReport(
            pool, box, grand, minor,
            main is null ? null : MysteryBoxModel.Combine([main]),
            combined is null ? null : MysteryBoxModel.Combine([combined]),
            hasMinor,
            MysteryBoxModel.ExpectedCostToFirst(box, grand),
            main,
            combined);
    }
}
