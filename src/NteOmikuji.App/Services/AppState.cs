using System.Globalization;
using System.Runtime.Versioning;
using NteOmikuji.Core;
using NteOmikuji.Core.Analysis;
using NteOmikuji.Core.Capture;
using NteOmikuji.Core.Export;
using NteOmikuji.Core.Import;
using NteOmikuji.Core.Localization;
using NteOmikuji.Core.Mapping;
using NteOmikuji.Core.Protocol;
using NteOmikuji.Core.Session;

namespace NteOmikuji.App.Services;

public sealed record EventUsage(int Rows, string? LastDate);

public enum AppStatus
{
    Idle,
    Capturing,
    Stopping,
    Importing,
}

/// <summary>App-wide state. Packets are read on a background thread; the page observes <see cref="Changed"/>.</summary>
[SupportedOSPlatform("windows")]
public sealed class AppState : IDisposable
{
    private const int MaxActivityLines = 200;
    private const string MissedFirstPage = "DID_NOT_START_AT_PAGE_1";
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan InboundGracePeriod = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MappingReloadDelay = TimeSpan.FromMilliseconds(600);
    private static readonly HttpClient UpdateClient = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly TimeSpan AutoPageSwitchWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AutoPageStartDelay = TimeSpan.FromMilliseconds(800);

    private readonly object _gate = new();
    private readonly object _dataGate = new();
    private readonly string _baseFolder;
    private readonly List<string> _activity = [];
    private readonly MappingStore _mappings;
    private readonly HistoryLibrary _library;
    private readonly AppSettings _settings;
    private readonly Dictionary<HistoryKind, PoolHistory> _partial = [];
    private readonly Dictionary<HistoryKind, IReadOnlyList<CaptureWarning>> _warnings = [];
    private readonly FileSystemWatcher? _mappingWatcher;
    private readonly Timer _mappingTimer;

    private RewardCatalog _catalog = RewardCatalog.Bundled.Value;
    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _autoPageCancellation;
    private Task? _captureTask;
    private HistorySession? _session;
    private string? _account;
    private string? _sessionAccount;
    private string? _typedUid;
    private DateTime _sessionStamp = DateTime.Now;
    private volatile bool _dirty;
    private DateTime _lastRefresh;

    public AppState()
    {
        _baseFolder = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        _mappings = new MappingStore(Path.Combine(_baseFolder, "mappings"));
        _library = new HistoryLibrary(Path.Combine(_baseFolder, "user_data"));
        _settings = AppSettings.Load(_library.Folder);
        ApplyUiLanguage();
        // This app's own saves change the file too, and those are already applied.
        _mappingTimer = new Timer(_ =>
        {
            if (_mappings.HasExternalChanges())
            {
                ReloadMappings();
            }
        });
        try
        {
            _mappings.EnsureSeeded();
            LoadMappings();
            _mappingWatcher = new FileSystemWatcher(_mappings.Folder, "*.csv")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _mappingWatcher.Changed += OnMappingFileChanged;
            _mappingWatcher.Created += OnMappingFileChanged;
            _mappingWatcher.Renamed += OnMappingFileChanged;
            foreach (var issue in _library.Load(_catalog))
            {
                Log(issue);
            }
            _account = _library.Accounts.FirstOrDefault();
            RefreshView();
            if (_settings.AutoUpdateMappings)
            {
                _ = Task.Run(() => UpdateMappingsAsync(quiet: true));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.folderUnusable", exception.Message];
        }
    }

    public event Action? Changed;

    private static UiText L => UiText.Current;

    /// <summary>The interface text in the chosen language. A new language gives a new instance.</summary>
    public UiText Text => UiText.Current;

    /// <summary>Where people put edited or added interface languages.</summary>
    public string LocalesFolder => Path.Combine(_baseFolder, "locales");

    /// <summary>The chosen interface language, or null when it follows Windows.</summary>
    public string? UiLanguageChoice => _settings.UiLanguage;

    public IReadOnlyList<UiLanguage> UiLanguages => UiText.Available(LocalesFolder);

    /// <summary>The interface language Windows asks for, among those available.</summary>
    public string SystemUiLanguage => UiText.Match(CultureInfo.CurrentUICulture, UiLanguages.Select(language => language.Code).ToList());

    public AppStatus Status { get; private set; }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public string? CaptureName { get; private set; }
    public string? FallbackReason { get; private set; }
    public IReadOnlyList<PoolHistory> Histories { get; private set; } = [];
    public IReadOnlyList<AchievementRecord> Achievements { get; private set; } = [];
    public IReadOnlyList<string> MappingIssues { get; private set; } = [];
    public int MappedRewardCount => _catalog.RewardCount;
    public RewardTable Rewards { get; private set; } = RewardTable.Empty;
    public IReadOnlyDictionary<string, int> SeenRewards { get; private set; } = new Dictionary<string, int>();
    public EventTable Events { get; private set; } = EventTable.Empty;
    public IReadOnlyList<ScheduledEvent> Schedule { get; private set; } = [];
    public MysteryBoxTable MysteryBoxes { get; private set; } = MysteryBoxTable.Empty;

    /// <summary>Mystery Boxes this account typed in by hand.</summary>
    public IReadOnlyList<ManualMysteryBox> ManualMysteryBoxes { get; private set; } = [];
    public IReadOnlyDictionary<string, EventUsage> SeenEvents { get; private set; } = new Dictionary<string, EventUsage>();

    /// <summary>Events in the history with no row in events.csv, so nothing marks what is limited on them.</summary>
    public IReadOnlyList<string> UnsetEvents =>
        SeenEvents.Keys.Where(id => !Events.Entries.Any(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).Order(StringComparer.Ordinal).ToList();
    public bool CanUndoMapping => _mappings.CanUndo;
    public bool AutoPaging { get; private set; }
    public string? AutoPageStatus { get; private set; }
    public bool UpdatingMappings { get; private set; }
    public string? MappingUpdateStatus { get; private set; }
    public bool AutoUpdateMappings => _settings.AutoUpdateMappings;
    public int MappingWriteFailures { get; private set; }
    public string DisplayLanguage => _settings.DisplayLanguage;
    public DateTime? LastSaved { get; private set; }
    public long PacketCount => _session?.PacketCount ?? 0;
    public long InboundCount => _session?.InboundCount ?? 0;
    public long OutboundCount => _session?.OutboundCount ?? 0;
    public string DataFolder => _library.Folder;
    public string MappingFolder => _mappings.Folder;
    public string BackupFolder => _library.BackupFolder;
    public string ExportsFolder => Path.Combine(_baseFolder, "exports");
    public string? Account => _account;
    public IReadOnlyList<string> Accounts => _library.Accounts.Where(uid => uid.Length > 0).ToList();
    public string? ServerId => _session?.ServerId ?? _library.ServerOf(_account);

    public IReadOnlyList<string> Activity
    {
        get { lock (_gate) { return _activity.ToList(); } }
    }

    public void Start(string localIp, CaptureBackendKind backend, bool recordPackets = false)
    {
        if (Status != AppStatus.Idle)
        {
            return;
        }
        BeginSession();
        IPacketCapture capture;
        try
        {
            capture = CaptureFactory.Open(localIp, backend);
        }
        catch (CaptureRequiresElevationException exception) when (!Elevation.IsElevated)
        {
            if (Elevation.RelaunchForCapture(localIp, backend, recordPackets))
            {
                MainThread.BeginInvokeOnMainThread(() => Application.Current?.Quit());
                return;
            }
            Notice = L["app.elevationCancelled", exception.Message];
            NotifyChanged();
            return;
        }
        catch (CaptureUnavailableException exception)
        {
            Fail(exception.Message);
            return;
        }

        var session = new HistorySession(localIp, _catalog);
        _session = session;
        _sessionAccount = _account;
        CaptureName = capture.Name;
        FallbackReason = capture.FallbackReason;
        Status = AppStatus.Capturing;
        Log(L["app.captureStarted", capture.Name, capture.Detail]);
        if (recordPackets)
        {
            OpenDebugLog(session, capture.Name);
        }

        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _captureTask = Task.Factory.StartNew(() => ReadPackets(capture, session, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        NotifyChanged();
    }

    /// <summary>The history auto paging would turn: open in the game as far as the packets show, and one with a known button.</summary>
    public HistoryKind? PageableHistory =>
        Status == AppStatus.Capturing && _session?.LastRequested is { } kind && GameWindowInput.CanPage(kind) ? kind : null;

    public static string HistoryLabel(HistoryKind kind) => Labels.Pool(kind);

    /// <summary>Waits for the player to switch to the game, then turns pages until the history ends or the player steps in.</summary>
    public async Task StartAutoPageAsync()
    {
        if (AutoPaging || PageableHistory is not { } kind || _session is not { } session)
        {
            return;
        }
        var cancellation = new CancellationTokenSource();
        _autoPageCancellation = cancellation;
        AutoPaging = true;
        AutoPageStatus = L["autopage.switch", (int)AutoPageSwitchWait.TotalSeconds, HistoryLabel(kind)];
        NotifyChanged();
        var outcome = await Task.Run(async () =>
        {
            try
            {
                var deadline = DateTime.UtcNow + AutoPageSwitchWait;
                while (!GameWindowInput.GameIsForeground())
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        return AutoPageOutcome.LostFocus;
                    }
                    await Task.Delay(100, cancellation.Token);
                }
                await Task.Delay(AutoPageStartDelay, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                return AutoPageOutcome.Cancelled;
            }
            using var input = new GameWindowInput(kind);
            if (!input.HoldsPhysicalMouse)
            {
                Log(L["autopage.noMouseHold"]);
            }
            var pager = new AutoPager(input, () => session.RepliesSeen(kind));
            return await pager.RunAsync(clicks =>
            {
                AutoPageStatus = L["autopage.progress", clicks];
                NotifyChanged();
            }, cancellation.Token);
        });
        AutoPaging = false;
        _autoPageCancellation = null;
        cancellation.Dispose();
        AutoPageStatus = outcome switch
        {
            AutoPageOutcome.ReachedEnd => L["autopage.reachedEnd", HistoryLabel(kind)],
            AutoPageOutcome.LostFocus => L["autopage.lostFocus"],
            AutoPageOutcome.Interrupted => L["autopage.interrupted"],
            AutoPageOutcome.ClickRefused => L["autopage.refused"],
            AutoPageOutcome.ReachedLimit => L["autopage.limit", AutoPager.MaxClicks],
            _ => L["autopage.cancelled"],
        };
        Log(AutoPageStatus);
        NotifyChanged();
    }

    public void StopAutoPage() => _autoPageCancellation?.Cancel();

    public async Task StopAsync()
    {
        if (Status != AppStatus.Capturing || _captureTask is null)
        {
            return;
        }
        StopAutoPage();
        Status = AppStatus.Stopping;
        NotifyChanged();
        _cancellation?.Cancel();
        await _captureTask;
        await Task.Run(() =>
        {
            _session?.Finish();
            Ingest();
        });
        Status = AppStatus.Idle;
        Log(L["app.stopped", PacketCount.ToString("N0")]);
        NotifyChanged();
    }

    /// <summary>Accepts .flows captures, exported JSON, and mapping CSV or JSON, told apart by content.</summary>
    public async Task ImportAsync(IReadOnlyList<(string Name, byte[] Bytes)> files)
    {
        if (Status != AppStatus.Idle)
        {
            return;
        }
        Error = null;
        Notice = null;
        Status = AppStatus.Importing;
        NotifyChanged();
        try
        {
            await Task.Run(() =>
            {
                foreach (var (name, bytes) in files)
                {
                    try
                    {
                        Log(L["app.imported", name, ImportFile(name, bytes)]);
                    }
                    catch (Exception exception) when (exception is InvalidDataException or FormatException or OverflowException or IOException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
                    {
                        Error = L["app.importFailed", name, exception.Message];
                        Log(Error);
                    }
                }
                Persist();
            });
        }
        finally
        {
            Status = AppStatus.Idle;
            NotifyChanged();
        }
    }

    public void SelectAccount(string? typed)
    {
        lock (_dataGate)
        {
            _typedUid = string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
            _account = _typedUid ?? _session?.UserUid ?? _account;
        }
        Ingest();
        NotifyChanged();
    }

    public void SetServer(string? serverId)
    {
        lock (_dataGate)
        {
            _library.SetServer(_account, string.IsNullOrWhiteSpace(serverId) ? null : serverId);
        }
        Persist();
        NotifyChanged();
    }

    public string ExportJson(PoolHistory history)
    {
        lock (_dataGate)
        {
            return HistoryJsonWriter.ToJson(HistoryJsonWriter.BuildHistory(history, _library.ContextFor(_account)));
        }
    }

    public void ReloadMappings()
    {
        ApplyMappings();
        Log(L["app.mappingsReloaded", _catalog.RewardCount]);
        NotifyChanged();
    }

    /// <summary>Writes history for spreadsheets. Returns the file, or null when it could not be written.</summary>
    public string? ExportCsv(IReadOnlyList<PoolHistory> histories, string label)
    {
        try
        {
            Directory.CreateDirectory(ExportsFolder);
            var path = Path.Combine(ExportsFolder, $"NTE_{label}_{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            AtomicFile.WriteAllText(path, HistoryCsv.ToText(histories, DisplayName, EventName), withBom: true);
            Log(L["app.csvExported", path]);
            NotifyChanged();
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.csvFailed", exception.Message];
            NotifyChanged();
            return null;
        }
    }

    /// <summary>Saves a share image. Returns the file, or null when it could not be written.</summary>
    public string? SaveShareImage(byte[] image, string label)
    {
        try
        {
            Directory.CreateDirectory(ExportsFolder);
            var path = Path.Combine(ExportsFolder, $"NTE_share_{label}_{DateTime.Now:yyyyMMdd-HHmmss}.png");
            File.WriteAllBytes(path, image);
            Log(L["app.shareSaved", path]);
            NotifyChanged();
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.shareFailed", exception.Message];
            NotifyChanged();
            return null;
        }
    }

    public string DisplayName(HistoryRow row)
    {
        var name = _catalog.Find(row.RewardId)?.Localized(_settings.DisplayLanguage);
        return string.IsNullOrEmpty(name) ? row.RewardId : name;
    }

    /// <summary>A reward's name in the display language, or null when the mapping does not have it.</summary>
    public string? RewardName(string id)
    {
        var name = _catalog.Find(id)?.Localized(_settings.DisplayLanguage);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>An event is named after the first reward it features.</summary>
    public string? EventName(string id)
    {
        var featured = Events.Entries.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Featured.FirstOrDefault();
        return featured is null ? null : RewardName(featured) ?? featured;
    }

    /// <summary>A Mystery Box pool's grand prizes, or null when events.csv has no row for it.</summary>
    public IReadOnlyCollection<string>? GrandPrizes(string poolId) =>
        Events.Entries.FirstOrDefault(entry => entry.Id.Equals(poolId, StringComparison.OrdinalIgnoreCase))?.Featured;

    /// <summary>What a Mystery Box is called: its name from the weight table, else its first grand prize, else its ID.</summary>
    public string MysteryBoxName(string poolId) =>
        MysteryBoxes.Find(poolId)?.Name(_settings.DisplayLanguage) ?? EventName(poolId) ?? poolId;

    /// <summary>
    /// Boxes that can be typed in by hand, newest first: every box the weight table or events.csv knows of,
    /// except those already captured, which are exact.
    /// </summary>
    public IReadOnlyList<string> ManualMysteryChoices
    {
        get
        {
            var captured = Histories.Where(history => history.Pool.Kind == HistoryKind.MysteryBox).SelectMany(history => history.Rows)
                .Select(row => row.EventId ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var listed = MysteryBoxes.Pools;
            var unlisted = Events.Entries.Select(entry => entry.Id).Where(id => MysteryBoxDecoder.IsPoolId(id) && MysteryBoxes.Find(id) is null);
            return unlisted.Concat(listed).Where(id => !captured.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public ManualMysteryBox? ManualEntryFor(string pool) =>
        ManualMysteryBoxes.FirstOrDefault(box => box.Pool.Equals(pool, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves a hand-entered box, replacing any earlier one for the pool. Returns what is wrong when it cannot be saved.</summary>
    public string? SaveManualMysteryBox(ManualMysteryBox entry)
    {
        if (MysteryBoxManual.Problem(entry, MysteryBoxes.Find(entry.Pool), id => RewardName(id) ?? id) is { } problem)
        {
            return problem;
        }
        return WriteManual([.. ManualMysteryBoxes.Where(box => !box.Pool.Equals(entry.Pool, StringComparison.OrdinalIgnoreCase)), entry]);
    }

    public string? DeleteManualMysteryBox(string pool) =>
        WriteManual(ManualMysteryBoxes.Where(box => !box.Pool.Equals(pool, StringComparison.OrdinalIgnoreCase)).ToList());

    private string? WriteManual(IReadOnlyList<ManualMysteryBox> boxes)
    {
        var path = MysteryBoxManual.PathFor(_library.Folder, _account);
        try
        {
            MysteryBoxManual.Save(path, boxes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return L["mystery.manualWriteFailed", path, exception.Message];
        }
        ManualMysteryBoxes = boxes;
        NotifyChanged();
        return null;
    }

    /// <summary>A Mystery Box pool's minor prizes, or null when events.csv names none.</summary>
    public IReadOnlyCollection<string>? MinorPrizes(string poolId) =>
        Events.Entries.FirstOrDefault(entry => entry.Id.Equals(poolId, StringComparison.OrdinalIgnoreCase))?.Minor is { Count: > 0 } minor ? minor : null;

    /// <summary>Unless the player set otherwise, a grand prize is worth 1 and the minor prizes share 0.75 between them.</summary>
    public const double DefaultGrandValue = 1;
    public const double DefaultMinorTotal = 0.75;

    public double DefaultMysteryValue(string poolId, string rewardId)
    {
        if (GrandPrizes(poolId)?.Contains(rewardId, StringComparer.OrdinalIgnoreCase) == true)
        {
            return DefaultGrandValue;
        }
        return MinorPrizes(poolId) is { } minor && minor.Contains(rewardId, StringComparer.OrdinalIgnoreCase) ? DefaultMinorTotal / minor.Count : 0;
    }

    public double MysteryValue(string poolId, string rewardId) =>
        _settings.MysteryValues.GetValueOrDefault(poolId.ToLowerInvariant())?.GetValueOrDefault(rewardId.ToLowerInvariant()) is { } value
            ? value
            : DefaultMysteryValue(poolId, rewardId);

    public bool IsMysteryValueSet(string poolId, string rewardId) =>
        _settings.MysteryValues.GetValueOrDefault(poolId.ToLowerInvariant())?.ContainsKey(rewardId.ToLowerInvariant()) == true;

    /// <summary>Saves what a prize is worth. Null, or the default itself, goes back to following the default.</summary>
    public void SetMysteryValue(string poolId, string rewardId, double? value)
    {
        var pool = poolId.ToLowerInvariant();
        var reward = rewardId.ToLowerInvariant();
        if (value is not { } chosen || !double.IsFinite(chosen) || chosen < 0 || chosen == DefaultMysteryValue(poolId, rewardId))
        {
            if (_settings.MysteryValues.TryGetValue(pool, out var set) && set.Remove(reward) && set.Count == 0)
            {
                _settings.MysteryValues.Remove(pool);
            }
        }
        else
        {
            if (!_settings.MysteryValues.TryGetValue(pool, out var set))
            {
                _settings.MysteryValues[pool] = set = [];
            }
            set[reward] = chosen;
        }
        SaveSettings();
        NotifyChanged();
    }

    public void ResetMysteryValues(string poolId)
    {
        if (_settings.MysteryValues.Remove(poolId.ToLowerInvariant()))
        {
            SaveSettings();
            NotifyChanged();
        }
    }

    public void SaveEventMinor(string id, string? minor) => ChangeMappings(() => _mappings.SaveEventMinor(id, EventEntry.ParseFeatured(minor)));

    /// <summary>A reward's rank as mapped now, since a row keeps the rank it was captured with.</summary>
    public string? RewardRank(string id) => _catalog.Find(id)?.Rank is { Length: > 0 } rank ? rank : null;

    public void SaveEvent(string id, string? featured) => ChangeMappings(() => _mappings.SaveEvent(id, EventEntry.ParseFeatured(featured)));

    public void DeleteEvent(string id) => ChangeMappings(() => _mappings.DeleteEvent(id));

    public bool IsLocaleVisible(string locale) => _settings.VisibleLocales.Contains(locale);

    public void SetLocaleVisible(string locale, bool visible)
    {
        if (visible)
        {
            _settings.VisibleLocales.Add(locale);
        }
        else
        {
            _settings.VisibleLocales.Remove(locale);
        }
        SaveSettings();
        NotifyChanged();
    }

    /// <param name="code">A language code, or null to follow Windows.</param>
    public void SetUiLanguage(string? code)
    {
        _settings.UiLanguage = string.IsNullOrWhiteSpace(code) ? null : UiText.Normalize(code);
        ApplyUiLanguage();
        SaveSettings();
        NotifyChanged();
    }

    /// <summary>Rereads the locales folder, for when a translation file was edited.</summary>
    public void ReloadUiLanguage()
    {
        ApplyUiLanguage();
        NotifyChanged();
    }

    /// <summary>
    /// Creates the locales folder with the built-in text as starting points. The copies
    /// start with an underscore, so they never take effect and are refreshed each time.
    /// </summary>
    public string PrepareLocalesFolder()
    {
        try
        {
            Directory.CreateDirectory(LocalesFolder);
            foreach (var code in UiText.BuiltInLanguages)
            {
                AtomicFile.WriteAllText(Path.Combine(LocalesFolder, UiText.ReferencePrefix + code + ".json"), UiText.BuiltInJson(code));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.writeFailed", LocalesFolder, exception.Message];
            NotifyChanged();
        }
        return LocalesFolder;
    }

    private void ApplyUiLanguage()
    {
        var text = UiText.Load(_settings.UiLanguage ?? SystemUiLanguage, LocalesFolder);
        UiText.Current = text;
        if (text.Issues.Count > 0)
        {
            Log(L["app.localeIssues", Labels.List(text.Issues)]);
        }
    }

    public void SetDisplayLanguage(string locale)
    {
        _settings.DisplayLanguage = locale;
        SaveSettings();
        NotifyChanged();
    }

    public void SaveReward(RewardEntry entry) => ChangeMappings(() => _mappings.SaveReward(entry));

    public void DeleteReward(string id) => ChangeMappings(() => _mappings.DeleteReward(id));

    public void UndoMapping() => ChangeMappings(() => _mappings.Undo());

    public void FillMappingsFromBundled() => ChangeMappings(() => Log(L["app.filled", _mappings.FillFromBundled()]));

    public void SetAutoUpdateMappings(bool enabled)
    {
        _settings.AutoUpdateMappings = enabled;
        SaveSettings();
        NotifyChanged();
    }

    /// <summary>Downloads the latest tables and takes what changed, keeping local edits. A failed startup check is only logged.</summary>
    public async Task UpdateMappingsAsync(bool quiet = false)
    {
        if (UpdatingMappings)
        {
            return;
        }
        UpdatingMappings = true;
        NotifyChanged();
        try
        {
            var download = await new MappingUpdater(UpdateClient, MappingUpdater.SourceOrDefault(_settings.MappingSource)).DownloadAsync();
            if (download.Files.Count == 0)
            {
                throw new InvalidDataException(L["app.noMappingFiles"]);
            }
            var changed = 0;
            var applied = ChangeMappings(() => changed = _mappings.ApplyUpdate(download.Files));
            if (applied)
            {
                var skipped = download.Missing.Count > 0 ? L["app.missingFiles", Labels.List(download.Missing)] : "";
                MappingUpdateStatus = (changed > 0 ? L["app.updated", changed] : L["app.upToDate"]) + skipped;
                Log(MappingUpdateStatus);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            MappingUpdateStatus = L["app.updateFailed", exception.Message];
            Log(MappingUpdateStatus);
            if (!quiet)
            {
                Error = MappingUpdateStatus;
            }
        }
        finally
        {
            UpdatingMappings = false;
            NotifyChanged();
        }
    }

    /// <summary>
    /// Overwrites the mapping files with GitHub's or the built-in copy, dropping every local edit and deletion.
    /// One undo brings the old files back.
    /// </summary>
    public async Task ForceReplaceMappingsAsync(bool fromGitHub)
    {
        if (UpdatingMappings)
        {
            return;
        }
        UpdatingMappings = true;
        NotifyChanged();
        var source = fromGitHub ? L["app.sourceGitHub"] : L["app.sourceBundled"];
        try
        {
            var skipped = "";
            var changed = 0;
            bool applied;
            if (fromGitHub)
            {
                var download = await new MappingUpdater(UpdateClient, MappingUpdater.SourceOrDefault(_settings.MappingSource)).DownloadAsync();
                if (download.Files.Count == 0)
                {
                    throw new InvalidDataException(L["app.noMappingFiles"]);
                }
                skipped = download.Missing.Count > 0 ? L["app.missingFiles", Labels.List(download.Missing)] : "";
                applied = ChangeMappings(() => changed = _mappings.Replace(download.Files));
            }
            else
            {
                applied = ChangeMappings(() => changed = _mappings.ReplaceWithBundled());
            }
            if (applied)
            {
                MappingUpdateStatus = (changed > 0 ? L["app.replaced", source, changed] : L["app.sameAs", source]) + skipped;
                Log(MappingUpdateStatus);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            MappingUpdateStatus = L["app.replaceFailed", source, exception.Message];
            Log(MappingUpdateStatus);
            Error = MappingUpdateStatus;
        }
        finally
        {
            UpdatingMappings = false;
            NotifyChanged();
        }
    }

    /// <summary>Returns true when the language now exists, and shows it.</summary>
    public bool AddLocale(string locale)
    {
        var code = locale.Trim().ToLowerInvariant();
        var added = ChangeMappings(() => _mappings.AddLocale(code));
        if (added)
        {
            SetLocaleVisible(code, true);
        }
        return added;
    }

    /// <summary>Applies an edit to the CSV, then to the screen and saved history. Excel locking the file is the usual failure.</summary>
    private bool ChangeMappings(Action change)
    {
        try
        {
            lock (_dataGate)
            {
                change();
            }
            ApplyMappings();
            Error = null;
            NotifyChanged();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.mappingLocked", exception.Message];
        }
        catch (InvalidDataException exception)
        {
            Error = exception.Message;
        }
        // Rebuilds the rows so inputs stop showing text that was not saved.
        MappingWriteFailures++;
        NotifyChanged();
        return false;
    }

    private void ApplyMappings()
    {
        LoadMappings();
        lock (_dataGate)
        {
            _library.ApplyCatalog(_catalog);
        }
        Ingest();
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save(_library.Folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.settingsFailed", exception.Message];
        }
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        _captureTask?.Wait(TimeSpan.FromSeconds(2));
        _cancellation?.Dispose();
        _mappingWatcher?.Dispose();
        _mappingTimer.Dispose();
    }

    private string ImportFile(string name, byte[] bytes)
    {
        switch (ImportedFiles.Classify(name, bytes))
        {
            case ImportKind.Flows:
                var flow = FlowCaptureFile.Import(bytes, _catalog);
                _session = flow.Session;
                _sessionAccount = _account;
                _partial.Clear();
                _warnings.Clear();
                CaptureName = "mitmproxy_flows";
                Ingest("packet_capture");
                return L["app.importPages", flow.CandidatePairs];
            case ImportKind.HistoryExport:
                var history = ImportedFiles.ReadHistory(bytes);
                lock (_dataGate)
                {
                    var uid = history.UserUid ?? _account;
                    _library.Merge(uid, history.Pool.Kind, history.Rows, history.ServerId, history.Source, history.CaptureSource, _catalog);
                    ShowImportedAccount(uid);
                    CaptureName = history.CaptureSource ?? "json";
                    RefreshView();
                }
                return L["app.importRows", Labels.Pool(history.Pool.Kind), history.Rows.Count];
            case ImportKind.GachaExporterRecords:
                var records = ImportedFiles.ReadGachaExporter(bytes);
                lock (_dataGate)
                {
                    var parts = new List<string>();
                    var skipped = 0;
                    foreach (var (kind, rows) in records.Rows)
                    {
                        var (added, duplicates) = _library.Fill(_account, kind, rows, _catalog);
                        skipped += duplicates;
                        if (added > 0)
                        {
                            parts.Add(L["app.importRows", Labels.Pool(kind), added]);
                        }
                    }
                    ShowImportedAccount(_account);
                    RefreshView();
                    var summary = parts.Count == 0 ? L["app.importNothingMissing"] : L["app.importFilled", Labels.List(parts)];
                    Notice = L["app.importSummary", summary, skipped] + (records.Ignored > 0 ? L["app.importIgnored", records.Ignored] : "");
                    return Notice;
                }
            case ImportKind.AchievementExport:
                var achievements = ImportedFiles.ReadAchievements(bytes);
                lock (_dataGate)
                {
                    var uid = achievements.UserUid ?? _account;
                    _library.Merge(uid, achievements.Records, achievements.ServerId, achievements.Source, achievements.CaptureSource);
                    ShowImportedAccount(uid);
                    RefreshView();
                }
                return L["app.importAchievements", achievements.Records.Count];
            case ImportKind.AchievementMapping:
                var achievementRows = _mappings.Import(true, ImportedFiles.ReadMapping(name, bytes, true));
                ReloadMappings();
                return L["app.importAchievementMappings", achievementRows];
            default:
                var rewardRows = _mappings.Import(false, ImportedFiles.ReadMapping(name, bytes, false));
                ReloadMappings();
                return L["app.importRewardMappings", rewardRows];
        }
    }

    /// <summary>
    /// An import can belong to another account. The earlier session's pulls are
    /// already saved, so end it; otherwise a later refresh would write them here too.
    /// </summary>
    private void ShowImportedAccount(string? uid)
    {
        if (uid != _account)
        {
            _session = null;
            _typedUid = null;
            _partial.Clear();
            _warnings.Clear();
            _account = uid;
        }
    }

    private void OnMappingFileChanged(object sender, FileSystemEventArgs change)
    {
        // Editors raise several events per save, so wait for them to settle.
        if (change.Name is MappingStore.RewardsFile or MappingStore.AchievementsFile or MappingStore.EventsFile or MappingStore.ScheduleFile or MappingStore.MysteryBoxesFile)
        {
            _mappingTimer.Change(MappingReloadDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void LoadMappings()
    {
        var result = _mappings.Load();
        MappingIssues = result.Issues;
        if (result.Catalog is { } catalog)
        {
            _catalog = catalog;
            Rewards = result.Rewards;
            Events = result.Events ?? EventTable.Empty;
            Schedule = result.Schedule ?? [];
            MysteryBoxes = result.MysteryBoxes ?? MysteryBoxTable.Empty;
            if (_session is { } session)
            {
                session.Catalog = catalog;
            }
        }
    }

    private void ReadPackets(IPacketCapture capture, HistorySession session, CancellationToken token)
    {
        var startedAt = DateTime.UtcNow;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (capture.Read() is { } packet)
                {
                    foreach (var page in session.Process(packet))
                    {
                        Log(L["app.pageCaptured", Labels.Pool(page.Kind), page.Page]);
                        _dirty = true;
                    }
                }
                if (DateTime.UtcNow - _lastRefresh >= RefreshInterval)
                {
                    _lastRefresh = DateTime.UtcNow;
                    if (Notice is null && session.OutboundCount > 0 && session.InboundCount == 0 && _lastRefresh - startedAt > InboundGracePeriod)
                    {
                        Notice = L["app.noInbound"];
                    }
                    if (_dirty)
                    {
                        _dirty = false;
                        Ingest();
                    }
                    NotifyChanged();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException)
        {
            Fail(L["app.captureInterrupted", exception.Message]);
            Status = AppStatus.Stopping;
        }
        finally
        {
            capture.Dispose();
            CloseDebugLog(session);
        }
    }

    private void OpenDebugLog(HistorySession session, string captureName)
    {
        try
        {
            session.DebugLog = PacketDebugLog.Create(Path.Combine(_baseFolder, PacketDebugLog.FolderName), captureName);
            Log(L["app.debugLogStarted", session.DebugLog.Path]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Notice = L["app.debugLogFailed", exception.Message];
        }
    }

    private void CloseDebugLog(HistorySession session)
    {
        if (session.DebugLog is not { } log)
        {
            return;
        }
        log.Dispose();
        var count = log.EntryCount.ToString("N0");
        Log(log.Failure is { } failure ? L["app.debugLogBroken", count, failure]
            : log.Truncated ? L["app.debugLogFull", count, log.Path]
            : L["app.debugLogDone", count, log.Path]);
    }

    /// <summary>Moves what the current session decoded into the library and saves it.</summary>
    private void Ingest(string source = "live_capture")
    {
        lock (_dataGate)
        {
            if (_session is { } session)
            {
                _account = _typedUid ?? session.UserUid ?? _sessionAccount;
                var captureName = CaptureName;
                foreach (var earlier in session.TakeSuperseded().Where(history => history.Warnings.All(warning => warning.Code != MissedFirstPage)))
                {
                    _library.Merge(_account, earlier.Pool.Kind, earlier.Rows, session.ServerId, source, captureName, _catalog);
                }
                foreach (var history in session.BuildHistories())
                {
                    _warnings[history.Pool.Kind] = history.Warnings;
                    if (history.Warnings.Any(warning => warning.Code == MissedFirstPage))
                    {
                        _partial[history.Pool.Kind] = history;
                        TrySave(() => _library.SavePartial(_account, history, _library.ContextFor(_account) with { Source = source, CaptureSource = captureName }, _sessionStamp));
                    }
                    else
                    {
                        _partial.Remove(history.Pool.Kind);
                        _library.Merge(_account, history.Pool.Kind, history.Rows, session.ServerId, source, captureName, _catalog);
                    }
                }
                if (session.Achievements.Count > 0)
                {
                    _library.Merge(_account, session.Achievements, session.ServerId, source, captureName);
                }
            }
            ReportMergeNotes(_library.TakeNotes());
            RefreshView();
        }
        Persist();
    }

    private void ReportMergeNotes(MergeNotes notes)
    {
        if (notes.ChangedSeconds > 0)
        {
            Notice = L["app.changedSeconds", notes.ChangedSeconds, _library.ChangesFolder, _library.BackupFolder];
            Log(Notice);
        }
        else if (notes.HeldBack > 0)
        {
            var message = L["app.heldBack"];
            if (Notice != message)
            {
                Notice = message;
                Log(message);
            }
        }
    }

    private void Persist()
    {
        lock (_dataGate)
        {
            TrySave(() =>
            {
                if (_library.Save(_catalog) > 0)
                {
                    LastSaved = DateTime.Now;
                }
            });
        }
    }

    private void TrySave(Action save)
    {
        try
        {
            save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.writeFailed", _library.Folder, exception.Message];
        }
    }

    private void RefreshView()
    {
        var saved = _library.Histories(_account);
        var kinds = saved.Select(history => history.Pool.Kind).Concat(_partial.Keys).Distinct().Order();
        Histories = kinds.Select(kind =>
        {
            var rows = saved.FirstOrDefault(history => history.Pool.Kind == kind)?.Rows ?? [];
            if (_partial.TryGetValue(kind, out var partial))
            {
                var known = rows.Select(row => row.Uid).ToHashSet();
                rows = partial.Rows.Where(row => !known.Contains(row.Uid)).Concat(rows)
                    .OrderByDescending(row => row.TimestampDecoded, StringComparer.Ordinal).ToList();
            }
            var warnings = _warnings.GetValueOrDefault(kind) ?? [];
            // The flag is saved with the rows, so this still shows after a restart.
            if (rows.Any(row => row.Unverified) && warnings.All(warning => warning.Code != HistoryAssembly.UnverifiedCode))
            {
                warnings = [.. warnings, HistoryAssembly.UnverifiedWarning()];
            }
            return new PoolHistory(PoolInfo.For(kind), rows, warnings, []);
        }).ToList();
        Achievements = _library.AchievementsOf(_account);
        try
        {
            ManualMysteryBoxes = MysteryBoxManual.Load(MysteryBoxManual.PathFor(_library.Folder, _account));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ManualMysteryBoxes = [];
            Log(L["mystery.manualUnreadable", MysteryBoxManual.PathFor(_library.Folder, _account), exception.Message]);
        }
        SeenRewards = Histories.SelectMany(history => history.Rows).Where(row => row.RewardId.Length > 0)
            .GroupBy(row => row.RewardId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        // A Mystery Box pool is set up like an event, with its grand prize as the featured reward.
        SeenEvents = Histories.SelectMany(history => history.Rows).Where(row => !string.IsNullOrEmpty(row.EventId))
            .GroupBy(row => row.EventId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => new EventUsage(group.Count(), group.Max(row => row.TimestampDecoded)), StringComparer.OrdinalIgnoreCase);
    }

    private void BeginSession()
    {
        lock (_dataGate)
        {
            Error = null;
            Notice = null;
            CaptureName = null;
            FallbackReason = null;
            _session = null;
            _partial.Clear();
            _warnings.Clear();
            _sessionStamp = DateTime.Now;
            RefreshView();
        }
    }

    private void Fail(string message)
    {
        Error = message;
        Log(message);
        NotifyChanged();
    }

    private void Log(string message)
    {
        lock (_gate)
        {
            _activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
            if (_activity.Count > MaxActivityLines)
            {
                _activity.RemoveAt(_activity.Count - 1);
            }
        }
    }

    private void NotifyChanged() => Changed?.Invoke();
}
