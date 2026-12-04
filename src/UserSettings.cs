using System.IO;
using System.Text;
using System.Text.Json;

namespace AICleaner;

public sealed class CleanerSettings
{
    public int TempMinAgeDays { get; set; } = 3;
    public int WorkspaceMinSizeMB { get; set; } = 200;
    public int WorkspaceMinAgeDays { get; set; } = 7;
    public string UiLanguage { get; set; } = "zh-CN";
    public string UiTheme { get; set; } = "light";
    public bool EnableTrayLowSpaceAlert { get; set; } = false;
    public int LowSpaceAlertThresholdGB { get; set; } = 30;
    public string CustomCodexCacheRoot { get; set; } = "";
    public List<string> ExtraWorkspaceRoots { get; set; } = new();
    public List<string> ExtraProtectedSubtrees { get; set; } = new();
    public List<string> ExtraBackupDirs { get; set; } = new();
    public List<string> WhitelistedPaths { get; set; } = new();

    public CleanerSettings Clone() => new()
    {
        TempMinAgeDays = TempMinAgeDays,
        WorkspaceMinSizeMB = WorkspaceMinSizeMB,
        WorkspaceMinAgeDays = WorkspaceMinAgeDays,
        UiLanguage = UiLanguage,
        UiTheme = UiTheme,
        EnableTrayLowSpaceAlert = EnableTrayLowSpaceAlert,
        LowSpaceAlertThresholdGB = LowSpaceAlertThresholdGB,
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
    }

    public static readonly string SettingsPath = Path.Combine(SafetyGuard.AppDataBase, "settings.json");
    private static readonly object Sync = new();
    private static volatile SettingsSnapshot? _snapshot;

    private static SettingsSnapshot GetOrLoadSnapshot()
    {
        var snap = _snapshot;
        if (snap != null) return snap;

        lock (Sync)
        {
            if (_snapshot != null) return _snapshot;
            CleanerSettings loaded = new();
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var text = File.ReadAllText(SettingsPath, Encoding.UTF8);
                    var parsed = JsonSerializer.Deserialize<CleanerSettings>(text);
                    if (parsed != null)
                        loaded = NormalizeSettings(parsed);
                }
            }
            catch { }

            _snapshot = BuildSnapshot(loaded);
            return _snapshot;
        }
    }

    private static List<string> CleanPathList(List<string>? raw) =>
        (raw ?? new List<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static CleanerSettings NormalizeSettings(CleanerSettings input) => new()
    {
        TempMinAgeDays = Math.Clamp(input.TempMinAgeDays, 1, 90),
        WorkspaceMinSizeMB = Math.Clamp(input.WorkspaceMinSizeMB, 20, 5000),
        WorkspaceMinAgeDays = Math.Clamp(input.WorkspaceMinAgeDays, 3, 180),
        UiLanguage = Loc.NormalizeLanguage(input.UiLanguage),
        UiTheme = ThemeManager.NormalizeTheme(input.UiTheme),
        EnableTrayLowSpaceAlert = input.EnableTrayLowSpaceAlert,
        LowSpaceAlertThresholdGB = Math.Clamp(input.LowSpaceAlertThresholdGB, 5, 200),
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

    private static SettingsSnapshot BuildSnapshot(CleanerSettings clean) => new()
    {
        Data = clean,
        NormalizedWhitelist = NormalizeToArray(clean.WhitelistedPaths),
        NormalizedExtraProtected = NormalizeToArray(clean.ExtraProtectedSubtrees),
        NormalizedExtraWorkspaces = NormalizeToArray(clean.ExtraWorkspaceRoots)
    };

    private static void AtomicPersistLocked(CleanerSettings clean)
    {
        Directory.CreateDirectory(SafetyGuard.AppDataBase);
        var json = JsonSerializer.Serialize(clean, new JsonSerializerOptions { WriteIndented = true });
        string tmpPath = SettingsPath + $".tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, SettingsPath, overwrite: true);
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

    public static void Save(CleanerSettings settings)
    {
        lock (Sync)
        {
            var clean = NormalizeSettings(settings);
            AtomicPersistLocked(clean);
            _snapshot = BuildSnapshot(clean);
        }
    }

    public static bool IsWhitelisted(string path, bool protectAncestors = true)
    {
        if (!SafetyGuard.TryNormalizePath(path, out var key)) return false;
        return IsWhitelistedNormalized(key, protectAncestors);
    }

    /// <summary>Lock-free O(W) check against pre-normalized immutable snapshot.</summary>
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
        lock (Sync)
        {
            var snap = GetOrLoadSnapshot();
            if (snap.NormalizedWhitelist.Any(wk => wk.Equals(norm, StringComparison.OrdinalIgnoreCase)))
                return false;

            var next = snap.Data.Clone();
            next.WhitelistedPaths.Add(path.Trim());
            var clean = NormalizeSettings(next);
            AtomicPersistLocked(clean);
            _snapshot = BuildSnapshot(clean);
            return true;
        }
    }

    public static bool RemoveWhitelist(string path)
    {
        if (!SafetyGuard.TryNormalizePath(path, out var norm)) return false;
        lock (Sync)
        {
            var snap = GetOrLoadSnapshot();
            var next = snap.Data.Clone();
            int removed = next.WhitelistedPaths.RemoveAll(w =>
                SafetyGuard.TryNormalizePath(w, out var wn) && wn.Equals(norm, StringComparison.OrdinalIgnoreCase));
            if (removed <= 0) return false;

            var clean = NormalizeSettings(next);
            AtomicPersistLocked(clean);
            _snapshot = BuildSnapshot(clean);
            return true;
        }
    }

    /// <summary>Exports current validated settings snapshot to a standalone JSON backup file.</summary>
    public static void ExportToFile(string filePath)
    {
        var snap = Load();
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
    }

    /// <summary>
    /// Transactional, fail-closed settings import: validates bounds and every custom root path BEFORE committing.
    /// Rejects malformed files, out-of-range thresholds, or any unsafe/redline/UNC custom root without silent coercion.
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
                Save(parsed);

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
