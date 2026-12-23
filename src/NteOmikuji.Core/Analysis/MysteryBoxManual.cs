using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NteOmikuji.Core.Export;
using NteOmikuji.Core.Localization;
using NteOmikuji.Core.Mapping;

namespace NteOmikuji.Core.Analysis;

/// <summary>A Mystery Box typed in by hand, for a box whose history the game no longer shows.</summary>
/// <param name="Pulls">How many draws were made, or null to count up to the last draw filled in.</param>
/// <param name="Draws">The reward of each draw filled in, by draw number. Only the grand and minor prizes are needed.</param>
public sealed record ManualMysteryBox(string Pool, int? Pulls, IReadOnlyDictionary<int, string> Draws)
{
    public int EffectivePulls => Pulls ?? (Draws.Count == 0 ? 0 : Draws.Keys.Max());
}

/// <summary>
/// Keeps hand-entered boxes apart from captured history: they are scored and shared like any other box,
/// but never exported, and a captured box of the same pool takes their place.
/// </summary>
public static class MysteryBoxManual
{
    /// <summary>Kept below user_data, whose top level holds only history files.</summary>
    public const string FolderName = "manual";
    public const string Label = "MysteryBox";
    private const string Format = "nte-mystery-manual";

    public static string PathFor(string userDataFolder, string? account) =>
        Path.Combine(userDataFolder, FolderName, HistoryJsonWriter.LibraryFileName(account, Label));

    /// <summary>The saved boxes, or none when the file does not exist yet.</summary>
    /// <exception cref="InvalidDataException">The file is not a list of boxes.</exception>
    public static IReadOnlyList<ManualMysteryBox> Load(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }
        try
        {
            var boxes = JsonNode.Parse(File.ReadAllText(path))?["boxes"]?.AsArray() ?? throw new InvalidDataException(path);
            return boxes.OfType<JsonObject>().Select(node => new ManualMysteryBox(
                node["pool"]!.GetValue<string>(),
                node["pulls"]?.GetValue<int>(),
                (node["draws"]?.AsObject() ?? []).ToDictionary(draw => int.Parse(draw.Key, CultureInfo.InvariantCulture), draw => draw.Value!.GetValue<string>())))
                .Where(box => box.Pool.Length > 0)
                .ToList();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or NullReferenceException or FormatException or OverflowException)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
    }

    public static void Save(string path, IReadOnlyList<ManualMysteryBox> boxes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var document = new JsonObject
        {
            ["format"] = Format,
            ["format_version"] = 1,
            ["boxes"] = new JsonArray(boxes.Select(box => (JsonNode)new JsonObject
            {
                ["pool"] = box.Pool,
                ["pulls"] = box.Pulls,
                ["draws"] = new JsonObject(box.Draws.OrderBy(draw => draw.Key)
                    .Select(draw => KeyValuePair.Create(draw.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)draw.Value))),
            }).ToArray()),
        };
        AtomicFile.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// The box as history rows, newest first like captured ones. A draw left blank keeps an empty
    /// reward: only the valued prizes and the number of draws decide the score.
    /// </summary>
    public static IReadOnlyList<HistoryRow> Rows(ManualMysteryBox box) =>
        Enumerable.Range(1, box.EffectivePulls).Reverse()
            .Select(draw => new HistoryRow
            {
                EventId = box.Pool,
                RewardId = box.Draws.GetValueOrDefault(draw, ""),
                SourceType = "mystery_box",
                ResultType = "single_pull",
                Uid = $"manual-{box.Pool}-{draw}",
            })
            .ToList();

    /// <summary>What is wrong with an entry, in the interface language, or null when it can be saved.</summary>
    /// <param name="box">The box's prizes and weights, when known, to catch a prize drawn more often than the box holds it, or on a draw it cannot come on.</param>
    public static string? Problem(ManualMysteryBox entry, MysteryBoxDefinition? box, Func<string, string> nameOf)
    {
        var pulls = entry.EffectivePulls;
        if (pulls is < 1 or > MysteryBoxTable.BoxSize)
        {
            return UiText.Current["mystery.manualPullsRange", MysteryBoxTable.BoxSize];
        }
        foreach (var (draw, reward) in entry.Draws.OrderBy(draw => draw.Key))
        {
            if (draw < 1 || draw > pulls)
            {
                return UiText.Current["mystery.manualDrawRange", nameOf(reward), pulls];
            }
            var prizes = box?.Prizes.Where(prize => prize.RewardId.Equals(reward, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
            if (prizes.Count > 0 && prizes.All(prize => prize.Weights[draw - 1] <= 0))
            {
                return UiText.Current["mystery.manualImpossible", nameOf(reward), draw];
            }
        }
        if (box is not null)
        {
            foreach (var group in entry.Draws.Values.GroupBy(reward => reward, StringComparer.OrdinalIgnoreCase))
            {
                var held = box.Prizes.Where(prize => prize.RewardId.Equals(group.Key, StringComparison.OrdinalIgnoreCase)).Sum(prize => prize.Count);
                if (held > 0 && group.Count() > held)
                {
                    return UiText.Current["mystery.manualTooMany", nameOf(group.Key), held];
                }
            }
        }
        return null;
    }
}
