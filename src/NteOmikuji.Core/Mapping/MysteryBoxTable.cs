using System.Globalization;
using NteOmikuji.Core.Localization;

namespace NteOmikuji.Core.Mapping;

/// <param name="Count">How many of this prize the box holds.</param>
/// <param name="Weights">The prize's weight on each draw, from the first. A weight of 0 keeps it out of that draw.</param>
public sealed record MysteryBoxPrize(string RewardId, long Quantity, int Count, IReadOnlyList<double> Weights);

/// <param name="Prices">What each draw costs in Annulith, from the first.</param>
/// <param name="Names">The box's name by lower-case locale, as the game calls it.</param>
public sealed record MysteryBoxDefinition(string Pool, IReadOnlyList<MysteryBoxPrize> Prizes, IReadOnlyList<int> Prices, IReadOnlyDictionary<string, string>? Names = null)
{
    /// <summary>The name in a language, falling back as reward names do: English, then Chinese, then any. Null when the table names none.</summary>
    public string? Name(string locale)
    {
        var names = Names ?? new Dictionary<string, string>();
        return names.GetValueOrDefault(locale) ?? names.GetValueOrDefault(RewardSchema.English) ?? names.GetValueOrDefault(RewardSchema.Chinese) ?? names.Values.FirstOrDefault();
    }

    /// <summary>Total Annulith spent after this many draws.</summary>
    public int CostOf(int draws) => Prices.Take(Math.Clamp(draws, 0, Prices.Count)).Sum();
}

/// <summary>
/// mystery_boxes.csv: each Mystery Box's prizes and their weights on every draw, and what each draw costs.
/// The game's own table holds these, so luck can be worked out exactly rather than guessed.
/// </summary>
public sealed class MysteryBoxTable
{
    public const int BoxSize = 15;
    public const string PoolColumn = "pool";
    public const string KindColumn = "kind";
    public const string RewardColumn = "reward";
    public const string QuantityColumn = "quantity";
    public const string CountColumn = "count";
    public const string ByDrawColumn = "by_draw";
    private const string PriceKind = "price";
    private const string PrizeKind = "prize";

    private readonly Dictionary<string, MysteryBoxDefinition> _boxes;
    private readonly Dictionary<string, int> _order;

    private MysteryBoxTable(Dictionary<string, MysteryBoxDefinition> boxes, Dictionary<string, int> order)
    {
        _boxes = boxes;
        _order = order;
    }

    public static MysteryBoxTable Empty { get; } = new(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));

    /// <summary>Every box in the table, newest first.</summary>
    public IReadOnlyList<string> Pools => _boxes.Keys.OrderByDescending(pool => _order.GetValueOrDefault(pool)).ToList();

    /// <summary>Where a pool first appears in the table, which lists boxes in the order they came out. Null for a pool the table lacks.</summary>
    public int? OrderOf(string pool) => _order.TryGetValue(pool, out var at) ? at : null;

    public int Count => _boxes.Count;

    /// <summary>The box, or null when the table has none for this pool or its rows do not make a whole box.</summary>
    public MysteryBoxDefinition? Find(string pool) => _boxes.GetValueOrDefault(pool);

    /// <summary>Reads the table, leaving out any pool whose rows are unusable and saying why in <paramref name="issues"/>.</summary>
    public static MysteryBoxTable Parse(CsvTable table, string fileName, List<string> issues)
    {
        var prizes = new Dictionary<string, List<MysteryBoxPrize>>(StringComparer.OrdinalIgnoreCase);
        var prices = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var broken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in table.Rows)
        {
            var pool = row.Get(PoolColumn);
            if (pool.Length == 0)
            {
                continue;
            }
            order.TryAdd(pool, order.Count);
            var values = ByDraw(row.Get(ByDrawColumn));
            var kind = row.Get(KindColumn);
            if (kind.Equals(PriceKind, StringComparison.OrdinalIgnoreCase) && values is not null && values.All(value => value >= 0 && value == Math.Floor(value)))
            {
                prices[pool] = values.Select(value => (int)value).ToList();
                // The price row stands for the box, so it carries the box's names.
                names[pool] = table.Headers.Where(header => header.StartsWith(RewardSchema.NamePrefix, StringComparison.OrdinalIgnoreCase))
                    .Select(header => (Locale: header[RewardSchema.NamePrefix.Length..].ToLowerInvariant(), Name: row.Get(header)))
                    .Where(name => name.Name.Length > 0)
                    .ToDictionary(name => name.Locale, name => name.Name);
            }
            else if (kind.Equals(PrizeKind, StringComparison.OrdinalIgnoreCase) && values is not null && values.All(value => value >= 0)
                && row.Get(RewardColumn) is { Length: > 0 } reward
                && int.TryParse(row.Get(CountColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 0)
            {
                long.TryParse(row.Get(QuantityColumn), NumberStyles.Integer, CultureInfo.InvariantCulture, out var quantity);
                if (!prizes.TryGetValue(pool, out var list))
                {
                    prizes[pool] = list = [];
                }
                list.Add(new MysteryBoxPrize(reward, quantity, count, values));
            }
            else
            {
                issues.Add(UiText.Current["error.mysteryRow", fileName, row.Line]);
                broken.Add(pool);
            }
        }

        var boxes = new Dictionary<string, MysteryBoxDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pool, list) in prizes)
        {
            if (broken.Contains(pool) || !prices.TryGetValue(pool, out var cost) || list.Sum(prize => prize.Count) != BoxSize)
            {
                issues.Add(UiText.Current["error.mysteryBox", fileName, pool]);
                continue;
            }
            boxes[pool] = new MysteryBoxDefinition(pool, list, cost, names.GetValueOrDefault(pool));
        }
        return new MysteryBoxTable(boxes, order);
    }

    /// <summary>Fifteen numbers separated by semicolons, or null.</summary>
    private static IReadOnlyList<double>? ByDraw(string text)
    {
        var parts = text.Split(';', StringSplitOptions.TrimEntries);
        if (parts.Length != BoxSize)
        {
            return null;
        }
        var values = new double[BoxSize];
        for (var i = 0; i < BoxSize; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
            {
                return null;
            }
        }
        return values;
    }
}
