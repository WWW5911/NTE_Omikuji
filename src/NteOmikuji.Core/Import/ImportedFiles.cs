using System.Globalization;
using System.Text.Json;
using NteOmikuji.Core.Mapping;
using NteOmikuji.Core.Localization;

namespace NteOmikuji.Core.Import;

public enum ImportKind
{
    Flows,
    HistoryExport,
    AchievementExport,
    RewardMapping,
    AchievementMapping,
    GachaExporterRecords,
}

public sealed record HistoryDocument(PoolInfo Pool, List<HistoryRow> Rows, string? UserUid, string? ServerId, string? Source, string? CaptureSource);

public sealed record AchievementDocument(List<AchievementRecord> Records, string? UserUid, string? ServerId, string? Source, string? CaptureSource);

/// <summary>Reads files by what they contain, so one import control accepts captures, exports, and mappings.</summary>
public static class ImportedFiles
{
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static ImportKind Classify(string fileName, byte[] bytes)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension == ".flows")
        {
            return ImportKind.Flows;
        }
        if (extension == ".csv")
        {
            var table = CsvTable.Parse(CsvTable.DecodeText(bytes));
            if (table.Has("lottery_id") && table.Has("banner_id") && table.Has("global_pull_no"))
            {
                throw new InvalidDataException(UiText.Current["error.gachaCsv"]);
            }
            if (!table.Has("id") || (!table.Has("name") && RewardSchema.Locales(table).Count == 0))
            {
                throw new InvalidDataException(UiText.Current["error.csvNeedsColumns"]);
            }
            return table.Has("description") || table.Has("target") ? ImportKind.AchievementMapping : ImportKind.RewardMapping;
        }
        if (extension != ".json")
        {
            throw new InvalidDataException(UiText.Current["error.unsupportedFile", extension]);
        }

        using var document = Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(UiText.Current["error.jsonObject"]);
        }
        if (root.TryGetProperty("format", out var format))
        {
            return format.GetString() switch
            {
                "nte-history-export" => ImportKind.HistoryExport,
                "nte-achievement-export" => ImportKind.AchievementExport,
                var other => throw new InvalidDataException(UiText.Current["error.unsupportedFormat", other]),
            };
        }
        if (GachaExporterRecords.Matches(root))
        {
            return ImportKind.GachaExporterRecords;
        }
        if (root.TryGetProperty("pool_key", out _))
        {
            throw new InvalidDataException(UiText.Current["error.poolConfig"]);
        }
        var first = root.EnumerateObject().Select(entry => entry.Value).FirstOrDefault();
        if (first.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(UiText.Current["error.unknownJson"]);
        }
        return first.TryGetProperty("description", out _) || first.TryGetProperty("target", out _)
            ? ImportKind.AchievementMapping
            : ImportKind.RewardMapping;
    }

    public static CsvTable ReadMapping(string fileName, byte[] bytes, bool isAchievements)
    {
        if (Path.GetExtension(fileName).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            return CsvTable.Parse(CsvTable.DecodeText(bytes));
        }
        using var document = Parse(bytes);
        return MappingStore.TableFromJson(document.RootElement, isAchievements);
    }

    public static GachaExporterImport ReadGachaExporter(byte[] bytes)
    {
        using var document = Parse(bytes);
        return GachaExporterRecords.Read(document.RootElement);
    }

    public static HistoryDocument ReadHistory(byte[] bytes)
    {
        using var document = Parse(bytes);
        var root = document.RootElement;
        RequireVersion(root);
        var poolId = root.GetProperty("banner").GetProperty("id").GetString();
        var poolInfo = Enum.GetValues<HistoryKind>().Select(PoolInfo.For).FirstOrDefault(info => info.Id == poolId)
            ?? throw new InvalidDataException(UiText.Current["error.unsupportedPool", poolId]);

        var rows = new List<HistoryRow>();
        foreach (var record in root.GetProperty("records").EnumerateArray())
        {
            rows.Add(new HistoryRow
            {
                Uid = Text(record, "uid") ?? throw new InvalidDataException(UiText.Current["error.recordNoUid"]),
                PoolGroupId = poolInfo.Id,
                EventId = Text(record, "pool_id"),
                TimestampDecoded = Text(record, "timestamp") ?? "",
                GroupOrdinal = (int)(Number(record, "timestamp_group_ordinal") ?? 0),
                Dice = (int?)Number(record, "roll_result"),
                ResultType = Text(record, "result_type") ?? "",
                ResultText = Text(record, "result_text"),
                RewardType = Text(record, "reward_type") ?? "",
                RewardId = Text(record, "reward_id") ?? "",
                RewardName = Text(record, "reward_name") ?? "",
                RewardRank = Text(record, "reward_rank"),
                Quantity = Number(record, "quantity"),
                SourceType = Text(record, "source_type"),
                DecoderMode = "imported",
                Unverified = record.TryGetProperty("unverified", out var unverified) && unverified.ValueKind == JsonValueKind.True,
            });
        }
        return new HistoryDocument(poolInfo, rows, Text(root, "user_uid"), Text(root, "server_id"), Text(root, "source"), Text(root, "capture_source"));
    }

    public static AchievementDocument ReadAchievements(byte[] bytes)
    {
        using var document = Parse(bytes);
        var root = document.RootElement;
        RequireVersion(root);
        var records = new List<AchievementRecord>();
        foreach (var category in root.GetProperty("categories").EnumerateObject())
        {
            foreach (var record in category.Value.EnumerateArray())
            {
                var id = Text(record, "id") ?? throw new InvalidDataException(UiText.Current["error.achievementNoId"]);
                records.Add(new AchievementRecord(id, (ulong)(Number(record, "progress") ?? 0), CompletionTicks(record)));
            }
        }
        return new AchievementDocument(records, Text(root, "user_uid"), Text(root, "server_id"), Text(root, "source"), Text(root, "capture_source"));
    }

    private static ulong CompletionTicks(JsonElement record)
    {
        if (Text(record, "completed_at") is { } text
            && DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var completed))
        {
            return (ulong)completed.Ticks;
        }
        // Completed with an unreadable time: any non-zero value keeps the status.
        return record.TryGetProperty("completed", out var flag) && flag.ValueKind == JsonValueKind.True ? 1UL : 0UL;
    }

    private static JsonDocument Parse(byte[] bytes)
    {
        try
        {
            return JsonDocument.Parse(CsvTable.DecodeText(bytes), JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(UiText.Current["error.badJson", exception.Message], exception);
        }
    }

    private static void RequireVersion(JsonElement root)
    {
        if (!root.TryGetProperty("format_version", out var version) || version.GetInt32() != 1)
        {
            throw new InvalidDataException(UiText.Current["error.formatVersion"]);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
}
