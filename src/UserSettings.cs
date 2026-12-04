using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace AICleaner;

public sealed class CleanerSettings
{
    public const string CurrentFormatTag = "ai-cleaner-settings-v1";

    public string FormatTag { get; set; } = CurrentFormatTag;
    public int TempMinAgeDays { get; set; } = 3;
    public int WorkspaceMinSizeMB { get; set; } = 200;
    public int WorkspaceMinAgeDays { get; set; } = 7;
    public string UiLanguage { get; set; } = "zh-CN";
    public string UiTheme { get; set; } = "light";
    public bool EnableTrayLowSpaceAlert { get; set; } = false;
    public int LowSpaceAlertThresholdGB { get; set; } = 30;
    public long CumulativeFreedBytes { get; set; } = 0;
    public long CumulativeRecycledBytes { get; set; } = 0;
    public string CustomCodexCacheRoot { get; set; } = "";
    public List<string> ExtraWorkspaceRoots { get; set; } = new();
    public List<string> ExtraProtectedSubtrees { get; set; } = new();
    public List<string> ExtraBackupDirs { get; set; } = new();
    public List<string> WhitelistedPaths { get; set; } = new();

    public CleanerSettings Clone() => new()
    {
        FormatTag = FormatTag,
        TempMinAgeDays = TempMinAgeDays,
        WorkspaceMinSizeMB = WorkspaceMinSizeMB,
        WorkspaceMinAgeDays = WorkspaceMinAgeDays,
        UiLanguage = UiLanguage,
        UiTheme = UiTheme,
        EnableTrayLowSpaceAlert = EnableTrayLowSpaceAlert,
        LowSpaceAlertThresholdGB = LowSpaceAlertThresholdGB,
        CumulativeFreedBytes = CumulativeFreedBytes,
        CumulativeRecycledBytes = CumulativeRecycledBytes,
        CustomCodexCacheRoot = CustomCodexCacheRoot,
        ExtraWorkspaceRoots = new List<string>(ExtraWorkspaceRoots),
        ExtraProtectedSubtrees = new List<string>(ExtraProtectedSubtrees),
        ExtraBackupDirs = new List<string>(ExtraBackupDirs),
        WhitelistedPaths = new List<string>(WhitelistedPaths)
    };
}

public static class SettingsStore
{
    private sealed class SettingsSnapshot
    {
        public required CleanerSettings Data { get; init; }
        public required string[] NormalizedWhitelist { get; init; }
        public required string[] NormalizedExtraProtected { get; init; }
        public required string[] NormalizedExtraWorkspaces { get; init; }
        public required string[] NormalizedCustomCodexProtected { get; init; }
        public required string[] NormalizedCustomCodexContainers { get; init; }
        public required string SourcePath { get; init; }
        public required bool FileExisted { get; init; }
        public required DateTime FileLastWriteUtc { get; init; }
        public required long FileLength { get; init; }
        public long LastStatCheckTickMs;
        public bool LoadFailed { get; init; }
        public string? LoadError { get; init; }
    }

    private sealed class TestScopeHandle : IDisposable
    {
        private readonly string? _prevOverride;
        private bool _disposed;

        public TestScopeHandle(string? prevOverride) => _prevOverride = prevOverride;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (Sync)
            {
                _settingsPathOverride = _prevOverride;
                _snapshot = null;
            }
        }
    }

    // Known keys that legitimately belong to CleanerSettings JSON backups
    private static readonly HashSet<string> RecognizedSettingsKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(CleanerSettings.FormatTag),
        nameof(CleanerSettings.TempMinAgeDays),
        nameof(CleanerSettings.WorkspaceMinSizeMB),
        nameof(CleanerSettings.WorkspaceMinAgeDays),
        nameof(CleanerSettings.UiLanguage),
        nameof(CleanerSettings.UiTheme),
        nameof(CleanerSettings.EnableTrayLowSpaceAlert),
        nameof(CleanerSettings.LowSpaceAlertThresholdGB),
        nameof(CleanerSettings.CumulativeFreedBytes),
        nameof(CleanerSettings.CumulativeRecycledBytes),
        nameof(CleanerSettings.CustomCodexCacheRoot),
        nameof(CleanerSettings.ExtraWorkspaceRoots),
        nameof(CleanerSettings.ExtraProtectedSubtrees),
        nameof(CleanerSettings.ExtraBackupDirs),
        nameof(CleanerSettings.WhitelistedPaths)
    };

    // Signature top-level keys from scan reports / audit logs that MUST NEVER be accepted as settings backups
    private static readonly HashSet<string> ForbiddenReportKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "zones", "candidates", "readOnly", "recycleBin", "outcomes", "summary", "appVersion", "generatedAt"
    };

    public static readonly string DefaultSettingsPath = Path.Combine(SafetyGuard.AppDataBase, "settings.json");
    private static string? _settingsPathOverride;
    public static string SettingsPath => _settingsPathOverride ?? DefaultSettingsPath;

    private static readonly object Sync = new();
    private static volatile SettingsSnapshot? _snapshot;

    /// <summary>
    /// Isolates all SettingsStore reads and writes to a temporary file path (used by --self-test so
    /// built-in tests NEVER touch or overwrite the real %LOCALAPPDATA%\AICleaner\settings.json).
    /// </summary>
    public static IDisposable EnterIsolatedTestScope(string isolatedSettingsPath)
    {
        lock (Sync)
        {
            string? prev = _settingsPathOverride;
            _settingsPathOverride = isolatedSettingsPath;
            _snapshot = null;
            return new TestScopeHandle(prev);
        }
    }

    public static bool IsSettingsCorrupted => GetOrLoadSnapshot().LoadFailed;
    public static string? SettingsLoadError => GetOrLoadSnapshot().LoadError;

    private static (bool Exists, DateTime LastWriteUtc, long Length) ProbeFileStamp(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return (false, DateTime.MinValue, -1);
            return (true, fi.LastWriteTimeUtc, fi.Length);
        }
        catch
        {
            // Treat stat failure as a stamp change so Load() enters fail-closed detection
            return (true, DateTime.UtcNow, -2);
        }
    }

    private static bool IsSnapshotFresh(SettingsSnapshot snap, string path)
    {
        if (!snap.SourcePath.Equals(path, StringComparison.OrdinalIgnoreCase))
            return false;
        var (exists, mtime, len) = ProbeFileStamp(path);
        return snap.FileExisted == exists && snap.FileLastWriteUtc == mtime && snap.FileLength == len;
    }

    private static T WithCrossProcessLock<T>(Func<T> action)
    {
        // Only hold named cross-process mutex for the real user settings file
        if (_settingsPathOverride != null)
            return action();

        using var mutex = new Mutex(false, @"Local\AICleaner_Settings_Mutex_v1");
        bool acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            return action();
        }
        finally
        {
            if (acquired)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static SettingsSnapshot LoadFromDiskLocked(string path)
    {
        var (exists, mtime, len) = ProbeFileStamp(path);
        if (!exists)
        {
            return BuildSnapshot(NormalizeSettings(new CleanerSettings()), path, exists: false, DateTime.MinValue, -1, loadFailed: false, loadError: null);
        }

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            using (var doc = JsonDocument.Parse(text))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Root JSON value is not an object.");
            }
            var parsed = JsonSerializer.Deserialize<CleanerSettings>(text)
                         ?? throw new InvalidDataException("Deserialized settings object is null.");
            var clean = NormalizeSettings(parsed);
            var (ex2, mt2, ln2) = ProbeFileStamp(path);
            return BuildSnapshot(clean, path, ex2, mt2, ln2, loadFailed: false, loadError: null);
        }
        catch (Exception ex)
        {
            // Fail-Closed: NEVER silently fall back to an empty whitelist without flagging corruption!
            return BuildSnapshot(
                NormalizeSettings(new CleanerSettings()),
                path,
                exists: true,
                mtime,
                len,
                loadFailed: true,
                loadError: ex.Message);
        }
    }

    private static SettingsSnapshot GetOrLoadSnapshot(bool forceReload = false)
    {
        string path = SettingsPath;
        var snap = _snapshot;
        long nowTick = Environment.TickCount64;
        if (!forceReload && snap != null && snap.SourcePath.Equals(path, StringComparison.OrdinalIgnoreCase))
        {
            // Lock-free 500ms stat throttle eliminates millions of FileInfo syscalls during deep directory scans,
            // while ReloadFromDisk() still forces immediate synchronous disk reload before any destructive operation.
            long lastCheck = Volatile.Read(ref snap.LastStatCheckTickMs);
            if (nowTick - lastCheck < 500)
                return snap;

            if (IsSnapshotFresh(snap, path))
            {
                Volatile.Write(ref snap.LastStatCheckTickMs, nowTick);
                return snap;
            }
        }

        lock (Sync)
        {
            path = SettingsPath;
            snap = _snapshot;
            if (!forceReload && snap != null && IsSnapshotFresh(snap, path))
            {
                Volatile.Write(ref snap.LastStatCheckTickMs, Environment.TickCount64);
                return snap;
            }

            _snapshot = LoadFromDiskLocked(path);
            return _snapshot;
        }
    }

    /// <summary>Forces an immediate re-read from disk (used before destructive operations to sync cross-process edits).</summary>
    public static CleanerSettings ReloadFromDisk() => GetOrLoadSnapshot(forceReload: true).Data.Clone();

    private static List<string> CleanPathList(List<string>? raw) =>
        (raw ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static CleanerSettings NormalizeSettings(CleanerSettings input) => new()
    {
        FormatTag = CleanerSettings.CurrentFormatTag,
        TempMinAgeDays = Math.Clamp(input.TempMinAgeDays, 1, 90),
        WorkspaceMinSizeMB = Math.Clamp(input.WorkspaceMinSizeMB, 20, 5000),
        WorkspaceMinAgeDays = Math.Clamp(input.WorkspaceMinAgeDays, 3, 180),
        UiLanguage = Loc.NormalizeLanguage(input.UiLanguage),
        UiTheme = ThemeManager.NormalizeTheme(input.UiTheme),
        EnableTrayLowSpaceAlert = input.EnableTrayLowSpaceAlert,
        LowSpaceAlertThresholdGB = Math.Clamp(input.LowSpaceAlertThresholdGB, 5, 200),
        CumulativeFreedBytes = Math.Max(0, input.CumulativeFreedBytes),
        CumulativeRecycledBytes = Math.Max(0, input.CumulativeRecycledBytes),
        CustomCodexCacheRoot = (input.CustomCodexCacheRoot ?? "").Trim(),
        ExtraWorkspaceRoots = CleanPathList(input.ExtraWorkspaceRoots),
        ExtraProtectedSubtrees = CleanPathList(input.ExtraProtectedSubtrees),
        ExtraBackupDirs = CleanPathList(input.ExtraBackupDirs),
        WhitelistedPaths = CleanPathList(input.WhitelistedPaths)
    };

    private static string[] NormalizeToArray(IEnumerable<string> paths)
    {
        var list = new List<string>();
        foreach (var p in paths)
        {
            if (SafetyGuard.TryNormalizePath(p, out var norm))
                list.Add(norm);
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static SettingsSnapshot BuildSnapshot(
        CleanerSettings clean, string path, bool exists, DateTime mtime, long len,
        bool loadFailed, string? loadError)
    {
        var codexProt = new List<string>();
        var codexCont = new List<string>();
        if (!string.IsNullOrWhiteSpace(clean.CustomCodexCacheRoot) && SafetyGuard.TryNormalizePath(clean.CustomCodexCacheRoot, out var ccNorm))
        {
            codexCont.Add(ccNorm);
            foreach (var sub in new[] { "runtimes", "native-runtimes", "app-metadata", "plugin-staging", "command-staging" })
                codexProt.Add(ccNorm + "\\" + sub);
            foreach (var sub in new[] { "temp", "pip", "npm", "uv", "browser-cache", "desktop-logs" })
                codexCont.Add(ccNorm + "\\" + sub);
        }

        return new SettingsSnapshot
        {
            Data = clean,
            NormalizedWhitelist = NormalizeToArray(clean.WhitelistedPaths),
            NormalizedExtraProtected = NormalizeToArray(clean.ExtraProtectedSubtrees),
            NormalizedExtraWorkspaces = NormalizeToArray(clean.ExtraWorkspaceRoots),
            NormalizedCustomCodexProtected = codexProt.ToArray(),
            NormalizedCustomCodexContainers = codexCont.ToArray(),
            SourcePath = path,
            FileExisted = exists,
            FileLastWriteUtc = mtime,
            FileLength = len,
            LastStatCheckTickMs = Environment.TickCount64,
            LoadFailed = loadFailed,
            LoadError = loadError
        };
    }

    private static void AtomicPersistLocked(CleanerSettings clean, string path, bool allowOverwriteCorrupted = false)
    {
        if (!allowOverwriteCorrupted)
        {
            var cur = LoadFromDiskLocked(path);
            if (cur.LoadFailed)
            {
                throw new InvalidOperationException(
                    $"settings.json 读取失败或已损坏（{cur.LoadError}），已拒绝静默覆盖原配置文件。请先修复原文件或在设置中显式导入/重置配置。");
            }
        }

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(clean, new JsonSerializerOptions { WriteIndented = true });
        string tmpPath = path + $".tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    /// <summary>Returns an isolated clone so callers can never mutate shared state outside lock.</summary>
    public static CleanerSettings Load() => GetOrLoadSnapshot().Data.Clone();

    public static string[] GetNormalizedExtraProtectedSubtrees() => GetOrLoadSnapshot().NormalizedExtraProtected;
    public static string[] GetNormalizedExtraWorkspaceRoots() => GetOrLoadSnapshot().NormalizedExtraWorkspaces;
    public static string[] GetNormalizedCustomCodexProtected() => GetOrLoadSnapshot().NormalizedCustomCodexProtected;
    public static string[] GetNormalizedCustomCodexContainers() => GetOrLoadSnapshot().NormalizedCustomCodexContainers;

    public static void Save(CleanerSettings settings, bool allowOverwriteCorrupted = false)
    {
        lock (Sync)
        {
            WithCrossProcessLock(() =>
            {
                string path = SettingsPath;
                var clean = NormalizeSettings(settings);
                AtomicPersistLocked(clean, path, allowOverwriteCorrupted);
                var (ex, mt, ln) = ProbeFileStamp(path);
                _snapshot = BuildSnapshot(clean, path, ex, mt, ln, loadFailed: false, loadError: null);
                return 0;
            });
        }
    }

    /// <summary>
    /// Atomic read-modify-write under cross-process lock: reloads freshest disk settings before mutating
    /// so UI preference toggles (theme/language/totals) NEVER overwrite concurrent whitelist changes!
    /// </summary>
    public static bool TryUpdateAndSave(Action<CleanerSettings> mutator, out string? error, bool allowOverwriteCorrupted = false)
    {
        error = null;
        try
        {
            lock (Sync)
            {
                return WithCrossProcessLock(() =>
                {
                    string path = SettingsPath;
                    var latest = LoadFromDiskLocked(path);
                    if (latest.LoadFailed && !allowOverwriteCorrupted)
                    {
                        _snapshot = latest;
                        return false;
                    }
                    var next = latest.Data.Clone();
                    mutator(next);
                    var clean = NormalizeSettings(next);
                    AtomicPersistLocked(clean, path, allowOverwriteCorrupted);
                    var (ex, mt, ln) = ProbeFileStamp(path);
                    _snapshot = BuildSnapshot(clean, path, ex, mt, ln, loadFailed: false, loadError: null);
                    return true;
                });
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Backs up a corrupted settings.json before explicitly resetting to clean defaults.</summary>
    public static bool TryBackupAndResetCorruptedSettings(out string backupPath, out string? error)
    {
        backupPath = "";
        error = null;
        string localBak = "";
        try
        {
            bool ok;
            lock (Sync)
            {
                ok = WithCrossProcessLock(() =>
                {
                    string path = SettingsPath;
                    if (File.Exists(path))
                    {
                        string bak = path + $".corrupt.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                        File.Copy(path, bak, overwrite: true);
                        localBak = bak;
                    }
                    var clean = NormalizeSettings(new CleanerSettings());
                    AtomicPersistLocked(clean, path, allowOverwriteCorrupted: true);
                    var (ex, mt, ln) = ProbeFileStamp(path);
                    _snapshot = BuildSnapshot(clean, path, ex, mt, ln, loadFailed: false, loadError: null);
                    return true;
                });
            }
            backupPath = localBak;
            return ok;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Monotonically records newly freed / recycled bytes in settings.json so cumulative counters
    /// never regress when audit logs rotate past 40 files.
    /// </summary>
    public static void RecordCumulativeTotals(long newlyFreedBytes, long newlyRecycledBytes)
    {
        if (newlyFreedBytes <= 0 && newlyRecycledBytes <= 0) return;
        TryUpdateAndSave(s =>
        {
            s.CumulativeFreedBytes = Math.Max(0, s.CumulativeFreedBytes) + Math.Max(0, newlyFreedBytes);
            s.CumulativeRecycledBytes = Math.Max(0, s.CumulativeRecycledBytes) + Math.Max(0, newlyRecycledBytes);
        }, out _);
    }

    /// <summary>
    /// Returns monotonic cumulative totals, seeding from existing audit logs if settings.json
    /// predates v3.4.1 cumulative tracking.
    /// </summary>
    public static (long CumulativeFreedBytes, long CumulativeRecycledBytes) GetCumulativeTotals()
    {
        var snap = GetOrLoadSnapshot();
        long freed = snap.Data.CumulativeFreedBytes;
        long recycled = snap.Data.CumulativeRecycledBytes;
        if (freed > 0 || recycled > 0 || snap.LoadFailed)
            return (freed, recycled);

        // One-time bootstrap from historical audit logs without ever regressing later
        var audits = SafetyGuard.LoadHistoryAudits();
        long histFreed = audits.Sum(a => a.TotalFreedBytes);
        long histRecycled = audits.Sum(a => a.TotalRecycledBytes);
        if (histFreed > 0 || histRecycled > 0)
        {
            TryUpdateAndSave(s =>
            {
                if (s.CumulativeFreedBytes == 0 && s.CumulativeRecycledBytes == 0)
                {
                    s.CumulativeFreedBytes = histFreed;
                    s.CumulativeRecycledBytes = histRecycled;
                }
            }, out _);
            return (histFreed, histRecycled);
        }
        return (0, 0);
    }

    public static bool IsWhitelisted(string path, bool protectAncestors = true)
    {
        if (!SafetyGuard.TryNormalizePath(path, out var key)) return false;
        return IsWhitelistedNormalized(key, protectAncestors);
    }

    /// <summary>Lock-free O(W) check against pre-normalized immutable snapshot (auto-refreshes if disk stamp changed).</summary>
    public static bool IsWhitelistedNormalized(string normalizedKey, bool protectAncestors = true)
    {
        if (string.IsNullOrEmpty(normalizedKey)) return false;
        var normList = GetOrLoadSnapshot().NormalizedWhitelist;
        for (int i = 0; i < normList.Length; i++)
        {
            var wk = normList[i];
            if (normalizedKey.Equals(wk, StringComparison.OrdinalIgnoreCase) ||
                normalizedKey.StartsWith(wk + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (protectAncestors && wk.StartsWith(normalizedKey + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool AddWhitelist(string path)
    {
        if (!SafetyGuard.TryNormalizePath(path, out var norm)) return false;
        bool added = false;
        bool ok = TryUpdateAndSave(next =>
        {
            if (next.WhitelistedPaths.Any(w => SafetyGuard.TryNormalizePath(w, out var wn) && wn.Equals(norm, StringComparison.OrdinalIgnoreCase)))
                return;
            next.WhitelistedPaths.Add(path.Trim());
            added = true;
        }, out _);
        return ok && added;
    }

    public static bool RemoveWhitelist(string path)
    {
        if (!SafetyGuard.TryNormalizePath(path, out var norm)) return false;
        bool removedAny = false;
        bool ok = TryUpdateAndSave(next =>
        {
            int removed = next.WhitelistedPaths.RemoveAll(w =>
                SafetyGuard.TryNormalizePath(w, out var wn) && wn.Equals(norm, StringComparison.OrdinalIgnoreCase));
            removedAny = removed > 0;
        }, out _);
        return ok && removedAny;
    }

    /// <summary>Exports current validated settings snapshot to a standalone JSON backup file.</summary>
    public static void ExportToFile(string filePath)
    {
        var snap = Load();
        snap.FormatTag = CleanerSettings.CurrentFormatTag;
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
    }

    /// <summary>
    /// Transactional, fail-closed settings import: validates JSON schema identity (rejecting scan reports,
    /// audit logs, and unrelated JSON), numeric bounds, and every custom root path BEFORE committing.
    /// </summary>
    public static bool TryImportFromFile(string filePath, out string message, bool commit = true)
    {
        bool en = Loc.IsEnglish;
        message = "";
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                message = en ? "Selected backup file does not exist." : "所选配置备份文件不存在。";
                return false;
            }
            var fi = new FileInfo(filePath);
            if (fi.Length <= 0 || fi.Length > 2 * 1024 * 1024)
            {
                message = en ? "Backup file is empty or exceeds the 2 MB safety limit." : "配置文件为空或超过 2 MB 安全上限，已拒绝导入。";
                return false;
            }

            string raw = File.ReadAllText(filePath, Encoding.UTF8);

            // Strict top-level schema validation BEFORE deserializing into CleanerSettings
            // Prevents accidentally importing a dry-run scan report or audit log and wiping user protections!
            using (var doc = JsonDocument.Parse(raw))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    message = en ? "Backup JSON root must be an object." : "配置备份根结构必须是 JSON 对象。";
                    return false;
                }

                int recognizedCount = 0;
                int unknownCount = 0;
                bool hasValidFormatTag = false;
                bool hasPolicyOrProtectionKey = false;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (ForbiddenReportKeys.Contains(prop.Name))
                    {
                        message = en
                            ? $"Selected file looks like a scan report or audit log (found \"{prop.Name}\"), NOT a settings backup. Import blocked to protect your whitelist."
                            : $"所选文件疑似扫描体检报告或审计日志（包含字段 \"{prop.Name}\"），而非配置备份！已拦截导入以防清空您的自定义白名单与保护目录。";
                        return false;
                    }
                    if (RecognizedSettingsKeys.Contains(prop.Name))
                    {
                        recognizedCount++;
                        if (prop.Name.Equals(nameof(CleanerSettings.FormatTag), StringComparison.OrdinalIgnoreCase))
                        {
                            if (prop.Value.ValueKind == JsonValueKind.String &&
                                CleanerSettings.CurrentFormatTag.Equals(prop.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                            {
                                hasValidFormatTag = true;
                            }
                            else
                            {
                                message = en ? "Unsupported settings FormatTag." : "配置备份 FormatTag 不受支持，已拒绝导入。";
                                return false;
                            }
                        }
                        else if (prop.Name.Equals(nameof(CleanerSettings.TempMinAgeDays), StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals(nameof(CleanerSettings.WorkspaceMinSizeMB), StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals(nameof(CleanerSettings.WorkspaceMinAgeDays), StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals(nameof(CleanerSettings.WhitelistedPaths), StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals(nameof(CleanerSettings.ExtraWorkspaceRoots), StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals(nameof(CleanerSettings.ExtraProtectedSubtrees), StringComparison.OrdinalIgnoreCase) ||
                                 prop.Name.Equals(nameof(CleanerSettings.CustomCodexCacheRoot), StringComparison.OrdinalIgnoreCase))
                        {
                            hasPolicyOrProtectionKey = true;
                        }
                    }
                    else
                    {
                        unknownCount++;
                    }
                }

                if (!hasValidFormatTag && (!hasPolicyOrProtectionKey || recognizedCount < 2 || unknownCount > 0))
                {
                    message = en
                        ? "JSON file is not a valid AI Cleaner settings backup (missing recognized settings fields or contains unrecognized keys)."
                        : "所选 JSON 文件不是有效的 AI 清理助手配置备份（缺少核心设置字段或包含未知字段），已拦截导入以防误清空保护配置。";
                    return false;
                }
            }

            var parsed = JsonSerializer.Deserialize<CleanerSettings>(raw);
            if (parsed == null)
            {
                message = en ? "Invalid JSON settings structure." : "配置文件 JSON 结构无效。";
                return false;
            }

            // Strictly validate numeric ranges instead of silently coercing hostile values
            if (parsed.TempMinAgeDays < 1 || parsed.TempMinAgeDays > 90 ||
                parsed.WorkspaceMinSizeMB < 20 || parsed.WorkspaceMinSizeMB > 5000 ||
                parsed.WorkspaceMinAgeDays < 3 || parsed.WorkspaceMinAgeDays > 180 ||
                parsed.LowSpaceAlertThresholdGB < 5 || parsed.LowSpaceAlertThresholdGB > 200)
            {
                message = en
                    ? "Numeric thresholds in backup file are outside permitted safety ranges."
                    : "配置文件中的清理天数或体积阈值超出允许的安全范围，已拒绝导入。";
                return false;
            }

            string cacheRoot = (parsed.CustomCodexCacheRoot ?? "").Trim();
            if (!string.IsNullOrEmpty(cacheRoot) && !SafetyGuard.ValidateCustomRootPath(cacheRoot, out var cacheErr))
            {
                message = en
                    ? $"Rejected CustomCodexCacheRoot ({cacheRoot}): {cacheErr}"
                    : $"自定义 Codex 缓存根目录「{cacheRoot}」未通过安全校验：{cacheErr}";
                return false;
            }

            foreach (var ws in CleanPathList(parsed.ExtraWorkspaceRoots))
            {
                if (!SafetyGuard.ValidateCustomRootPath(ws, out var wsErr))
                {
                    message = en
                        ? $"Rejected ExtraWorkspaceRoot ({ws}): {wsErr}"
                        : $"工作区目录「{ws}」未通过安全校验：{wsErr}";
                    return false;
                }
            }

            foreach (var bd in CleanPathList(parsed.ExtraBackupDirs))
            {
                if (!SafetyGuard.ValidateCustomRootPath(bd, out var bdErr))
                {
                    message = en
                        ? $"Rejected ExtraBackupDir ({bd}): {bdErr}"
                        : $"自定义备份目录「{bd}」未通过安全校验：{bdErr}";
                    return false;
                }
            }

            // Validate whitelist & extra protected entries are syntactically valid local paths
            foreach (var p in CleanPathList(parsed.ExtraProtectedSubtrees).Concat(CleanPathList(parsed.WhitelistedPaths)))
            {
                if (!SafetyGuard.TryNormalizePath(p, out _))
                {
                    message = en
                        ? $"Rejected invalid path entry in protection/whitelist list: {p}"
                        : $"保护目录或白名单中包含非法路径项「{p}」，已拒绝导入。";
                    return false;
                }
            }

            if (commit)
                Save(parsed, allowOverwriteCorrupted: true);

            int wlCount = CleanPathList(parsed.WhitelistedPaths).Count;
            int wsCount = CleanPathList(parsed.ExtraWorkspaceRoots).Count;
            int protCount = CleanPathList(parsed.ExtraProtectedSubtrees).Count;
            message = en
                ? $"Imported settings successfully ({wsCount} workspaces, {protCount} redline dirs, {wlCount} whitelist items)."
                : $"配置导入成功（{wsCount} 个工作区、{protCount} 个硬保护目录、{wlCount} 项白名单）。";
            return true;
        }
        catch (Exception ex)
        {
            message = en ? $"Failed to parse backup JSON: {ex.Message}" : $"解析配置备份失败：{ex.Message}";
            return false;
        }
    }
}
