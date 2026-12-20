using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NteOmikuji.Core.Import;
using NteOmikuji.Core.Mapping;
using NteOmikuji.Core.Protocol;
using NteOmikuji.Core.Localization;

namespace NteOmikuji.Core.Export;

/// <param name="HeldBack">Rows left out because nothing confirmed them and saved rows already cover their time.</param>
/// <param name="ChangedSeconds">Times whose saved content new data changed. The old rows are kept in the changes folder.</param>
public sealed record MergeNotes(int HeldBack, int ChangedSeconds);

/// <summary>
/// The cumulative per-account history in user_data. The game only shows recent
/// pulls, so rows merge by their stable UID and older pulls are never lost.
/// </summary>
public sealed class HistoryLibrary(string folder)
{
    private const string AchievementsLabel = "Achievements";
    private const string PartialMarker = "_partial_";
    private const string SettingsFile = "settings.json";

    private sealed class Account(string uid)
    {
        public string Uid { get; } = uid;
        public string? ServerId { get; set; }
        public string Source { get; set; } = "live_capture";
        public string? CaptureSource { get; set; }
        public Dictionary<HistoryKind, List<HistoryRow>> Rows { get; } = [];
        public List<AchievementRecord> Achievements { get; set; } = [];
        public DateTime LastChanged { get; set; }
    }

    private readonly Dictionary<string, Account> _accounts = [];
    private readonly Dictionary<string, string> _writtenText = [];
    private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Uid, string Label)> _dirty = [];
    private readonly HashSet<string> _backedUp = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string File, string Line)> _changes = [];
    private int _heldBack;
    private int _changedSeconds;

    public const int BackupsPerFile = 10;

    public string Folder { get; } = folder;

    public string BackupFolder => Path.Combine(Folder, "backups");

    /// <summary>Every saved row that new data changed, kept for good so a mistake can be found and undone at any later time.</summary>
    public string ChangesFolder => Path.Combine(Folder, "changes");

    /// <summary>What the merges since the last call held back or changed.</summary>
    public MergeNotes TakeNotes()
    {
        var notes = new MergeNotes(_heldBack, _changedSeconds);
        (_heldBack, _changedSeconds) = (0, 0);
        return notes;
    }

    public IReadOnlyList<string> Accounts =>
        _accounts.Values.OrderByDescending(account => account.LastChanged).Select(account => account.Uid).ToList();

    /// <summary>Reads earlier exports. Returns one message per file that could not be read.</summary>
    public IReadOnlyList<string> Load(RewardCatalog catalog)
    {
        var issues = new List<string>();
        Directory.CreateDirectory(Folder);
        foreach (var path in Directory.EnumerateFiles(Folder, "*.json").Where(path => !Path.GetFileName(path).Contains(PartialMarker) && Path.GetFileName(path) != SettingsFile))
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var changed = File.GetLastWriteTimeUtc(path);
                switch (ImportedFiles.Classify(path, bytes))
                {
                    case ImportKind.HistoryExport:
                        var history = ImportedFiles.ReadHistory(bytes);
                        Merge(history.UserUid, history.Pool.Kind, history.Rows, history.ServerId, history.Source, history.CaptureSource, catalog, markDirty: false);
                        Find(history.UserUid).LastChanged = Later(Find(history.UserUid).LastChanged, changed);
                        break;
                    case ImportKind.AchievementExport:
                        var achievements = ImportedFiles.ReadAchievements(bytes);
                        Merge(achievements.UserUid, achievements.Records, achievements.ServerId, achievements.Source, achievements.CaptureSource, markDirty: false);
                        Find(achievements.UserUid).LastChanged = Later(Find(achievements.UserUid).LastChanged, changed);
                        break;
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException or IOException)
            {
                _unreadable.Add(path);
                issues.Add(UiText.Current["error.unreadable", Path.GetFileName(path), exception.Message]);
            }
        }
        return issues;
    }

    public void Merge(string? uid, HistoryKind kind, IReadOnlyList<HistoryRow> rows, string? serverId, string? source, string? captureSource, RewardCatalog catalog, bool markDirty = true)
    {
        var account = Find(uid);
        Remember(account, serverId, source, captureSource);
        var existing = account.Rows.GetValueOrDefault(kind) ?? [];
        var saved = existing.Select(row => row.TimestampDecoded).ToHashSet(StringComparer.Ordinal);
        var accepted = rows.Where(row => !row.Unverified || !saved.Contains(row.TimestampDecoded)).ToList();
        KeepKnownEvents(accepted, existing);
        var incoming = accepted.Select(row => row.Uid).ToHashSet();
        var incomingPerSecond = accepted.GroupBy(row => row.TimestampDecoded).ToDictionary(group => group.Key, group => group.Count());
        var existingPerSecond = existing.GroupBy(row => row.TimestampDecoded).ToDictionary(group => group.Key, group => group.Count());
        // Regrouping a batch split across pages changes its UIDs, so rows from a second the
        // new data fully covers are replaced. Fewer new rows may be a cut-off scan, so those stay.
        bool IsReplaced(HistoryRow row) =>
            incoming.Contains(row.Uid)
            || (row.TimestampDecoded.Length > 0 && incomingPerSecond.GetValueOrDefault(row.TimestampDecoded) >= existingPerSecond[row.TimestampDecoded]);
        var replaced = existing.Where(IsReplaced).ToList();
        // New rows come first so a stable sort keeps the decoder's order within the same second.
        account.Rows[kind] = accepted.Concat(existing.Where(row => !IsReplaced(row)))
            .OrderByDescending(row => row.TimestampDecoded, StringComparer.Ordinal)
            .ToList();
        foreach (var row in account.Rows[kind])
        {
            Apply(row, kind, catalog);
        }
        if (markDirty)
        {
            _heldBack += rows.Count - accepted.Count;
            RecordChanges(account, kind, replaced);
            account.LastChanged = DateTime.UtcNow;
            _dirty.Add((account.Uid, PoolInfo.For(kind).FilePrefix));
        }
    }

    /// <summary>A row that could not read its event keeps the one already saved for that time.</summary>
    private static void KeepKnownEvents(List<HistoryRow> incoming, List<HistoryRow> existing)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in existing.Where(row => !string.IsNullOrEmpty(row.EventId)))
        {
            known.TryAdd(row.TimestampDecoded, row.EventId!);
        }
        foreach (var row in incoming.Where(row => string.IsNullOrEmpty(row.EventId)))
        {
            row.EventId = known.GetValueOrDefault(row.TimestampDecoded);
        }
    }

    /// <summary>
    /// Sets aside saved rows whose content is gone after a merge. A batch that only grew, or one that gained its
    /// event, loses nothing and is not a change.
    /// </summary>
    private void RecordChanges(Account account, HistoryKind kind, List<HistoryRow> replaced)
    {
        var poolInfo = PoolInfo.For(kind);
        var now = account.Rows[kind].ToLookup(row => row.TimestampDecoded, StringComparer.Ordinal);
        foreach (var second in replaced.GroupBy(row => row.TimestampDecoded, StringComparer.Ordinal))
        {
            var remaining = now[second.Key].ToList();
            var lost = second.Count(old =>
            {
                var match = remaining.FindIndex(row => HoldsContentOf(row, old));
                if (match >= 0)
                {
                    remaining.RemoveAt(match);
                }
                return match < 0;
            });
            if (lost == 0)
            {
                continue;
            }
            _changedSeconds++;
            var entry = new JsonObject
            {
                ["changed_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["timestamp"] = second.Key,
                ["replaced"] = new JsonArray(second.Select(row => (JsonNode?)HistoryJsonWriter.RecordNode(poolInfo, row)).ToArray()),
                ["now"] = new JsonArray(now[second.Key].Select(row => (JsonNode?)HistoryJsonWriter.RecordNode(poolInfo, row)).ToArray()),
            };
            var file = Path.ChangeExtension(HistoryJsonWriter.LibraryFileName(account.Uid, poolInfo.FilePrefix), ".jsonl");
            _changes.Add((file, entry.ToJsonString(ChangeLineOptions)));
        }
    }

    private static bool HoldsContentOf(HistoryRow row, HistoryRow old) =>
        row.RewardId.Equals(old.RewardId, StringComparison.OrdinalIgnoreCase)
        && row.Dice == old.Dice
        && row.ResultType == old.ResultType
        && (string.IsNullOrEmpty(old.EventId) || old.EventId == row.EventId);

    private static readonly JsonSerializerOptions ChangeLineOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private void WriteChanges()
    {
        if (_changes.Count == 0)
        {
            return;
        }
        Directory.CreateDirectory(ChangesFolder);
        foreach (var file in _changes.GroupBy(change => change.File))
        {
            File.AppendAllLines(Path.Combine(ChangesFolder, file.Key), file.Select(change => change.Line));
        }
        _changes.Clear();
    }

    /// <summary>
    /// Adds rows from another tool only at times saved history has none, so what this app captured stays as
    /// it was. A later capture of such a time replaces them through <see cref="Merge(string?, HistoryKind, IReadOnlyList{HistoryRow}, string?, string?, string?, RewardCatalog, bool)"/>.
    /// </summary>
    public (int Added, int Skipped) Fill(string? uid, HistoryKind kind, IReadOnlyList<HistoryRow> rows, RewardCatalog catalog)
    {
        var account = Find(uid);
        var existing = account.Rows.GetValueOrDefault(kind) ?? [];
        var known = existing.Select(row => row.TimestampDecoded).ToHashSet(StringComparer.Ordinal);
        var added = rows.Where(row => !known.Contains(row.TimestampDecoded)).ToList();
        if (added.Count == 0)
        {
            return (0, rows.Count);
        }
        account.Rows[kind] = existing.Concat(added).OrderByDescending(row => row.TimestampDecoded, StringComparer.Ordinal).ToList();
        foreach (var row in added)
        {
            Apply(row, kind, catalog);
        }
        account.LastChanged = DateTime.UtcNow;
        _dirty.Add((account.Uid, PoolInfo.For(kind).FilePrefix));
        return (added.Count, rows.Count - added.Count);
    }

    public void Merge(string? uid, IReadOnlyList<AchievementRecord> records, string? serverId, string? source, string? captureSource, bool markDirty = true)
    {
        var account = Find(uid);
        Remember(account, serverId, source, captureSource);
        var incoming = records.Select(record => record.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        account.Achievements = [.. records, .. account.Achievements.Where(record => !incoming.Contains(record.Id))];
        if (markDirty)
        {
            account.LastChanged = DateTime.UtcNow;
            _dirty.Add((account.Uid, AchievementsLabel));
        }
    }

    /// <summary>Re-resolves every saved row, so a mapping fix also corrects history already on disk.</summary>
    public void ApplyCatalog(RewardCatalog catalog)
    {
        foreach (var account in _accounts.Values)
        {
            foreach (var (kind, rows) in account.Rows)
            {
                rows.ForEach(row => Apply(row, kind, catalog));
                _dirty.Add((account.Uid, PoolInfo.For(kind).FilePrefix));
            }
            if (account.Achievements.Count > 0)
            {
                _dirty.Add((account.Uid, AchievementsLabel));
            }
        }
    }

    public void SetServer(string? uid, string? serverId)
    {
        var account = Find(uid);
        if (account.ServerId == serverId)
        {
            return;
        }
        account.ServerId = serverId;
        foreach (var kind in account.Rows.Keys)
        {
            _dirty.Add((account.Uid, PoolInfo.For(kind).FilePrefix));
        }
        if (account.Achievements.Count > 0)
        {
            _dirty.Add((account.Uid, AchievementsLabel));
        }
    }

    public string? ServerOf(string? uid) => _accounts.GetValueOrDefault(Key(uid))?.ServerId;

    public IReadOnlyList<PoolHistory> Histories(string? uid)
    {
        var account = _accounts.GetValueOrDefault(Key(uid));
        return account is null
            ? []
            : Enum.GetValues<HistoryKind>().Where(account.Rows.ContainsKey)
                .Select(kind => new PoolHistory(PoolInfo.For(kind), account.Rows[kind], [], []))
                .ToList();
    }

    public IReadOnlyList<AchievementRecord> AchievementsOf(string? uid) => _accounts.GetValueOrDefault(Key(uid))?.Achievements ?? [];

    public ExportContext ContextFor(string? uid)
    {
        var account = _accounts.GetValueOrDefault(Key(uid));
        return new ExportContext(account?.Source ?? "live_capture", account?.CaptureSource, Key(uid), account?.ServerId);
    }

    /// <summary>Writes changed files. Returns how many were written.</summary>
    public int Save(RewardCatalog catalog)
    {
        Directory.CreateDirectory(Folder);
        // First, so a saved file never holds a change whose old rows were not set aside.
        WriteChanges();
        var written = 0;
        foreach (var (uid, label) in _dirty.ToList())
        {
            var account = _accounts[uid];
            var document = label == AchievementsLabel
                ? HistoryJsonWriter.BuildAchievements(account.Achievements, catalog, ContextFor(uid))
                : HistoryJsonWriter.BuildHistory(
                    Histories(uid).Single(history => history.Pool.FilePrefix == label),
                    ContextFor(uid));
            if (WriteIfChanged(Path.Combine(Folder, HistoryJsonWriter.LibraryFileName(uid, label)), HistoryJsonWriter.ToJson(document), backUp: true))
            {
                written++;
            }
            _dirty.Remove((uid, label));
        }
        return written;
    }

    /// <summary>
    /// Saves a capture that missed page 1 on its own. Its timestamp ordinals may not
    /// match the real group, so merging could collide with the wrong saved pull.
    /// </summary>
    public string SavePartial(string? uid, PoolHistory history, ExportContext context, DateTime stamp)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, HistoryJsonWriter.FileName(uid, history.Pool.FilePrefix + PartialMarker.TrimEnd('_'), stamp));
        WriteIfChanged(path, HistoryJsonWriter.ToJson(HistoryJsonWriter.BuildHistory(history, context)));
        return path;
    }

    /// <summary>
    /// Copies a file aside before this session first changes it, so one bad capture or
    /// mapping edit can be undone. A failed copy stops the save rather than risking the only copy.
    /// </summary>
    private void BackUp(string path)
    {
        if (!_backedUp.Add(path) || !File.Exists(path))
        {
            return;
        }
        Directory.CreateDirectory(BackupFolder);
        var name = Path.GetFileNameWithoutExtension(path);
        File.Copy(path, Path.Combine(BackupFolder, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
        foreach (var old in Directory.EnumerateFiles(BackupFolder, $"{name}.*.json").Order(StringComparer.Ordinal).SkipLast(BackupsPerFile))
        {
            File.Delete(old);
        }
    }

    private bool WriteIfChanged(string path, string text, bool backUp = false)
    {
        if (_writtenText.GetValueOrDefault(path) == text)
        {
            return false;
        }
        if (backUp && !_unreadable.Contains(path))
        {
            // Loading can re-save a file unchanged, which needs neither a write nor a backup.
            if (File.Exists(path) && File.ReadAllText(path) == text)
            {
                _writtenText[path] = text;
                return false;
            }
            BackUp(path);
        }
        if (_unreadable.Remove(path) && File.Exists(path))
        {
            // Keep a file we could not parse rather than replacing what may be hand-edited data.
            File.Move(path, path + ".unreadable", overwrite: true);
        }
        AtomicFile.WriteAllText(path, text);
        _writtenText[path] = text;
        return true;
    }

    private static void Apply(HistoryRow row, HistoryKind kind, RewardCatalog catalog)
    {
        var isArc = kind == HistoryKind.ArcMiracleBox;
        // Only one limited board was open at launch, so a row without an event can only be from it.
        if (kind == HistoryKind.LimitedCharacter && string.IsNullOrEmpty(row.EventId) && GameCalendar.IsLaunchPeriod(row.TimestampDecoded))
        {
            row.EventId = GameCalendar.FirstLimitedEvent;
        }
        var meta = catalog.Find(row.RewardId);
        row.IsMappedReward = meta is not null;
        row.Focus = catalog.FocusOf(row.RewardId, row.EventId);
        row.RewardId = meta?.Id ?? row.RewardId;
        row.RewardName = meta?.Name ?? (isArc ? "UNKNOWN" : "");
        row.RewardRank = meta?.Rank ?? (isArc ? "" : null);
        row.RewardType = meta?.Type ?? (isArc ? "arc" : RewardCatalog.InferType(row.RewardId));
    }

    private static void Remember(Account account, string? serverId, string? source, string? captureSource)
    {
        account.ServerId = string.IsNullOrWhiteSpace(serverId) ? account.ServerId : serverId;
        account.Source = string.IsNullOrWhiteSpace(source) ? account.Source : source;
        account.CaptureSource = string.IsNullOrWhiteSpace(captureSource) ? account.CaptureSource : captureSource;
    }

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    private static string Key(string? uid) => string.IsNullOrWhiteSpace(uid) ? "" : uid.Trim();

    private Account Find(string? uid)
    {
        var key = Key(uid);
        if (!_accounts.TryGetValue(key, out var account))
        {
            account = new Account(key);
            _accounts[key] = account;
        }
        return account;
    }
}
