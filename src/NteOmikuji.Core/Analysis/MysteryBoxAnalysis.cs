namespace NteOmikuji.Core.Analysis;

/// <param name="Number">Which draw of the box this was, counted from 1.</param>
/// <param name="IsMinorPrize">One of the prizes the game highlights beside the grand prize.</param>
public sealed record MysteryBoxDraw(int Number, HistoryRow Row, bool IsGrandPrize, bool IsMinorPrize = false);

/// <summary>One Mystery Box period, such as MangHe_006, and the draws taken from it in order.</summary>
/// <param name="Id">The pool's ID, or an empty string for rows saved before requests named their pool.</param>
/// <param name="GrandPrizeSet">Whether events.csv names this pool's grand prize, so a missing one is not mistaken for bad luck.</param>
public sealed record MysteryBoxPool(string Id, IReadOnlyList<MysteryBoxDraw> Draws, bool GrandPrizeSet)
{
    public int Pulls => Draws.Count;

    /// <summary>The draw that first gave a grand prize, or null before one has come.</summary>
    public int? GrandPrizeAt => Draws.FirstOrDefault(draw => draw.IsGrandPrize)?.Number;

    public bool Finished => Pulls >= MysteryBoxAnalyzer.BoxSize;

    public string? FirstDate => Draws.Count > 0 ? Draws[0].Row.TimestampDecoded : null;

    public string? LastDate => Draws.Count > 0 ? Draws[^1].Row.TimestampDecoded : null;

    /// <summary>A grand prize came only on the box's last draw, as it does for most players.</summary>
    public bool GrandPrizeOnLastDraw => Draws.Any(draw => draw.IsGrandPrize && draw.Number == MysteryBoxAnalyzer.BoxSize);
}

/// <summary>
/// Groups Mystery Box rows by pool. Each box holds a fixed set of 15 prizes drawn without
/// replacement, so a pool is shown as its draws in order rather than measured for pity.
/// </summary>
public static class MysteryBoxAnalyzer
{
    public const int BoxSize = 15;

    /// <param name="grandPrizes">A pool's grand prizes from events.csv, or null when the pool has no row there.</param>
    /// <param name="minorPrizes">A pool's minor prizes from events.csv.</param>
    /// <returns>Pools, the one drawn from most recently first.</returns>
    public static IReadOnlyList<MysteryBoxPool> Pools(IEnumerable<HistoryRow> rows, Func<string, IReadOnlyCollection<string>?> grandPrizes, Func<string, IReadOnlyCollection<string>?>? minorPrizes = null) =>
        // Rows are newest first, so reversing them gives the order they were drawn in.
        rows.Reverse()
            // The server has sent the same pool as both MangHe_006 and Manghe_006.
            .GroupBy(row => row.EventId ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var prizes = group.Key.Length > 0 ? grandPrizes(group.Key) : null;
                var minor = group.Key.Length > 0 ? minorPrizes?.Invoke(group.Key) : null;
                var set = prizes is { Count: > 0 };
                var draws = group.Select((row, index) =>
                {
                    var grand = set && prizes!.Contains(row.RewardId, StringComparer.OrdinalIgnoreCase);
                    return new MysteryBoxDraw(index + 1, row, grand, !grand && minor is not null && minor.Contains(row.RewardId, StringComparer.OrdinalIgnoreCase));
                }).ToList();
                return new MysteryBoxPool(group.Key, draws, set);
            })
            .OrderByDescending(pool => pool.LastDate, StringComparer.Ordinal)
            .ToList();
}
