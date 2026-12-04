using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AICleaner;

public sealed class DirStats
{
    public long TotalBytes;
    public long FileCount;
    public long DirCount;
    public long JunctionCount;
    public int AccessDeniedCount;
    public int IoErrorCount;
    public int ProtectedDescendantCount;
    public string? FirstProtectedDescendant;
    public DateTime NewestWriteUtc = DateTime.MinValue;
    public bool RootIsJunction;
}

public sealed class SweepStats
{
    public long EligibleFiles;
    public long EligibleBytes;
    public long DeletedFiles;
    public long DeletedBytes;
    public long PrunedEmptyDirs;
    public long SkippedLocked;
    public long SkippedRecent;
    public long SkippedJunctions;
    public long SkippedProtected;
    public int AccessDeniedCount;
    public int IoErrorCount;
    public bool AbortedByCallback;
    public DateTime NewestEligibleUtc = DateTime.MinValue;
    public List<string> Errors = new();
}

public static class SafetyGuard
{
    public const int HardActiveFloorHours = 72;
    public static readonly string AppDataBase = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AICleaner");
    public static readonly string LogsDir = Path.Combine(AppDataBase, "logs");
    public static readonly string ReportsDir = Path.Combine(AppDataBase, "reports");

    private static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string LocalApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static readonly string ProgramDataDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static readonly string SystemDriveRoot = Path.GetPathRoot(Environment.SystemDirectory) is { Length: >= 2 } sr
        ? (sr.EndsWith('\\') ? sr : sr + "\\")
        : @"C:\";

    public static readonly HashSet<string> AllowedDownloadsInstallerExts = new(StringComparer.OrdinalIgnoreCase)
        { ".msi", ".msix", ".msixbundle", ".appx", ".exe", ".iso" };

    public static readonly HashSet<string> HighConfidenceInstallerExts = new(StringComparer.OrdinalIgnoreCase)
        { ".msi", ".msix", ".msixbundle", ".appx" };

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    /// <summary>Resolves the real user Downloads folder via Win32 KnownFolder API (supports redirected D:/E:/F: Downloads).</summary>
    public static string GetDownloadsFolderPath()
    {
        try
        {
            var downloadsGuid = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref downloadsGuid, 0, IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    var p = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                        return p;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ptr);
                }
            }
        }
        catch { }
        return Path.Combine(UserHome, "Downloads");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATA
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATA lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr hFindFile);

    /// <summary>
    /// O(1) Win32 metadata probe for hidden/system/kernel-locked files (hiberfil.sys, pagefile.sys, swapfile.sys).
    /// Accurately distinguishes "ok" vs "missing" vs "access_denied" without falsely returning 0 B for restricted files.
    /// </summary>
    public static string TryQueryHiddenSystemFileSize(string filePath, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(filePath)) return "missing";
        IntPtr h = FindFirstFileW(filePath, out var data);
        if (h != new IntPtr(-1))
        {
            FindClose(h);
            bytes = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
            return "ok";
        }
        int err = Marshal.GetLastWin32Error();
        if (err == 5) return "access_denied"; // ERROR_ACCESS_DENIED
        if (err == 2 || err == 3) return "missing"; // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND
        return "unknown";
    }

    /// <summary>
    /// Strictly verifies marker-gated regenerable build outputs inside validated ExtraWorkspaceRoots.
    /// Deliberately EXCLUDES 'bin' (may hold manual deliverables/configs); requires project marker file in parent dir
    /// and for .NET 'obj' requires project.assets.json proof of MSBuild origin.
    /// </summary>
    public static bool IsAuthorizedMarkerGatedBuildArtifact(string dirPath, out string stackLabel)
    {
        stackLabel = "";
        if (!TryNormalizePath(dirPath, out var key)) return false;
        if (!Directory.Exists(dirPath) || HasReparsePointInChain(dirPath)) return false;
        if (IsProtectedForDelete(dirPath, includeUserWhitelist: true)) return false;

        // Must reside strictly beneath a user-configured, validated ExtraWorkspaceRoot
        bool underAuthWs = false;
        foreach (var rawWs in SettingsStore.Load().ExtraWorkspaceRoots)
        {
            if (ValidateCustomRootPath(rawWs, out _) && TryNormalizePath(rawWs, out var wsNorm) &&
                key.StartsWith(wsNorm + "\\", StringComparison.OrdinalIgnoreCase))
            {
                underAuthWs = true;
                break;
            }
        }
        if (!underAuthWs) return false;

        string leaf = Path.GetFileName(key);
        string? parent = Path.GetDirectoryName(dirPath);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent)) return false;

        if (leaf.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals(".next", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals(".nuxt", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(parent, "package.json")))
            {
                stackLabel = "Node.js";
                return true;
            }
            return false;
        }

        if (leaf.Equals("target", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(parent, "Cargo.toml")))
            {
                stackLabel = "Rust";
                return true;
            }
            return false;
        }

        if (leaf.Equals("obj", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                bool hasCsproj = Directory.EnumerateFiles(parent, "*.csproj").Any() ||
                                 Directory.EnumerateFiles(parent, "*.fsproj").Any() ||
                                 Directory.EnumerateFiles(parent, "*.vbproj").Any();
                if (hasCsproj && File.Exists(Path.Combine(dirPath, "project.assets.json")))
                {
                    stackLabel = ".NET MSBuild";
                    return true;
                }
            }
            catch { }
            return false;
        }

        return false;
    }

    // Hardcoded built-in Red-Zone subtrees across all 7 zones (100% portable standard paths).
    // Neither these paths, nor their children, nor their parent ancestors may EVER be deleted/recycled.
    private static readonly string[] ProtectedSubtrees = BuildProtectedSubtrees();

    // Auto-discovered NTFS junction targets under %USERPROFILE%\.codex (e.g. .tmp -> plugin-staging, tmp -> command-staging).
    // Stored separately from static ProtectedSubtrees so:
    //   1) IsProtectedForDelete ALWAYS protects these targets, their children, AND their parent ancestors from deletion;
    //   2) IsProtectedForTraversal ALWAYS blocks entering these targets or their children;
    //   3) ValidateCustomRootPath rejects using a junction target (or its child) as a root, while ALLOWING its parent folder
    //      (e.g. CustomCodexCacheRoot) to be enumerated as a custom cache root!
    private static readonly string[] AutoDiscoveredJunctionTargets = BuildAutoDiscoveredJunctionTargets();
    internal static string[]? TestExtraAutoJunctionTargets;
    internal static Func<ZoneId, ZoneProcessInfo?>? TestProcessOverride;

    // Container roots that themselves can NEVER be deleted as a whole (only eligible interior items may be swept).
    private static readonly HashSet<string> ProtectedContainerSelf = BuildProtectedContainerSelf();
    private static readonly string[] ProtectedContainerSelfList = ProtectedContainerSelf.ToArray();

    // Shared scratch directory allowlist enforced independently by BOTH scanner and executor for RecycleBatchDirectories.
    public static readonly HashSet<string> AllowedBatchScratchNames = new(StringComparer.OrdinalIgnoreCase)
        { "_tmp", "__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache", ".parcel-cache", ".turbo" };

    // Electron offline browser cache relative suffixes authorized for OfflineSweepFilesKeepSkeleton.
    public static readonly string[] AuthorizedOfflineCacheSuffixes =
    {
        "cache", "cacheddata", "code cache", "gpucache", "grshadercache", "shadercache",
        "dawngraphitecache", "dawnwebgpucache", "blob_storage",
        @"service worker\cachestorage", @"crashpad\reports", @"crashpad\pending"
    };

    private static readonly string[] SystemDangerousRoots = BuildSystemDangerousRoots();

    private static string[] BuildSystemDangerousRoots()
    {
        var raw = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            @"C:\Program Files\WindowsApps"
        };
        return raw.Select(NormalizePath).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] BuildProtectedSubtrees()
    {
        var raw = new[]
        {
            // === Antigravity Red-Zone ===
            Path.Combine(LocalApp, @"Programs\antigravity"),
            Path.Combine(UserHome, @".gemini\config"),
            Path.Combine(UserHome, @".gemini\.env"),
            Path.Combine(UserHome, @".gemini\settings.json"),
            Path.Combine(UserHome, @".gemini\bin"),
            Path.Combine(UserHome, @".gemini\antigravity\conversations"),
            Path.Combine(UserHome, @".gemini\antigravity\scratch"),
            Path.Combine(UserHome, @".gemini\antigravity\builtin"),
            Path.Combine(UserHome, @".gemini\antigravity\lib"),
            Path.Combine(UserHome, @".gemini\antigravity\mcp"),
            Path.Combine(UserHome, @".gemini\antigravity\plugin_data"),
            Path.Combine(UserHome, @".gemini\antigravity\bin"),
            Path.Combine(UserHome, @".gemini\antigravity\daemon"),
            Path.Combine(UserHome, @".gemini\antigravity\sidecar_data"),
            Path.Combine(UserHome, @".gemini\antigravity\annotations"),
            Path.Combine(UserHome, @".gemini\antigravity\chapter_titles"),
            Path.Combine(UserHome, @".gemini\antigravity\presence"),
            Path.Combine(UserHome, @".gemini\antigravity\conversation_summaries.db"),
            Path.Combine(UserHome, @".gemini\antigravity\conversation_summaries.db-shm"),
            Path.Combine(UserHome, @".gemini\antigravity\conversation_summaries.db-wal"),
            Path.Combine(UserHome, @".gemini\antigravity\agyhub_summaries_proto.pb"),
            Path.Combine(UserHome, @".gemini\antigravity\antigravity_state.pbtxt"),
            Path.Combine(UserHome, @".gemini\antigravity\installation_id"),
            Path.Combine(Roaming, @"Antigravity\Network"),
            Path.Combine(Roaming, @"Antigravity\Local Storage"),
            Path.Combine(Roaming, @"Antigravity\Session Storage"),
            Path.Combine(Roaming, @"Antigravity\Preferences"),
            Path.Combine(Roaming, @"Antigravity\Local State"),
            Path.Combine(Roaming, @"Antigravity\app_storage.json"),
            Path.Combine(Roaming, @"Antigravity\credential-user-scope"),
            Path.Combine(Roaming, @"Antigravity IDE\User"),
            Path.Combine(Roaming, @"Antigravity IDE\Network"),
            Path.Combine(Roaming, @"Antigravity IDE\Local Storage"),
            Path.Combine(Roaming, @"Antigravity IDE\Session Storage"),
            Path.Combine(Roaming, @"Antigravity IDE\Backups"),
            Path.Combine(Roaming, @"Antigravity IDE\Preferences"),

            // === GPT / Codex Red-Zone ===
            Path.Combine(UserHome, @".codex"),
            Path.Combine(LocalApp, @"OpenAI"),
            Path.Combine(UserHome, @".cache\codex-runtimes"),

            // === DeepSeek Harness Red-Zone ===
            Path.Combine(LocalApp, @"Programs\DeepSeek Harness"),
            Path.Combine(LocalApp, @"dsh-computer-use-win"),
            Path.Combine(UserHome, @".dsh\profiles"),
            Path.Combine(UserHome, @".dsh\dsh-runtimes"),
            Path.Combine(UserHome, @".dsh\bin"),
            Path.Combine(UserHome, @".dsh\sessions"),
            Path.Combine(UserHome, @".dsh\skills"),
            Path.Combine(UserHome, @".dsh\storages"),
            Path.Combine(UserHome, @".dsh\llm-deepseek"),
            Path.Combine(UserHome, @".dsh\redteam"),
            Path.Combine(UserHome, @".dsh\.agent-presets"),
            Path.Combine(UserHome, @".dsh\whale-audio"),
            Path.Combine(UserHome, @".dsh\whale-bubble-imgs"),
            Path.Combine(UserHome, @".dsh\whale-roles"),
            Path.Combine(UserHome, @".dsh\.credentials.yaml"),
            Path.Combine(UserHome, @".dsh\.env"),
            Path.Combine(UserHome, @".dsh\cordis.patch.yml"),
            Path.Combine(UserHome, @".dsh\prompt-inject.md"),
            Path.Combine(UserHome, @".dsh\agency-expert-personas.json"),
            Path.Combine(UserHome, @".dsh\agency-subagent-ids.json"),
            Path.Combine(UserHome, @".dsh\agency-subagents.json"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\Network"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\Local Storage"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\Session Storage"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\WebStorage"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\Preferences"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\Local State"),

            // === Claude Code Red-Zone (v3.0 strict read-only diagnostic mode: protects file-history, shell-snapshots, projects & credentials!) ===
            Path.Combine(UserHome, @".claude"),
            Path.Combine(UserHome, @".claude.json"),

            // === AI Toolchains & Local Model Read-Only Red-Zone (hardlinks, pinned browsers, resumable weights) ===
            Path.Combine(LocalApp, @"pnpm\store"),
            Path.Combine(LocalApp, @"ms-playwright"),
            Path.Combine(UserHome, @".cache\puppeteer"),
            Path.Combine(UserHome, @".cache\huggingface"),
            Path.Combine(UserHome, @".cache\modelscope"),
            Path.Combine(UserHome, @".ollama"),
            Path.Combine(UserHome, @".cache\lm-studio"),

            // === AI IDEs Red-Zone (Cursor / Windsurf / Trae: User settings, auth, extensions, CachedExtensionVSIXs) ===
            Path.Combine(UserHome, @".cursor"),
            Path.Combine(Roaming, @"Cursor\User"),
            Path.Combine(Roaming, @"Cursor\Network"),
            Path.Combine(Roaming, @"Cursor\Local Storage"),
            Path.Combine(Roaming, @"Cursor\Session Storage"),
            Path.Combine(Roaming, @"Cursor\IndexedDB"),
            Path.Combine(Roaming, @"Cursor\CachedExtensionVSIXs"),
            Path.Combine(Roaming, @"Cursor\Preferences"),
            Path.Combine(Roaming, @"Cursor\Local State"),
            Path.Combine(UserHome, @".codeium"),
            Path.Combine(Roaming, @"Windsurf\User"),
            Path.Combine(Roaming, @"Windsurf\Network"),
            Path.Combine(Roaming, @"Windsurf\Local Storage"),
            Path.Combine(Roaming, @"Windsurf\Session Storage"),
            Path.Combine(Roaming, @"Windsurf\IndexedDB"),
            Path.Combine(Roaming, @"Windsurf\CachedExtensionVSIXs"),
            Path.Combine(Roaming, @"Windsurf\Preferences"),
            Path.Combine(Roaming, @"Windsurf\Local State"),
            Path.Combine(UserHome, @".trae"),
            Path.Combine(Roaming, @"Trae\User"),
            Path.Combine(Roaming, @"Trae\Network"),
            Path.Combine(Roaming, @"Trae\Local Storage"),
            Path.Combine(Roaming, @"Trae\Session Storage"),
            Path.Combine(Roaming, @"Trae\IndexedDB"),
            Path.Combine(Roaming, @"Trae\CachedExtensionVSIXs"),
            Path.Combine(Roaming, @"Trae\Preferences"),
            Path.Combine(Roaming, @"Trae\Local State"),

            // === Local AI Ecosystem & Virtual Disks Read-Only Red-Zone ===
            Path.Combine(UserHome, @".continue"),
            Path.Combine(LocalApp, @"Docker\wsl"),
            Path.Combine(LocalApp, @"wsl"),

            // === Global User Personal & Credential Defense-in-Depth Redlines ===
            Path.Combine(UserHome, @".ssh"),
            Path.Combine(UserHome, @".gnupg"),
            Path.Combine(UserHome, @".aws"),
            Path.Combine(UserHome, @".kube"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };

        return raw.Select(NormalizePath).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] BuildAutoDiscoveredJunctionTargets()
    {
        var targets = new List<string>();
        try
        {
            string codexDir = Path.Combine(UserHome, ".codex");
            if (Directory.Exists(codexDir))
            {
                foreach (var sub in new DirectoryInfo(codexDir).EnumerateDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0 && !string.IsNullOrWhiteSpace(sub.LinkTarget))
                        targets.Add(sub.LinkTarget);
                }
            }
        }
        catch { }
        return targets.Select(NormalizePath).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> GetAllAutoDiscoveredJunctionTargets()
    {
        foreach (var t in AutoDiscoveredJunctionTargets) yield return t;
        var extra = TestExtraAutoJunctionTargets;
        if (extra != null)
        {
            foreach (var t in extra)
            {
                if (!string.IsNullOrEmpty(t)) yield return t;
            }
        }
    }

    private static HashSet<string> BuildProtectedContainerSelf()
    {
        var raw = new[]
        {
            UserHome,
            Roaming,
            LocalApp,
            Path.Combine(UserHome, ".gemini"),
            Path.Combine(UserHome, @".gemini\antigravity"),
            Path.Combine(UserHome, @".gemini\antigravity\brain"),
            Path.Combine(UserHome, @".gemini\antigravity\cache"),
            Path.Combine(UserHome, @".gemini\antigravity\crashes"),
            Path.Combine(UserHome, @".gemini\logs"),
            Path.Combine(Roaming, "Antigravity"),
            Path.Combine(Roaming, @"Antigravity\Partitions"),
            Path.Combine(Roaming, "Antigravity IDE"),
            Path.Combine(LocalApp, @"antigravity-updater"),
            Path.Combine(LocalApp, @"antigravity-updater\pending"),
            Path.Combine(LocalApp, @"uv\cache"),
            Path.Combine(LocalApp, @"pip\Cache"),
            Path.Combine(LocalApp, @"npm-cache"),
            Path.Combine(Roaming, @"npm-cache"),
            Path.Combine(UserHome, ".dsh"),
            Path.Combine(UserHome, @".dsh\cache"),
            Path.Combine(UserHome, @".dsh\attachments"),
            Path.Combine(UserHome, @".dsh\profile-backups"),
            Path.Combine(UserHome, @".dsh\skill-backups"),
            Path.Combine(Roaming, @"@deepseek-ai"),
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop"),
            Path.Combine(LocalApp, @"@deepseek-aidsh-desktop-updater"),
            Path.Combine(LocalApp, @"@deepseek-aidsh-desktop-updater\pending"),
            Path.Combine(Roaming, "Cursor"),
            Path.Combine(Roaming, "Windsurf"),
            Path.Combine(Roaming, "Trae"),
        };
        return new HashSet<string>(raw.Select(NormalizePath).Where(x => !string.IsNullOrEmpty(x)), StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryNormalizePath(string path, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.IndexOf('\0') >= 0) return false;
        try
        {
            string full = Path.GetFullPath(path.Trim());
            string cleaned = full.TrimEnd('\\', '/').ToLowerInvariant();
            if (cleaned.Length <= 3) return false; // Never accept drive root (e.g. "c:", "f:")
            normalized = cleaned;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string NormalizePath(string path) =>
        TryNormalizePath(path, out var norm) ? norm : "";

    private static bool IsHardSubtreeMatch(string key, bool protectAncestors, bool includeDynamicCustomRules = true)
    {
        if (TryNormalizePath(Path.Combine(LocalApp, @"Packages\OpenAI.Codex"), out var pkgPrefix) &&
            key.StartsWith(pkgPrefix, StringComparison.OrdinalIgnoreCase))
            return true;
        if (key.StartsWith(@"c:\program files\windowsapps\openai.codex", StringComparison.OrdinalIgnoreCase))
            return true;

        // Protect Electron Partition user auth/storage folders anywhere inside Antigravity / DSH Partitions
        if (key.Contains(@"\partitions\") && (
            key.EndsWith(@"\network") || key.Contains(@"\network\") ||
            key.EndsWith(@"\local storage") || key.Contains(@"\local storage\") ||
            key.EndsWith(@"\session storage") || key.Contains(@"\session storage\") ||
            key.EndsWith(@"\indexeddb") || key.Contains(@"\indexeddb\") ||
            key.EndsWith(@"\webstorage") || key.Contains(@"\webstorage\") ||
            key.EndsWith(@"\preferences")))
        {
            return true;
        }

        // Protect Electron Service Worker Database (only CacheStorage is safe to sweep offline)
        if (key.EndsWith(@"\service worker\database") || key.Contains(@"\service worker\database\"))
            return true;

        foreach (var p in ProtectedSubtrees)
        {
            if (key == p || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
            if (protectAncestors && p.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!includeDynamicCustomRules)
            return false;

        // Enforce auto-discovered .codex junction targets (exact, child, AND ancestor on delete!)
        foreach (var p in GetAllAutoDiscoveredJunctionTargets())
        {
            if (key == p || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
            if (protectAncestors && p.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Also enforce custom user-configured protected subtrees and CustomCodexCacheRoot runtime/staging subdirs
        var extraProtected = SettingsStore.GetNormalizedExtraProtectedSubtrees();
        for (int i = 0; i < extraProtected.Length; i++)
        {
            var p = extraProtected[i];
            if (key == p || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
            if (protectAncestors && p.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var codexProt = SettingsStore.GetNormalizedCustomCodexProtected();
        for (int i = 0; i < codexProt.Length; i++)
        {
            var p = codexProt[i];
            if (key == p || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
            if (protectAncestors && p.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsContainerSelfOrAncestor(string key)
    {
        if (ProtectedContainerSelf.Contains(key)) return true;
        for (int i = 0; i < ProtectedContainerSelfList.Length; i++)
        {
            if (ProtectedContainerSelfList[i].StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var extraWs = SettingsStore.GetNormalizedExtraWorkspaceRoots();
        for (int i = 0; i < extraWs.Length; i++)
        {
            var w = extraWs[i];
            if (key == w || w.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var codexCont = SettingsStore.GetNormalizedCustomCodexContainers();
        for (int i = 0; i < codexCont.Length; i++)
        {
            var c = codexCont[i];
            if (key == c || c.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Strict check for ANY delete/recycle action on the path itself (whole file or whole directory tree).
    /// Fail-closed: rejects invalid paths, ProtectedSubtrees (exact/child/ancestor),
    /// ProtectedContainerSelf (exact OR ancestor so deleting P never removes protected container C!), and user whitelist.
    /// </summary>
    public static bool IsProtectedForDelete(string candidatePath, bool includeUserWhitelist = true)
    {
        if (!TryNormalizePath(candidatePath, out var key)) return true;
        if (IsContainerSelfOrAncestor(key)) return true;
        if (IsHardSubtreeMatch(key, protectAncestors: true)) return true;
        if (includeUserWhitelist && SettingsStore.IsWhitelistedNormalized(key, protectAncestors: true))
            return true;
        return false;
    }

    /// <summary>
    /// Check whether sweeping/traversing INSIDE a subdirectory is forbidden (without deleting the directory itself).
    /// Allows entering an authorized ProtectedContainerSelf container so parent-entry and container-entry behave identically,
    /// while strictly forbidding entry into ProtectedSubtrees or user-whitelisted folders.
    /// </summary>
    public static bool IsProtectedForTraversal(string dirPath, bool includeUserWhitelist = true)
    {
        if (!TryNormalizePath(dirPath, out var key)) return true;
        if (IsHardSubtreeMatch(key, protectAncestors: false)) return true;
        if (includeUserWhitelist && SettingsStore.IsWhitelistedNormalized(key, protectAncestors: false))
            return true;
        return false;
    }

    public static bool IsProtectedPath(string candidatePath, bool includeUserWhitelist = true) =>
        IsProtectedForDelete(candidatePath, includeUserWhitelist);

    public static bool IsReparsePoint(FileSystemInfo info) =>
        (info.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>Fail-closed attribute query: returns false if missing or inaccessible.</summary>
    public static bool TryGetAttributes(string path, out FileAttributes attrs)
    {
        attrs = default;
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            attrs = File.GetAttributes(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Fail-closed ReparsePoint check: returns true if path IS a ReparsePoint OR its attributes cannot be verified.
    /// (Never conflates 'cannot verify' with 'confirmed regular file/dir'!)
    /// </summary>
    public static bool IsReparsePoint(string path)
    {
        if (!TryGetAttributes(path, out var attrs)) return true;
        return (attrs & FileAttributes.ReparsePoint) != 0;
    }

    /// <summary>
    /// Walks every ancestor directory from targetPath up to drive root (or stopAtNormalizedRoot)
    /// and returns true (unsafe) if ANY segment is a ReparsePoint or cannot be stat'd.
    /// </summary>
    public static bool HasReparsePointInChain(string targetPath, string? stopAtNormalizedRoot = null)
    {
        if (!TryNormalizePath(targetPath, out var norm)) return true;
        try
        {
            string? curr = Path.GetFullPath(targetPath.Trim()).TrimEnd('\\', '/');
            while (!string.IsNullOrEmpty(curr) && curr.Length > 3)
            {
                if (!TryGetAttributes(curr, out var attrs)) return true;
                if ((attrs & FileAttributes.ReparsePoint) != 0) return true;

                if (!string.IsNullOrEmpty(stopAtNormalizedRoot) &&
                    curr.Equals(stopAtNormalizedRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                curr = Path.GetDirectoryName(curr)?.TrimEnd('\\', '/');
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Validates any user-supplied custom root path (CustomCodexCacheRoot / ExtraWorkspaceRoots / ExtraBackupDirs)
    /// both at GUI save time and at scan/execution time. Fail-closed against drive roots, OS directories,
    /// user profile containers, hardcoded redline trees/ancestors, and NTFS reparse-point chains.
    /// </summary>
    public static bool ValidateCustomRootPath(string? rawPath, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "路径不能为空。";
            return false;
        }
        string trimmed = rawPath.Trim();
        if (!Path.IsPathFullyQualified(trimmed) || !TryNormalizePath(trimmed, out var key))
        {
            error = "必须是合法的绝对目录路径，且不能选择盘符根目录（如 C:\\）。";
            return false;
        }

        // Block Windows / Program Files / ProgramData roots and their ancestors/subtrees
        foreach (var sys in SystemDangerousRoots)
        {
            if (key == sys || key.StartsWith(sys + "\\", StringComparison.OrdinalIgnoreCase) ||
                sys.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase))
            {
                error = "禁止将系统目录或其父/子目录设为缓存或工作区根目录。";
                return false;
            }
        }

        // Block UserHome / AppData / LocalAppData / Roaming themselves or their ancestors
        foreach (var core in new[] { UserHome, LocalApp, Roaming })
        {
            if (TryNormalizePath(core, out var coreNorm) &&
                (key == coreNorm || coreNorm.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)))
            {
                error = "不能将用户主目录或 AppData 根目录设为缓存或工作区根目录，请选择更具体的子目录。";
                return false;
            }
        }

        // Block built-in engine redline subtrees (exact, child, or ancestor of .codex/.claude/.gemini/.dsh/.ssh/Documents/Desktop)
        if (IsHardSubtreeMatch(key, protectAncestors: true, includeDynamicCustomRules: false))
        {
            error = "目标路径与引擎硬保护红区（如 .codex / .claude / .gemini / .dsh / .ssh / Documents / Desktop）重叠或为其祖先目录，已拦截。";
            return false;
        }

        // Block setting an auto-discovered .codex junction target OR a user ExtraProtectedSubtree (or its child) as a root,
        // while ALLOWING a parent cache/workspace root that contains them (inner targets remain hard-protected on traversal & delete!).
        foreach (var p in GetAllAutoDiscoveredJunctionTargets())
        {
            if (key == p || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
            {
                error = "目标路径为 .codex 目录联接指向的受保护暂存区，禁止将其设为可清理根目录。";
                return false;
            }
        }
        var extraProtected = SettingsStore.GetNormalizedExtraProtectedSubtrees();
        for (int i = 0; i < extraProtected.Length; i++)
        {
            var p = extraProtected[i];
            if (key == p || key.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase))
            {
                error = "目标路径位于您配置的额外硬保护目录内，禁止将其设为可清理的工作区或缓存根目录。";
                return false;
            }
        }

        // If the directory already exists on disk, ensure no ancestor segment is a reparse point / NTFS junction
        if ((Directory.Exists(trimmed) || File.Exists(trimmed)) && HasReparsePointInChain(trimmed))
        {
            error = "目标路径或其祖先目录包含 NTFS 目录联接/符号链接，禁止配置为工作区或缓存根。";
            return false;
        }

        return true;
    }

    private static bool IsDirectChildOf(string key, string parentDir)
    {
        if (!TryNormalizePath(parentDir, out var pNorm)) return false;
        if (!key.StartsWith(pNorm + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        string rest = key[(pNorm.Length + 1)..];
        return rest.Length > 0 && !rest.Contains('\\');
    }

    private static bool MatchesAuthorizedOfflineUnder(string key, string baseDir, bool allowPartitions)
    {
        if (!TryNormalizePath(baseDir, out var bNorm)) return false;
        if (!key.StartsWith(bNorm + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        string rel = key[(bNorm.Length + 1)..];
        foreach (var sfx in AuthorizedOfflineCacheSuffixes)
        {
            if (rel.Equals(sfx, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        if (allowPartitions && rel.StartsWith(@"partitions\", StringComparison.OrdinalIgnoreCase))
        {
            string afterPart = rel[@"partitions\".Length..];
            int slash = afterPart.IndexOf('\\');
            if (slash > 0 && slash + 1 < afterPart.Length)
            {
                string subRel = afterPart[(slash + 1)..];
                foreach (var sfx in AuthorizedOfflineCacheSuffixes)
                {
                    if (subRel.Equals(sfx, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Unified engine-side execution authorization gate: re-validates (Zone, ActionType, Path) against
    /// compiled authorized targets and validated SettingsStore roots right before any physical mutation.
    /// </summary>
    public static bool IsAuthorizedExecutionTarget(CleanCandidate item, out string reason)
    {
        reason = "";
        var def = ZoneCatalog.Get(item.Zone);
        if (def.IsReadOnlyZone || item.IsReadOnlyDiagnostic || item.IsCautionAlert)
        {
            reason = "只读诊断或系统高危警戒项目，严禁执行任何删除操作";
            return false;
        }

        // RecycleBatchDirectories validates each individual BatchPaths entry independently
        if (item.ActionType == CleanActionType.RecycleBatchDirectories)
        {
            if (item.Zone != ZoneId.GptCodex)
            {
                reason = "仅 GPT / Codex 专区支持工作区临时目录批量回收";
                return false;
            }
            return true;
        }

        if (!TryNormalizePath(item.Path, out var key))
        {
            reason = "目标路径非法或为盘符根目录，已拦截";
            return false;
        }

        static bool EqualsAny(string k, params string[] paths)
        {
            foreach (var p in paths)
            {
                if (TryNormalizePath(p, out var n) && k == n) return true;
            }
            return false;
        }

        var settings = SettingsStore.Load();

        switch (item.Zone)
        {
            case ZoneId.ClaudeCode:
                reason = "Claude Code 专区为严格只读诊断模式，禁止执行删除";
                return false;

            case ZoneId.AiToolchains:
                if (item.ActionType == CleanActionType.SweepExpiredFiles &&
                    EqualsAny(key,
                        Path.Combine(LocalApp, @"uv\cache"),
                        Path.Combine(LocalApp, @"pip\Cache"),
                        Path.Combine(LocalApp, "npm-cache"),
                        Path.Combine(Roaming, "npm-cache"),
                        Path.Combine(LocalApp, @"NuGet\v3-cache"),
                        Path.Combine(LocalApp, @"NuGet\Cache"),
                        Path.Combine(LocalApp, "go-build")))
                {
                    return true;
                }
                reason = "AI 工具链专区仅授权清理 uv / pip / npm / NuGet HTTP / go-build 官方临时下载与编译缓存，其余路径（含 pnpm / Bun / Cargo / Gradle / NuGet packages / 模型库）一律拦截";
                return false;

            case ZoneId.Antigravity:
                if (item.ActionType == CleanActionType.RecycleExpiredChildren &&
                    EqualsAny(key, Path.Combine(LocalApp, @"antigravity-updater\pending")))
                    return true;

                if (item.ActionType == CleanActionType.SweepExpiredFiles &&
                    EqualsAny(key,
                        Path.Combine(UserHome, @".gemini\antigravity\cache"),
                        Path.Combine(UserHome, @".gemini\antigravity\crashes"),
                        Path.Combine(UserHome, @".gemini\logs"),
                        Path.Combine(Roaming, @"Antigravity\logs")))
                    return true;

                if (item.ActionType == CleanActionType.RecycleDirectoryOrFile)
                {
                    if (IsDirectChildOf(key, Path.Combine(UserHome, @".gemini\antigravity\brain")))
                        return true;
                    foreach (var bdir in settings.ExtraBackupDirs)
                    {
                        if (ValidateCustomRootPath(bdir, out _) && TryNormalizePath(bdir, out var bNorm) && key == bNorm)
                            return true;
                    }
                }

                if (item.ActionType == CleanActionType.OfflineSweepFilesKeepSkeleton &&
                    (MatchesAuthorizedOfflineUnder(key, Path.Combine(Roaming, "Antigravity"), allowPartitions: true) ||
                     MatchesAuthorizedOfflineUnder(key, Path.Combine(Roaming, "Antigravity IDE"), allowPartitions: false)))
                    return true;

                reason = "目标路径不在 Antigravity 专区授权清理清单内，已拦截";
                return false;

            case ZoneId.GptCodex:
                if (item.ActionType == CleanActionType.SweepExpiredFiles &&
                    !string.IsNullOrWhiteSpace(settings.CustomCodexCacheRoot) &&
                    ValidateCustomRootPath(settings.CustomCodexCacheRoot, out _) &&
                    EqualsAny(key,
                        Path.Combine(settings.CustomCodexCacheRoot, "temp"),
                        Path.Combine(settings.CustomCodexCacheRoot, "pip"),
                        Path.Combine(settings.CustomCodexCacheRoot, "npm"),
                        Path.Combine(settings.CustomCodexCacheRoot, "uv")))
                    return true;

                if (item.ActionType == CleanActionType.OfflineSweepFilesKeepSkeleton &&
                    !string.IsNullOrWhiteSpace(settings.CustomCodexCacheRoot) &&
                    ValidateCustomRootPath(settings.CustomCodexCacheRoot, out _) &&
                    EqualsAny(key,
                        Path.Combine(settings.CustomCodexCacheRoot, "browser-cache"),
                        Path.Combine(settings.CustomCodexCacheRoot, "desktop-logs")))
                    return true;

                if (item.ActionType == CleanActionType.RecycleDirectoryOrFile)
                {
                    foreach (var ws in settings.ExtraWorkspaceRoots)
                    {
                        if (ValidateCustomRootPath(ws, out _) && TryNormalizePath(ws, out var wNorm) &&
                            key.StartsWith(wNorm + "\\", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }

                reason = "目标路径不在 GPT / Codex 专区授权清理清单内，已拦截";
                return false;

            case ZoneId.DeepSeekHarness:
                if (item.ActionType == CleanActionType.RecycleExpiredChildren &&
                    EqualsAny(key,
                        Path.Combine(LocalApp, @"@deepseek-aidsh-desktop-updater\pending"),
                        Path.Combine(UserHome, @".dsh\attachments")))
                    return true;

                if (item.ActionType == CleanActionType.SweepExpiredFiles &&
                    EqualsAny(key,
                        Path.Combine(UserHome, @".dsh\cache"),
                        Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\logs")))
                    return true;

                if (item.ActionType == CleanActionType.RecycleDirectoryOrFile &&
                    IsDirectChildOf(key, Path.Combine(UserHome, @".dsh\profile-backups")))
                    return true;

                if (item.ActionType == CleanActionType.OfflineSweepFilesKeepSkeleton &&
                    MatchesAuthorizedOfflineUnder(key, Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop"), allowPartitions: true))
                    return true;

                reason = "目标路径不在 DeepSeek Harness 专区授权清理清单内，已拦截";
                return false;

            case ZoneId.AiIdes:
                if (item.ActionType == CleanActionType.OfflineSweepFilesKeepSkeleton &&
                    (MatchesAuthorizedOfflineUnder(key, Path.Combine(Roaming, "Cursor"), allowPartitions: false) ||
                     MatchesAuthorizedOfflineUnder(key, Path.Combine(Roaming, "Windsurf"), allowPartitions: false) ||
                     MatchesAuthorizedOfflineUnder(key, Path.Combine(Roaming, "Trae"), allowPartitions: false)))
                    return true;
                reason = "AI IDE 专区仅授权清理 Cursor / Windsurf / Trae 顶层离线 Electron 缓存，其余路径一律拦截";
                return false;

            case ZoneId.LocalAiEcosystem:
                reason = "本地 AI 生态与虚拟盘专区为严格只读诊断模式，禁止执行任何删除";
                return false;

            case ZoneId.SystemDrives:
                // STRICT: NEVER trust arbitrary %TEMP% environment variable redirects! Only hardcoded trusted user-space caches!
                if (item.ActionType == CleanActionType.SweepExpiredFiles &&
                    EqualsAny(key,
                        Path.Combine(LocalApp, "Temp"),
                        Path.Combine(LocalApp, "CrashDumps"),
                        Path.Combine(LocalApp, @"Microsoft\Windows\WER\ReportArchive"),
                        Path.Combine(LocalApp, @"Microsoft\Windows\WER\ReportQueue"),
                        Path.Combine(LocalApp, "D3DSCache"),
                        Path.Combine(LocalApp, @"NVIDIA\DXCache"),
                        Path.Combine(LocalApp, @"NVIDIA\GLCache"),
                        Path.Combine(LocalApp, @"NVIDIA Corporation\NV_Cache"),
                        Path.Combine(LocalApp, @"AMD\DxCache"),
                        Path.Combine(LocalApp, @"AMD\GLCache"),
                        Path.Combine(LocalApp, @"Intel\ShaderCache")))
                {
                    return true;
                }

                if (item.ActionType == CleanActionType.RecycleDirectoryOrFile)
                {
                    // Path 1: Direct single installer/archive file directly inside real user Downloads folder (NEVER subdirs, NEVER whole Downloads!)
                    string dlDir = GetDownloadsFolderPath();
                    if (IsDirectChildOf(key, dlDir) && File.Exists(item.Path) && !Directory.Exists(item.Path))
                    {
                        string ext = Path.GetExtension(item.Path);
                        if (AllowedDownloadsInstallerExts.Contains(ext) && !HasReparsePointInChain(item.Path))
                            return true;
                    }
                    // Path 2: Marker-gated regenerable build output strictly inside validated ExtraWorkspaceRoots (excludes bin!)
                    if (Directory.Exists(item.Path) && IsAuthorizedMarkerGatedBuildArtifact(item.Path, out _))
                        return true;
                }

                reason = "C 盘与全盘专区仅授权清理可信用户态缓存、下载目录单文件安装包及授权工作区 Marker-Gated 构建产物；系统目录、警戒项与任意重定向路径一律拦截";
                return false;

            default:
                reason = "未知专区，拒绝执行清理";
                return false;
        }
    }

    /// <summary>Verifies a candidate path for RecycleBatchDirectories belongs to validated workspace roots & scratch leaf names.</summary>
    public static bool IsValidWorkspaceBatchMember(string dirPath)
    {
        if (!TryNormalizePath(dirPath, out var key)) return false;
        var rawRoots = SettingsStore.Load().ExtraWorkspaceRoots;
        bool underAllowedRoot = false;
        foreach (var raw in rawRoots)
        {
            if (ValidateCustomRootPath(raw, out _) && TryNormalizePath(raw, out var rNorm) &&
                key.StartsWith(rNorm + "\\", StringComparison.OrdinalIgnoreCase))
            {
                underAllowedRoot = true;
                break;
            }
        }
        if (!underAllowedRoot) return false;
        string leaf = Path.GetFileName(key);
        return AllowedBatchScratchNames.Contains(leaf);
    }

    /// <summary>
    /// Validates a user-dropped path strictly via pure string classification BEFORE touching the filesystem
    /// (zero SMB/UNC probes), then verifies local directory existence and ancestor reparse-point safety.
    /// </summary>
    public static bool TryValidateLocalDroppedFolder(string rawPath, out string normalizedPath, out string error)
    {
        bool en = Loc.IsEnglish;
        normalizedPath = "";
        error = "";
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = en ? "Dropped path is empty." : "拖入路径为空。";
            return false;
        }
        string trimmed = rawPath.Trim();
        // Pure string pre-flight BEFORE any File/Directory API call -> zero UNC/device network probe!
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.Length < 3 ||
            !char.IsAsciiLetter(trimmed[0]) ||
            trimmed[1] != ':' ||
            (trimmed[2] != '\\' && trimmed[2] != '/'))
        {
            error = en
                ? "Only local drive paths (e.g. C:\\... or D:\\...) are allowed; UNC network shares and device paths are blocked."
                : "仅支持本地磁盘目录（如 C:\\... / D:\\...），已拦截 UNC 网络路径或设备路径。";
            return false;
        }
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || trimmed.Contains('*') || trimmed.Contains('?'))
        {
            error = en ? "Path contains invalid characters." : "路径包含非法字符。";
            return false;
        }

        string full;
        try { full = Path.GetFullPath(trimmed).TrimEnd('\\', '/'); }
        catch
        {
            error = en ? "Unable to resolve dropped path." : "无法解析拖入路径。";
            return false;
        }
        // Reject mapped network drives before touching deeper paths
        try
        {
            var di = new DriveInfo(full[..3]);
            if (di.DriveType != DriveType.Fixed && di.DriveType != DriveType.Removable)
            {
                error = en
                    ? "Network or unsupported drive types are blocked for Space Radar drag-and-drop."
                    : "已拦截网络映射盘或不支持的驱动器类型，仅允许本地磁盘只读透视。";
                return false;
            }
        }
        catch
        {
            error = en ? "Drive is unavailable." : "目标驱动器不可用。";
            return false;
        }

        if (File.Exists(full))
            full = Path.GetDirectoryName(full)?.TrimEnd('\\', '/') ?? "";
        if (string.IsNullOrEmpty(full) || !Directory.Exists(full))
        {
            error = en ? "Dropped folder does not exist." : "拖入的目标目录不存在。";
            return false;
        }
        if (full.Length > 3 && HasReparsePointInChain(full))
        {
            error = en
                ? "Dropped folder or its ancestor contains an NTFS junction/reparse point; blocked for safety."
                : "拖入目录或其祖先链包含 NTFS 目录联接，已安全拦截。";
            return false;
        }
        normalizedPath = full.Length == 2 ? full + "\\" : full;
        return true;
    }

    public static bool IsFileLocked(string filePath)
    {
        try
        {
            using var fs = File.Open(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch
        {
            return true;
        }
    }

    private readonly record struct FastFsEntry(string FullPath, bool IsDirectory, bool IsReparsePoint, long Length, DateTime LastWriteUtc);

    private static readonly EnumerationOptions FastEnumOpts = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.None,
        ReturnSpecialDirectories = false
    };

    /// <summary>
    /// Detects a ComfyUI project directory (either named "ComfyUI" or containing both "models" + "comfy" + "main.py")
    /// so workspace whole-directory recycling never destroys read-only Local AI ComfyUI model weights or outputs.
    /// </summary>
    public static bool IsComfyUiProjectDirectory(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return false;
        try
        {
            string leaf = Path.GetFileName(dirPath.TrimEnd('\\', '/'));
            if (leaf.Equals("ComfyUI", StringComparison.OrdinalIgnoreCase))
                return true;
            if (Directory.Exists(Path.Combine(dirPath, "models")) &&
                Directory.Exists(Path.Combine(dirPath, "comfy")) &&
                File.Exists(Path.Combine(dirPath, "main.py")))
                return true;
        }
        catch { }
        return false;
    }

    /// <summary>
    /// High-performance Win32 FindFirstFileExW directory measurer via FileSystemEnumerable (zero FileInfo heap churn,
    /// zero per-file stat syscalls). Preserves full partial stats if any directory throws UnauthorizedAccessException
    /// or IOException, NEVER follows NTFS junctions or symlinks, and optionally audits every descendant for
    /// protected subtrees, Electron Partition auth folders, user whitelists, and ComfyUI projects.
    /// </summary>
    public static DirStats MeasureDirectory(string rootPath, CancellationToken ct = default, bool checkProtectedDescendants = false)
    {
        var stats = new DirStats();
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(rootPath)) return stats;

        if (!TryGetAttributes(rootPath, out var rootAttrs))
        {
            stats.AccessDeniedCount++;
            return stats;
        }
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
        {
            stats.RootIsJunction = true;
            stats.JunctionCount = 1;
            try { stats.NewestWriteUtc = Directory.GetLastWriteTimeUtc(rootPath); } catch { }
            return stats;
        }
        try { stats.NewestWriteUtc = Directory.GetLastWriteTimeUtc(rootPath); } catch { }

        if (checkProtectedDescendants && IsComfyUiProjectDirectory(rootPath))
        {
            stats.ProtectedDescendantCount++;
            stats.FirstProtectedDescendant ??= rootPath;
        }

        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var curr = stack.Pop();
            FileAttributes currAttrs;
            try
            {
                currAttrs = File.GetAttributes(curr);
            }
            catch (UnauthorizedAccessException)
            {
                stats.AccessDeniedCount++;
                continue;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Transient directory removed concurrently by a live app; do not misreport as access denied.
                continue;
            }
            catch (IOException)
            {
                stats.IoErrorCount++;
                continue;
            }
            catch
            {
                stats.IoErrorCount++;
                continue;
            }
            if ((currAttrs & FileAttributes.ReparsePoint) != 0)
            {
                stats.JunctionCount++;
                continue;
            }

            try
            {
                var enumerable = new FileSystemEnumerable<FastFsEntry>(
                    curr,
                    static (ref FileSystemEntry entry) => new FastFsEntry(
                        entry.ToFullPath(),
                        entry.IsDirectory,
                        (entry.Attributes & FileAttributes.ReparsePoint) != 0,
                        entry.IsDirectory ? 0 : entry.Length,
                        entry.LastWriteTimeUtc.UtcDateTime),
                    FastEnumOpts);

                using var e = enumerable.GetEnumerator();
                bool currHasModels = false;
                bool currHasComfy = false;
                bool currHasMainPy = false;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    bool hasNext;
                    try
                    {
                        hasNext = e.MoveNext();
                    }
                    catch (UnauthorizedAccessException)
                    {
                        stats.AccessDeniedCount++;
                        break;
                    }
                    catch (IOException)
                    {
                        stats.IoErrorCount++;
                        break;
                    }
                    if (!hasNext) break;

                    var item = e.Current;
                    if (item.IsReparsePoint)
                    {
                        stats.JunctionCount++;
                        continue;
                    }
                    if (item.LastWriteUtc > stats.NewestWriteUtc)
                        stats.NewestWriteUtc = item.LastWriteUtc;

                    if (checkProtectedDescendants)
                    {
                        // Zero-extra-syscall ComfyUI signature tracking + fast normalized path protection audit
                        string leafName = Path.GetFileName(item.FullPath);
                        if (item.IsDirectory)
                        {
                            if (leafName.Equals("ComfyUI", StringComparison.OrdinalIgnoreCase))
                            {
                                stats.ProtectedDescendantCount++;
                                stats.FirstProtectedDescendant ??= item.FullPath;
                            }
                            else if (leafName.Equals("models", StringComparison.OrdinalIgnoreCase)) currHasModels = true;
                            else if (leafName.Equals("comfy", StringComparison.OrdinalIgnoreCase)) currHasComfy = true;
                        }
                        else if (leafName.Equals("main.py", StringComparison.OrdinalIgnoreCase))
                        {
                            currHasMainPy = true;
                        }

                        string normKey = item.FullPath.TrimEnd('\\', '/').ToLowerInvariant();
                        if (IsContainerSelfOrAncestor(normKey) ||
                            IsHardSubtreeMatch(normKey, protectAncestors: false) ||
                            SettingsStore.IsWhitelistedNormalized(normKey, protectAncestors: false))
                        {
                            stats.ProtectedDescendantCount++;
                            stats.FirstProtectedDescendant ??= item.FullPath;
                        }
                    }

                    if (item.IsDirectory)
                    {
                        stats.DirCount++;
                        stack.Push(item.FullPath);
                    }
                    else
                    {
                        stats.TotalBytes += item.Length;
                        stats.FileCount++;
                    }
                }
                if (checkProtectedDescendants && currHasModels && currHasComfy && currHasMainPy)
                {
                    stats.ProtectedDescendantCount++;
                    stats.FirstProtectedDescendant ??= curr;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException) { stats.AccessDeniedCount++; }
            catch (IOException) { stats.IoErrorCount++; }
            catch { stats.IoErrorCount++; }
        }
        return stats;
    }

    /// <summary>
    /// Preview helper whose eligibility rules match ExecuteCandidate(RecycleExpiredChildren) 1:1:
    /// evaluates direct files by file LastWriteTimeUtc and direct subdirectories as whole units by subtree NewestWriteUtc,
    /// skipping junctions, protected/whitelisted descendants, and access-denied/IO-error subtrees.
    /// </summary>
    public static SweepStats MeasureRecycleExpiredChildrenPreview(string rootPath, int minAgeDays, CancellationToken ct = default)
    {
        var st = new SweepStats();
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizePath(rootPath, out _) || !Directory.Exists(rootPath))
            return st;
        if (HasReparsePointInChain(rootPath))
        {
            st.SkippedJunctions++;
            return st;
        }
        if (SettingsStore.IsWhitelisted(rootPath, protectAncestors: false) || IsProtectedForTraversal(rootPath, includeUserWhitelist: false))
        {
            st.SkippedProtected++;
            return st;
        }

        var cutoffUtc = minAgeDays <= 0 ? DateTime.MaxValue : DateTime.UtcNow.AddDays(-minAgeDays);
        try
        {
            foreach (var entry in new DirectoryInfo(rootPath).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (IsReparsePoint(entry)) { st.SkippedJunctions++; continue; }
                    if (IsProtectedForDelete(entry.FullName, includeUserWhitelist: true)) { st.SkippedProtected++; continue; }

                    if (entry is FileInfo fi)
                    {
                        if (minAgeDays > 0 && fi.LastWriteTimeUtc > cutoffUtc) { st.SkippedRecent++; continue; }
                        st.EligibleFiles++;
                        st.EligibleBytes += fi.Length;
                        if (fi.LastWriteTimeUtc > st.NewestEligibleUtc) st.NewestEligibleUtc = fi.LastWriteTimeUtc;
                    }
                    else if (entry is DirectoryInfo sub)
                    {
                        var ds = MeasureDirectory(sub.FullName, ct, checkProtectedDescendants: true);
                        st.AccessDeniedCount += ds.AccessDeniedCount;
                        st.IoErrorCount += ds.IoErrorCount;
                        if (ds.JunctionCount > 0) { st.SkippedJunctions += ds.JunctionCount; continue; }
                        if (ds.ProtectedDescendantCount > 0) { st.SkippedProtected += ds.ProtectedDescendantCount; continue; }
                        if (ds.AccessDeniedCount > 0 || ds.IoErrorCount > 0) continue;
                        if (minAgeDays > 0 && ds.NewestWriteUtc > cutoffUtc) { st.SkippedRecent += Math.Max(1, ds.FileCount); continue; }
                        if (ds.TotalBytes <= 0 && ds.FileCount == 0) continue;
                        st.EligibleFiles += Math.Max(1, ds.FileCount);
                        st.EligibleBytes += ds.TotalBytes;
                        if (ds.NewestWriteUtc > st.NewestEligibleUtc) st.NewestEligibleUtc = ds.NewestWriteUtc;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (UnauthorizedAccessException) { st.AccessDeniedCount++; }
                catch (IOException) { st.IoErrorCount++; }
                catch { st.IoErrorCount++; }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { st.AccessDeniedCount++; }
        catch (IOException) { st.IoErrorCount++; }
        catch { st.IoErrorCount++; }

        return st;
    }

    public static Dictionary<ZoneId, ZoneProcessInfo> GetAllZoneProcesses()
    {
        var result = new Dictionary<ZoneId, ZoneProcessInfo>();
        var nameLookup = new Dictionary<string, ZoneId>(StringComparer.OrdinalIgnoreCase);
        foreach (var def in ZoneCatalog.All)
        {
            result[def.Id] = new ZoneProcessInfo { Zone = def.Id };
            foreach (var pn in def.ProcessNames)
                nameLookup.TryAdd(pn, def.Id);
        }

        // Fast single-pass ProcessName check across all registered zones (zero Win32Exception storms!)
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                string name = proc.ProcessName;
                if (nameLookup.TryGetValue(name, out var matched))
                {
                    var info = result[matched];
                    info.RunningPids.Add(proc.Id);
                    if (!info.RunningProcesses.Contains(name, StringComparer.OrdinalIgnoreCase))
                        info.RunningProcesses.Add(name);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
        return result;
    }

    public static ZoneProcessInfo GetZoneProcesses(ZoneId zone)
    {
        var testOverride = TestProcessOverride?.Invoke(zone);
        if (testOverride != null) return testOverride;
        return GetAllZoneProcesses()[zone];
    }

    public static SweepStats SweepFiles(string rootPath, int minAgeDays, bool doApply, bool pruneEmptySubdirs, CancellationToken ct = default, Func<bool>? shouldAbort = null)
    {
        var st = new SweepStats();
        ct.ThrowIfCancellationRequested();
        if (shouldAbort?.Invoke() == true)
        {
            st.AbortedByCallback = true;
            return st;
        }
        if (!TryNormalizePath(rootPath, out var rootKey) || !Directory.Exists(rootPath))
            return st;
        if (IsProtectedForTraversal(rootPath))
        {
            st.SkippedProtected++;
            return st;
        }
        if (HasReparsePointInChain(rootPath))
        {
            st.SkippedJunctions++;
            return st;
        }

        var cutoffUtc = minAgeDays <= 0 ? DateTime.MaxValue : DateTime.UtcNow.AddDays(-minAgeDays);
        var stack = new Stack<string>();
        var visitedSubdirs = new List<string>();
        stack.Push(rootPath);
        int processedSinceAbortCheck = 0;

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (shouldAbort?.Invoke() == true)
            {
                st.AbortedByCallback = true;
                return st;
            }
            var curr = stack.Pop();
            DirectoryInfo di;
            try { di = new DirectoryInfo(curr); } catch { continue; }
            if (IsReparsePoint(di))
            {
                st.SkippedJunctions++;
                continue;
            }
            if (NormalizePath(curr) != rootKey)
                visitedSubdirs.Add(curr);

            try
            {
                var enumerable = new FileSystemEnumerable<FastFsEntry>(
                    curr,
                    static (ref FileSystemEntry entry) => new FastFsEntry(
                        entry.ToFullPath(),
                        entry.IsDirectory,
                        (entry.Attributes & FileAttributes.ReparsePoint) != 0,
                        entry.IsDirectory ? 0 : entry.Length,
                        entry.LastWriteTimeUtc.UtcDateTime),
                    FastEnumOpts);

                using var e = enumerable.GetEnumerator();
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    bool hasNext;
                    try
                    {
                        hasNext = e.MoveNext();
                    }
                    catch (UnauthorizedAccessException)
                    {
                        st.AccessDeniedCount++;
                        break;
                    }
                    catch (IOException ex)
                    {
                        st.IoErrorCount++;
                        if (st.Errors.Count < 15) st.Errors.Add($"{Path.GetFileName(curr)}: {ex.Message}");
                        break;
                    }
                    if (!hasNext) break;

                    var entry = e.Current;
                    if (entry.IsDirectory)
                    {
                        if (entry.IsReparsePoint) { st.SkippedJunctions++; continue; }
                        if (IsProtectedForTraversal(entry.FullPath)) { st.SkippedProtected++; continue; }
                        stack.Push(entry.FullPath);
                        continue;
                    }

                    if (shouldAbort != null && (++processedSinceAbortCheck >= 32 || doApply))
                    {
                        processedSinceAbortCheck = 0;
                        if (shouldAbort())
                        {
                            st.AbortedByCallback = true;
                            return st;
                        }
                    }

                    try
                    {
                        if (entry.IsReparsePoint) { st.SkippedJunctions++; continue; }
                        if (IsProtectedForDelete(entry.FullPath)) { st.SkippedProtected++; continue; }
                        if (minAgeDays > 0 && entry.LastWriteUtc > cutoffUtc) { st.SkippedRecent++; continue; }

                        // Fast path: during read-only preview (doApply == false), skip opening write handles
                        // (avoids Defender hooks & speeds up scans 5x). Always verify locks live on doApply == true!
                        if (doApply && IsFileLocked(entry.FullPath)) { st.SkippedLocked++; continue; }

                        long len = entry.Length;
                        st.EligibleFiles++;
                        st.EligibleBytes += len;
                        if (entry.LastWriteUtc > st.NewestEligibleUtc) st.NewestEligibleUtc = entry.LastWriteUtc;

                        if (doApply)
                        {
                            try
                            {
                                // Re-verify FULL ancestor chain up to drive root + live attributes immediately before unlink
                                if (HasReparsePointInChain(entry.FullPath) ||
                                    !TryGetAttributes(entry.FullPath, out var liveAttrs) ||
                                    (liveAttrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                                {
                                    st.SkippedJunctions++;
                                    continue;
                                }
                                if ((liveAttrs & FileAttributes.ReadOnly) != 0)
                                    File.SetAttributes(entry.FullPath, liveAttrs & ~FileAttributes.ReadOnly);
                                File.Delete(entry.FullPath);
                                st.DeletedFiles++;
                                st.DeletedBytes += len;
                            }
                            catch (Exception ex)
                            {
                                st.SkippedLocked++;
                                if (st.Errors.Count < 15) st.Errors.Add($"{Path.GetFileName(entry.FullPath)}: {ex.Message}");
                            }
                        }
                    }
                    catch (UnauthorizedAccessException) { st.AccessDeniedCount++; }
                    catch (IOException ex)
                    {
                        st.IoErrorCount++;
                        if (st.Errors.Count < 15) st.Errors.Add($"{Path.GetFileName(entry.FullPath)}: {ex.Message}");
                    }
                    catch { st.IoErrorCount++; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException) { st.AccessDeniedCount++; }
            catch (IOException ex)
            {
                st.IoErrorCount++;
                if (st.Errors.Count < 15) st.Errors.Add($"{Path.GetFileName(curr)}: {ex.Message}");
            }
            catch { st.IoErrorCount++; }
        }

        if (doApply && pruneEmptySubdirs && visitedSubdirs.Count > 0 && !st.AbortedByCallback)
        {
            foreach (var d in visitedSubdirs.OrderByDescending(x => x.Length))
            {
                if (shouldAbort?.Invoke() == true)
                {
                    st.AbortedByCallback = true;
                    break;
                }
                try
                {
                    if (IsProtectedForDelete(d) || HasReparsePointInChain(d)) continue;
                    var di = new DirectoryInfo(d);
                    if (minAgeDays > 0 && di.LastWriteTimeUtc > cutoffUtc) continue;
                    if (!di.EnumerateFileSystemInfos().Any())
                    {
                        Directory.Delete(d, false);
                        st.PrunedEmptyDirs++;
                    }
                }
                catch { }
            }
        }
        return st;
    }

    // Native Win32 Recycle Bin via SHFileOperationW (zero extra dependencies)
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);

    public static void MoveToRecycleBin(string path)
    {
        if (IsProtectedForDelete(path))
            throw new InvalidOperationException($"红区或受保护容器路径，已拦截：{path}");
        if (HasReparsePointInChain(path))
            throw new InvalidOperationException($"路径或其祖先包含目录联接/符号链接，已拦截：{path}");
        if (Directory.Exists(path))
        {
            var stats = MeasureDirectory(path, checkProtectedDescendants: true);
            if (stats.JunctionCount > 0)
                throw new InvalidOperationException($"内部包含 {stats.JunctionCount} 个目录联接，禁止直接回收：{path}");
            if (stats.ProtectedDescendantCount > 0)
                throw new InvalidOperationException($"内部包含受保护目录/白名单/敏感存储后代（{stats.FirstProtectedDescendant}），禁止整树回收：{path}");
            if (stats.AccessDeniedCount > 0)
                throw new InvalidOperationException($"内部存在 {stats.AccessDeniedCount} 处权限受限目录，禁止整树回收：{path}");
            if (stats.IoErrorCount > 0)
                throw new InvalidOperationException($"内部遍历发生 {stats.IoErrorCount} 处 I/O 读取错误，禁止整树回收：{path}");
        }

        // Pre-verify target volume Recycle Bin availability (prevent silent permanent-delete fallback on disabled volumes)
        string? driveRoot = Path.GetPathRoot(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(driveRoot))
        {
            var rbProbe = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBinW(driveRoot, ref rbProbe) != 0)
                throw new IOException($"目标卷 ({driveRoot}) 回收站不可用，为防止永久删除已中止操作：{path}");
        }

        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            // FOF_WANTNUKEWARNING ensures Windows NEVER silently permanently deletes if target exceeds Recycle Bin quota!
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING)
        };
        int code = SHFileOperationW(ref op);
        if (code != 0 || op.fAnyOperationsAborted)
            throw new IOException($"移入回收站失败或已中止 (code={code}, aborted={op.fAnyOperationsAborted}): {path}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    /// <summary>O(1) Win32 query of current Windows Recycle Bin size and item count across all drives.</summary>
    public static (long TotalBytes, long ItemCount) GetRecycleBinStats()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBinW(null, ref info) == 0)
                return (Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems));
        }
        catch { }
        return (-1, -1);
    }

    /// <summary>Roomy/Mole-style read-only Top-N directory & file Space Map inspector (never follows junctions, reports access/IO errors honestly).</summary>
    public static SpaceMapInspectResult InspectTopEntriesDetailed(string rootPath, int maxItems = 45, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool en = Loc.IsEnglish;
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return new SpaceMapInspectResult
            {
                Exists = false,
                Inaccessible = true,
                ErrorMessage = en ? "Directory does not exist or is no longer available." : "目标目录不存在或已不可用。"
            };
        }

        // Refuse to traverse root or ancestor NTFS junctions/symlinks!
        if (rootPath.TrimEnd('\\', '/').Length > 3 && HasReparsePointInChain(rootPath))
        {
            return new SpaceMapInspectResult
            {
                Exists = true,
                IsReparsePoint = true,
                Inaccessible = true,
                ErrorMessage = en
                    ? "Target folder or its ancestor is an NTFS junction/symlink. Traversal is blocked for safety."
                    : "目标目录或其祖先链包含 NTFS 目录联接/符号链接，已按只读安全规则禁止穿越枚举。"
            };
        }

        FileSystemInfo[] children;
        try
        {
            children = new DirectoryInfo(rootPath).EnumerateFileSystemInfos().ToArray();
        }
        catch (UnauthorizedAccessException ex)
        {
            return new SpaceMapInspectResult
            {
                Exists = true,
                Inaccessible = true,
                AccessDeniedCount = 1,
                ErrorMessage = en ? $"Access denied: {ex.Message}" : $"目录权限受限，无法读取：{ex.Message}"
            };
        }
        catch (Exception ex)
        {
            return new SpaceMapInspectResult
            {
                Exists = true,
                Inaccessible = true,
                IoErrorCount = 1,
                ErrorMessage = en ? $"Unable to read directory: {ex.Message}" : $"目录读取失败：{ex.Message}"
            };
        }

        var results = new ConcurrentBag<SpaceMapEntry>();
        int deniedAccum = 0;
        int ioAccum = 0;

        Parallel.ForEach(children, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, info =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                bool isRp = IsReparsePoint(info);
                bool isProt = IsProtectedForDelete(info.FullName);
                if (info is DirectoryInfo dir)
                {
                    if (isRp)
                    {
                        results.Add(new SpaceMapEntry
                        {
                            Name = dir.Name,
                            FullPath = dir.FullName,
                            IsDirectory = true,
                            IsReparsePoint = true,
                            IsProtected = true,
                            SizeBytes = 0,
                            FileCount = 0,
                            LastWriteLocal = dir.LastWriteTime
                        });
                    }
                    else
                    {
                        var st = MeasureDirectory(dir.FullName, ct);
                        if (st.AccessDeniedCount > 0) Interlocked.Add(ref deniedAccum, st.AccessDeniedCount);
                        if (st.IoErrorCount > 0) Interlocked.Add(ref ioAccum, st.IoErrorCount);
                        results.Add(new SpaceMapEntry
                        {
                            Name = dir.Name,
                            FullPath = dir.FullName,
                            IsDirectory = true,
                            IsReparsePoint = false,
                            IsProtected = isProt || st.JunctionCount > 0,
                            SizeBytes = st.TotalBytes,
                            FileCount = st.FileCount,
                            LastWriteLocal = st.NewestWriteUtc == DateTime.MinValue ? dir.LastWriteTime : st.NewestWriteUtc.ToLocalTime()
                        });
                    }
                }
                else if (info is FileInfo fi)
                {
                    results.Add(new SpaceMapEntry
                    {
                        Name = fi.Name,
                        FullPath = fi.FullName,
                        IsDirectory = false,
                        IsReparsePoint = isRp,
                        IsProtected = isProt,
                        SizeBytes = isRp ? 0 : fi.Length,
                        FileCount = 1,
                        LastWriteLocal = fi.LastWriteTime
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException) { Interlocked.Increment(ref deniedAccum); }
            catch { Interlocked.Increment(ref ioAccum); }
        });

        ct.ThrowIfCancellationRequested();
        var ordered = results
            .OrderByDescending(e => e.SizeBytes)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        long sum = ordered.Sum(e => e.SizeBytes);
        foreach (var e in ordered)
            e.ShareRatio = sum > 0 ? (double)e.SizeBytes / sum : 0.0;

        return new SpaceMapInspectResult
        {
            Exists = true,
            Inaccessible = false,
            AccessDeniedCount = deniedAccum,
            IoErrorCount = ioAccum,
            TotalBytes = sum,
            Entries = ordered.Take(maxItems).ToList()
        };
    }

    /// <summary>Compatibility wrapper returning (TotalBytes, Entries).</summary>
    public static (long TotalBytes, List<SpaceMapEntry> Entries) InspectTopEntries(string rootPath, int maxItems = 45, CancellationToken ct = default)
    {
        var res = InspectTopEntriesDetailed(rootPath, maxItems, ct);
        return (res.TotalBytes, res.Entries);
    }

    /// <summary>BitBroom/Mole-style CLI read-only dry-run report across all registered zones.</summary>
    public static string BuildCliDryRunReport() => CliRunner.ExecuteDryRunInternal(asJson: false, singleZone: null).Content;

    /// <summary>Resolves the specific process name(s) that must be stopped before offline-sweeping an item (supports per-IDE isolation in AiIdes).</summary>
    public static bool IsOfflineTargetProcessRunning(CleanCandidate item, out string runningSummary)
    {
        runningSummary = "";
        if (item.Zone == ZoneId.AiIdes && TryNormalizePath(item.Path, out var norm))
        {
            string? targetProc = null;
            if (TryNormalizePath(Path.Combine(Roaming, "Cursor"), out var cNorm) && norm.StartsWith(cNorm + "\\", StringComparison.OrdinalIgnoreCase))
                targetProc = "Cursor";
            else if (TryNormalizePath(Path.Combine(Roaming, "Windsurf"), out var wNorm) && norm.StartsWith(wNorm + "\\", StringComparison.OrdinalIgnoreCase))
                targetProc = "Windsurf";
            else if (TryNormalizePath(Path.Combine(Roaming, "Trae"), out var tNorm) && norm.StartsWith(tNorm + "\\", StringComparison.OrdinalIgnoreCase))
                targetProc = "Trae";

            if (targetProc != null)
            {
                var all = GetZoneProcesses(ZoneId.AiIdes);
                bool run = all.RunningProcesses.Any(p => p.Equals(targetProc, StringComparison.OrdinalIgnoreCase));
                if (run) runningSummary = targetProc;
                return run;
            }
        }

        var procInfo = GetZoneProcesses(item.Zone);
        if (procInfo.IsRunning)
        {
            runningSummary = $"{string.Join("/", procInfo.RunningProcesses)}（{procInfo.RunningPids.Count} 个进程）";
            return true;
        }
        return false;
    }

    public static CleanItemOutcome ExecuteCandidate(CleanCandidate item)
    {
        var outcome = new CleanItemOutcome
        {
            Title = item.Title,
            Path = item.Path,
            Action = item.ActionType.ToString()
        };

        try
        {
            // Force-sync latest settings from disk and fail-closed if settings.json is corrupted/unreadable!
            SettingsStore.ReloadFromDisk();
            if (SettingsStore.IsSettingsCorrupted)
            {
                outcome.Blocked = true;
                outcome.Message = $"配置文件 settings.json 读取失败或已损坏（{SettingsStore.SettingsLoadError}），为防自定义白名单失效已暂停全部清理";
                return outcome;
            }

            // Dual-path live validation right before any physical mutation (BitBroom pattern)
            if (ZoneCatalog.Get(item.Zone).IsReadOnlyZone || item.IsReadOnlyDiagnostic || item.IsCautionAlert)
            {
                outcome.Blocked = true;
                outcome.Message = "只读诊断或系统高危警戒项目，严禁执行任何删除操作";
                return outcome;
            }
            if (item.Tier == CleanTier.ProtectedSkipped || !item.CanSelect || item.ActionType == CleanActionType.None)
            {
                outcome.Blocked = true;
                outcome.Message = "受保护项，禁止清理";
                return outcome;
            }
            if (!IsAuthorizedExecutionTarget(item, out var authErr))
            {
                outcome.Blocked = true;
                outcome.Message = authErr;
                return outcome;
            }

            // Action-scoped whitelist & redline pre-check:
            // - RecycleBatchDirectories validates each individual member in BatchPaths (never falsely blocked by a sibling whitelist under work\).
            // - Container sweeps (SweepExpiredFiles/OfflineSweep/RecycleExpiredChildren) check exact/ancestor whitelist on container itself, while per-child whitelists are skipped individually.
            // - RecycleDirectoryOrFile uses full IsProtectedForDelete (blocks exact, child, ancestor of subtrees, containers, and whitelists).
            if (item.ActionType == CleanActionType.RecycleDirectoryOrFile)
            {
                if (IsProtectedForDelete(item.Path, includeUserWhitelist: true))
                {
                    outcome.Blocked = true;
                    outcome.Message = "红区、受保护容器或白名单路径，已二次校验拦截";
                    return outcome;
                }
            }
            else if (item.ActionType != CleanActionType.RecycleBatchDirectories)
            {
                if (string.IsNullOrWhiteSpace(item.Path) || !TryNormalizePath(item.Path, out _))
                {
                    outcome.Blocked = true;
                    outcome.Message = "目标路径非法，已拦截";
                    return outcome;
                }
                if (SettingsStore.IsWhitelisted(item.Path, protectAncestors: false))
                {
                    outcome.Blocked = true;
                    outcome.Message = "用户白名单保护，已二次校验拦截";
                    return outcome;
                }
                if (IsProtectedForTraversal(item.Path, includeUserWhitelist: false))
                {
                    outcome.Blocked = true;
                    outcome.Message = "红区硬保护路径，已二次校验拦截";
                    return outcome;
                }
            }

            if (item.ActionType == CleanActionType.OfflineSweepFilesKeepSkeleton)
            {
                // Re-verify process state LIVE before AND periodically during offline cache sweeping!
                if (IsOfflineTargetProcessRunning(item, out var runDesc))
                {
                    outcome.Blocked = true;
                    outcome.Message = $"已拦截：{runDesc} 仍在运行，请先正常退出";
                    return outcome;
                }
                var procWatch = Stopwatch.StartNew();
                long lastProcCheckMs = 0;
                bool restartedMidSweep = false;
                Func<bool> abortIfRestarted = () =>
                {
                    long nowMs = procWatch.ElapsedMilliseconds;
                    if (nowMs - lastProcCheckMs < 400) return false;
                    lastProcCheckMs = nowMs;
                    if (IsOfflineTargetProcessRunning(item, out _))
                    {
                        restartedMidSweep = true;
                        return true;
                    }
                    return false;
                };
                var sw = SweepFiles(item.Path, item.MinAgeDays, doApply: true, pruneEmptySubdirs: false, shouldAbort: abortIfRestarted);
                int errCnt = sw.Errors.Count + sw.IoErrorCount + sw.AccessDeniedCount;
                bool hardFailed = !restartedMidSweep && sw.DeletedFiles == 0 && errCnt > 0;
                outcome.Succeeded = !restartedMidSweep && !hardFailed;
                outcome.Blocked = restartedMidSweep || hardFailed;
                outcome.FreedBytes = sw.DeletedBytes;
                outcome.CleanedFiles = sw.DeletedFiles;
                outcome.SkippedLocked = sw.SkippedLocked;
                outcome.SkippedJunctions = sw.SkippedJunctions;
                outcome.ErrorCount = errCnt;
                string errHint = errCnt > 0 ? $"（含 {errCnt} 处失败/受限）" : "";
                outcome.Message = restartedMidSweep
                    ? $"检测到应用重新启动，已立即中止剩余清理（此前已清 {sw.DeletedFiles} 文件 / {CleanCandidate.FormatBytes(sw.DeletedBytes)}）"
                    : (hardFailed
                        ? $"清理失败：未能删除目标文件（失败/受限 {errCnt} 处，占用 {sw.SkippedLocked}）"
                        : $"已清理 {sw.DeletedFiles} 文件 ({CleanCandidate.FormatBytes(sw.DeletedBytes)})，保留目录骨架{errHint}");
                return outcome;
            }

            if (item.ActionType == CleanActionType.SweepExpiredFiles)
            {
                // Enforce hard minimum retention floors for SystemDrives caches independent of caller payload
                int effectiveMinAge = item.MinAgeDays;
                if (item.Zone == ZoneId.SystemDrives && TryNormalizePath(item.Path, out var sysNorm))
                {
                    if (sysNorm.EndsWith(@"\temp", StringComparison.OrdinalIgnoreCase) ||
                        sysNorm.EndsWith(@"\crashdumps", StringComparison.OrdinalIgnoreCase))
                        effectiveMinAge = Math.Max(effectiveMinAge, 3);
                    else
                        effectiveMinAge = Math.Max(effectiveMinAge, 7);
                }
                var sw = SweepFiles(item.Path, effectiveMinAge, doApply: true, pruneEmptySubdirs: item.PruneEmptySubdirs);
                int errCnt = sw.Errors.Count + sw.IoErrorCount + sw.AccessDeniedCount;
                bool hardFailed = sw.DeletedFiles == 0 && sw.EligibleFiles > 0 && errCnt > 0;
                outcome.Succeeded = !hardFailed;
                outcome.Blocked = hardFailed;
                outcome.FreedBytes = sw.DeletedBytes;
                outcome.CleanedFiles = sw.DeletedFiles;
                outcome.SkippedLocked = sw.SkippedLocked;
                outcome.SkippedJunctions = sw.SkippedJunctions;
                outcome.ErrorCount = errCnt;
                string errNote = errCnt > 0 ? $" / 失败受限 {errCnt}" : "";
                outcome.Message = hardFailed
                    ? $"清理失败：未能删除预期文件（占用 {sw.SkippedLocked} / 失败受限 {errCnt}）"
                    : $"已清理 {sw.DeletedFiles} 文件 ({CleanCandidate.FormatBytes(sw.DeletedBytes)})，跳过占用 {sw.SkippedLocked} / 联接 {sw.SkippedJunctions}{errNote}";
                return outcome;
            }

            if (item.ActionType == CleanActionType.RecycleExpiredChildren)
            {
                if (!Directory.Exists(item.Path) || HasReparsePointInChain(item.Path))
                {
                    outcome.Blocked = true;
                    outcome.Message = "目标不存在或路径含目录联接";
                    return outcome;
                }
                var cutoffUtc = item.MinAgeDays <= 0 ? DateTime.MaxValue : DateTime.UtcNow.AddDays(-item.MinAgeDays);
                long recycled = 0;
                long count = 0;
                long locked = 0;
                long juncs = 0;
                int errCnt = 0;

                var di = new DirectoryInfo(item.Path);
                foreach (var entry in di.EnumerateFileSystemInfos())
                {
                    try
                    {
                        if (IsReparsePoint(entry)) { juncs++; continue; }
                        if (IsProtectedForDelete(entry.FullName)) continue;

                        if (entry is FileInfo fi)
                        {
                            if (item.MinAgeDays > 0 && fi.LastWriteTimeUtc > cutoffUtc) continue;
                            if (IsFileLocked(fi.FullName)) { locked++; continue; }
                            long len = fi.Length;
                            MoveToRecycleBin(fi.FullName);
                            recycled += len;
                            count++;
                        }
                        else if (entry is DirectoryInfo sub)
                        {
                            var st = MeasureDirectory(sub.FullName, checkProtectedDescendants: true);
                            if (st.JunctionCount > 0) { juncs += st.JunctionCount; continue; }
                            if (st.ProtectedDescendantCount > 0) continue;
                            if (st.AccessDeniedCount > 0 || st.IoErrorCount > 0) { errCnt++; continue; }
                            if (item.MinAgeDays > 0 && st.NewestWriteUtc > cutoffUtc) continue;
                            MoveToRecycleBin(sub.FullName);
                            recycled += st.TotalBytes;
                            count += Math.Max(1, st.FileCount);
                        }
                    }
                    catch
                    {
                        locked++;
                        errCnt++;
                    }
                }
                bool failedAll = count == 0 && errCnt > 0;
                outcome.Succeeded = !failedAll;
                outcome.Blocked = failedAll;
                outcome.FreedBytes = 0; // Same-volume Recycle Bin move does not free disk space until emptied
                outcome.RecycledBytes = recycled;
                outcome.CleanedFiles = count;
                outcome.SkippedLocked = locked;
                outcome.SkippedJunctions = juncs;
                outcome.ErrorCount = errCnt;
                outcome.Message = $"已将 {count} 项 ({CleanCandidate.FormatBytes(recycled)}) 移入回收站（清空回收站后释放），跳过占用 {locked} / 联接 {juncs}";
                return outcome;
            }

            if (item.ActionType == CleanActionType.RecycleBatchDirectories)
            {
                var activeCutoffUtc = DateTime.UtcNow.AddHours(-HardActiveFloorHours);
                long recycled = 0;
                long dirDone = 0;
                long skipped = 0;
                long juncs = 0;
                int errCnt = 0;

                foreach (var dirPath in item.BatchPaths)
                {
                    try
                    {
                        // Independent executor-side allowlist verification (allowed workspace root + scratch dir name!)
                        if (!IsValidWorkspaceBatchMember(dirPath)) { skipped++; continue; }
                        if (!Directory.Exists(dirPath)) continue;
                        if (IsProtectedForDelete(dirPath) || HasReparsePointInChain(dirPath)) { skipped++; continue; }
                        var st = MeasureDirectory(dirPath, checkProtectedDescendants: true);
                        if (st.JunctionCount > 0) { juncs += st.JunctionCount; skipped++; continue; }
                        if (st.ProtectedDescendantCount > 0 || st.AccessDeniedCount > 0 || st.IoErrorCount > 0) { skipped++; continue; }
                        if (st.NewestWriteUtc > activeCutoffUtc) { skipped++; continue; }
                        MoveToRecycleBin(dirPath);
                        recycled += st.TotalBytes;
                        dirDone++;
                    }
                    catch
                    {
                        skipped++;
                        errCnt++;
                    }
                }
                bool failedAll = dirDone == 0 && errCnt > 0;
                outcome.Succeeded = !failedAll;
                outcome.Blocked = failedAll;
                outcome.FreedBytes = 0;
                outcome.RecycledBytes = recycled;
                outcome.CleanedFiles = dirDone;
                outcome.SkippedLocked = skipped;
                outcome.SkippedJunctions = juncs;
                outcome.ErrorCount = errCnt;
                outcome.Message = $"已将 {dirDone} 个临时目录 ({CleanCandidate.FormatBytes(recycled)}) 移入回收站（清空回收站后释放），跳过 {skipped}";
                return outcome;
            }

            if (item.ActionType == CleanActionType.RecycleDirectoryOrFile)
            {
                if (IsProtectedForDelete(item.Path))
                {
                    outcome.Blocked = true;
                    outcome.Message = "红区或受保护容器路径，已拦截";
                    return outcome;
                }
                if (HasReparsePointInChain(item.Path))
                {
                    outcome.Blocked = true;
                    outcome.Message = "路径或其祖先含目录联接，已拦截";
                    return outcome;
                }
                var activeCutoffUtc = DateTime.UtcNow.AddHours(-HardActiveFloorHours);
                long sz = 0;
                long files = 1;
                if (Directory.Exists(item.Path))
                {
                    var st = MeasureDirectory(item.Path, checkProtectedDescendants: true);
                    if (st.JunctionCount > 0)
                    {
                        outcome.Blocked = true;
                        outcome.SkippedJunctions = st.JunctionCount;
                        outcome.Message = $"内部含 {st.JunctionCount} 个目录联接，已拦截";
                        return outcome;
                    }
                    if (st.ProtectedDescendantCount > 0)
                    {
                        outcome.Blocked = true;
                        outcome.Message = $"内部含受保护目录/白名单/ComfyUI 或敏感存储后代（{st.FirstProtectedDescendant}），已拦截";
                        return outcome;
                    }
                    if (st.AccessDeniedCount > 0 || st.IoErrorCount > 0)
                    {
                        outcome.Blocked = true;
                        outcome.Message = $"内部存在权限受限({st.AccessDeniedCount})或 I/O 错误({st.IoErrorCount})，禁止整树回收";
                        return outcome;
                    }
                    if (item.EnforceActive72hFloor && st.NewestWriteUtc > activeCutoffUtc)
                    {
                        outcome.Blocked = true;
                        outcome.Message = "72 小时内有修改活动，已拦截";
                        return outcome;
                    }
                    sz = st.TotalBytes;
                    files = st.FileCount;
                }
                else if (File.Exists(item.Path))
                {
                    var fi = new FileInfo(item.Path);
                    if (item.EnforceActive72hFloor && fi.LastWriteTimeUtc > activeCutoffUtc)
                    {
                        outcome.Blocked = true;
                        outcome.Message = "72 小时内有修改活动，已拦截";
                        return outcome;
                    }
                    if (IsFileLocked(fi.FullName))
                    {
                        outcome.Blocked = true;
                        outcome.SkippedLocked = 1;
                        outcome.Message = "文件被占用，已跳过";
                        return outcome;
                    }
                    sz = fi.Length;
                }
                else
                {
                    outcome.Blocked = true;
                    outcome.Message = "路径已不存在";
                    return outcome;
                }

                MoveToRecycleBin(item.Path);
                outcome.Succeeded = true;
                outcome.FreedBytes = 0; // Moved to same-volume Recycle Bin; disk space is reclaimed only upon emptying Recycle Bin
                outcome.RecycledBytes = sz;
                outcome.CleanedFiles = files;
                outcome.Message = $"已移入 Windows 回收站 ({CleanCandidate.FormatBytes(sz)}，清空回收站后释放磁盘空间)";
                return outcome;
            }
        }
        catch (Exception ex)
        {
            outcome.Blocked = true;
            outcome.Message = $"已安全中止：{ex.Message}";
        }
        return outcome;
    }

    public static string WriteAuditLog(CleanRunAudit audit)
    {
        Directory.CreateDirectory(LogsDir);
        string name = $"clean-{audit.Zone.ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}.json";
        string path = Path.Combine(LogsDir, name);
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, JsonSerializer.Serialize(audit, opts), new UTF8Encoding(false));

        try
        {
            var old = new DirectoryInfo(LogsDir).GetFiles("*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(40);
            foreach (var f in old)
            {
                try { f.Delete(); } catch { }
            }
        }
        catch { }

        return path;
    }

    public static List<CleanRunAudit> LoadHistoryAudits()
    {
        var list = new List<CleanRunAudit>();
        if (!Directory.Exists(LogsDir)) return list;
        foreach (var f in new DirectoryInfo(LogsDir).GetFiles("clean-*.json").OrderByDescending(x => x.LastWriteTimeUtc).Take(40))
        {
            try
            {
                var text = File.ReadAllText(f.FullName, Encoding.UTF8);
                var rec = JsonSerializer.Deserialize<CleanRunAudit>(text);
                if (rec != null) list.Add(rec);
            }
            catch { }
        }
        return list;
    }

    // Built-in self-test invoked via AICleaner.exe --self-test
    public static (bool Passed, List<string> Lines) RunSelfTests()
    {
        var lines = new List<string>();
        bool allPass = true;

        void Assert(string name, bool cond)
        {
            lines.Add($"[{(cond ? "PASS" : "FAIL")}] {name}");
            if (!cond) allPass = false;
        }

        // Capture real user settings stamp BEFORE entering isolated test scope so we can prove ZERO touch!
        string realSettingsPath = SettingsStore.DefaultSettingsPath;
        bool realSettingsExistedBefore = File.Exists(realSettingsPath);
        DateTime realSettingsMtimeBefore = realSettingsExistedBefore ? File.GetLastWriteTimeUtc(realSettingsPath) : DateTime.MinValue;
        long realSettingsLenBefore = realSettingsExistedBefore ? new FileInfo(realSettingsPath).Length : -1;

        // Isolate ALL SettingsStore reads/writes inside a disposable sandbox file so --self-test NEVER mutates real user settings!
        string sandbox = Path.Combine(Path.GetTempPath(), "aicleaner-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(sandbox);
        string isolatedSettingsPath = Path.Combine(sandbox, "isolated-settings.json");

        using (SettingsStore.EnterIsolatedTestScope(isolatedSettingsPath))
        {
            // 0. Byte formatter precision regression tests (guards against :0.1 bug!)
            Assert("format_bytes_mb_precision", CleanCandidate.FormatBytes(169_869_312L) == "162.0 MB");
            Assert("format_bytes_gb_precision", CleanCandidate.FormatBytes(1_600_000_000L) == "1.49 GB");
            Assert("format_bytes_kb_precision", CleanCandidate.FormatBytes(1536L) == "1.5 KB");

            // 1. Redline checks across all zones + global defense-in-depth redlines
            Assert("redline_antigravity_conversations", IsProtectedPath(Path.Combine(UserHome, @".gemini\antigravity\conversations\demo.pb")));
            Assert("redline_antigravity_scratch_workspace", IsProtectedPath(Path.Combine(UserHome, @".gemini\antigravity\scratch\my-project\Program.cs")));
            Assert("redline_antigravity_network", IsProtectedPath(Path.Combine(Roaming, @"Antigravity\Network\Cookies")));
            Assert("redline_antigravity_partition_network", IsProtectedPath(Path.Combine(Roaming, @"Antigravity\Partitions\hub-browser-demo\Network\Cookies")));
            Assert("redline_antigravity_partition_cache_allowed", !IsProtectedPath(Path.Combine(Roaming, @"Antigravity\Partitions\hub-browser-demo\Cache\data_0")));
            Assert("redline_gpt_codex_sqlite", IsProtectedPath(Path.Combine(UserHome, @".codex\thread_history_1.sqlite")));
            Assert("redline_gpt_msix_package", IsProtectedPath(Path.Combine(LocalApp, @"Packages\OpenAI.Codex_demo\LocalCache\Roaming\Codex\web")));
            Assert("redline_dsh_profiles", IsProtectedPath(Path.Combine(UserHome, @".dsh\profiles\desktop\cordis.yml")));
            Assert("redline_dsh_credentials", IsProtectedPath(Path.Combine(UserHome, @".dsh\.credentials.yaml")));
            Assert("redline_dsh_skills", IsProtectedPath(Path.Combine(UserHome, @".dsh\skills\superagent")));
            Assert("redline_dsh_desktop_network", IsProtectedPath(Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\Network\Cookies")));
            Assert("redline_claude_file_history", IsProtectedPath(Path.Combine(UserHome, @".claude\file-history\rev1")));
            Assert("redline_claude_shell_snapshots", IsProtectedPath(Path.Combine(UserHome, @".claude\shell-snapshots\snap.sh")));
            Assert("redline_claude_json", IsProtectedPath(Path.Combine(UserHome, @".claude.json")));
            Assert("redline_pnpm_store", IsProtectedPath(Path.Combine(LocalApp, @"pnpm\store\v10\files")));
            Assert("redline_playwright_browsers", IsProtectedPath(Path.Combine(LocalApp, @"ms-playwright\chromium-1140")));
            Assert("redline_huggingface_hub", IsProtectedPath(Path.Combine(UserHome, @".cache\huggingface\hub\models--demo")));
            Assert("redline_ollama_models", IsProtectedPath(Path.Combine(UserHome, @".ollama\models\blobs")));
            Assert("redline_user_documents", IsProtectedPath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
            Assert("redline_user_ssh", IsProtectedPath(Path.Combine(UserHome, @".ssh\id_ed25519")));
            Assert("redline_service_worker_database", IsProtectedPath(Path.Combine(Roaming, @"Antigravity\Service Worker\Database\000001.ldb")));
            Assert("service_worker_cachestorage_allowed", !IsProtectedPath(Path.Combine(Roaming, @"Antigravity\Service Worker\CacheStorage\demo")));
            Assert("redline_uv_cache_root_self_protected", IsProtectedPath(Path.Combine(LocalApp, @"uv\cache")));
            Assert("redline_uv_cache_child_allowed", !IsProtectedPath(Path.Combine(LocalApp, @"uv\cache\old-wheel.whl")));
            var rbStat = GetRecycleBinStats();
            Assert("recycle_bin_query_non_negative", rbStat.TotalBytes >= 0 && rbStat.ItemCount >= 0);

            // 2. Live process detection & ZoneCatalog contract (8 zones) + race-free deterministic offline process lock test!
            var allProcs = GetAllZoneProcesses();
            Assert("process_snapshot_has_all_zones", allProcs.Count == ZoneCatalog.All.Count && ZoneCatalog.All.Count == 8);
            Assert("zone_slug_roundtrip",
                ZoneCatalog.TryParseSlug("claude-code", out var parsedCc) && parsedCc == ZoneId.ClaudeCode &&
                ZoneCatalog.TryParseSlug("ai-toolchains", out var parsedTc) && parsedTc == ZoneId.AiToolchains &&
                ZoneCatalog.TryParseSlug("ai-ides", out var parsedIde) && parsedIde == ZoneId.AiIdes &&
                ZoneCatalog.TryParseSlug("local-ai-ecosystem", out var parsedLoc) && parsedLoc == ZoneId.LocalAiEcosystem &&
                !ZoneCatalog.TryParseSlug("nonexistent-zone", out _));

            // Race-free deterministic offline lock test using isolated sandbox CustomCodexCacheRoot + TestProcessOverride
            // (NEVER invokes ExecuteCandidate against real user Roaming\Antigravity\Cache!)
            string mockCodexRoot = Path.Combine(sandbox, "mock_codex_offline");
            string mockBrowserCache = Path.Combine(mockCodexRoot, "browser-cache");
            Directory.CreateDirectory(mockBrowserCache);
            string mockCacheFile = Path.Combine(mockBrowserCache, "must_survive.bin");
            File.WriteAllText(mockCacheFile, "KEEP");
            File.SetLastWriteTimeUtc(mockCacheFile, DateTime.UtcNow.AddDays(-20));
            try
            {
                SettingsStore.TryUpdateAndSave(s => s.CustomCodexCacheRoot = mockCodexRoot, out _);
                TestProcessOverride = z => new ZoneProcessInfo
                {
                    Zone = z,
                    RunningProcesses = new List<string> { "SimulatedApp" },
                    RunningPids = new List<int> { 999999 }
                };
                var mockOfflineGpt = new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.OfflineCache,
                    ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                    Path = mockBrowserCache,
                    CanSelect = true
                };
                var gptOffOut = ExecuteCandidate(mockOfflineGpt);
                Assert("v341_offline_process_check_isolated_no_real_cache_touch",
                    gptOffOut.Blocked && !gptOffOut.Succeeded && File.Exists(mockCacheFile));
            }
            finally
            {
                TestProcessOverride = null;
                SettingsStore.TryUpdateAndSave(s => s.CustomCodexCacheRoot = "", out _);
            }

            // 3. User whitelist hard-protection round-trip test (strictly inside isolatedSettingsPath!)
            string testWlPath = Path.Combine(sandbox, "__aicleaner_selftest_wl__");
            SettingsStore.AddWhitelist(testWlPath);
            Assert("whitelist_blocks_protected_check", IsProtectedPath(testWlPath));
            Assert("whitelist_blocks_child_path", IsProtectedPath(Path.Combine(testWlPath, "inner.txt")));
            SettingsStore.RemoveWhitelist(testWlPath);
            Assert("whitelist_removed_cleanly", !SettingsStore.IsWhitelisted(testWlPath));

            // 4. Isolated temp fixture with real NTFS Junction + locked file + recent file + old file
            string tempDir = Path.Combine(sandbox, "temp");
            string sentinelDir = Path.Combine(sandbox, "sentinel");
            string juncPath = Path.Combine(tempDir, "junc_sentinel");
        try
        {
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(sentinelDir);
            string sentinelFile = Path.Combine(sentinelDir, "keep.txt");
            File.WriteAllText(sentinelFile, "SAFE");
            File.SetLastWriteTimeUtc(sentinelFile, DateTime.UtcNow.AddDays(-10));

            using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{juncPath}\" \"{sentinelDir}\"")
            { CreateNoWindow = true, UseShellExecute = false }))
            {
                mk?.WaitForExit(5000);
            }

            string oldFile = Path.Combine(tempDir, "old.tmp");
            string newFile = Path.Combine(tempDir, "new.tmp");
            string lockedFile = Path.Combine(tempDir, "locked.tmp");
            File.WriteAllText(oldFile, "old");
            File.WriteAllText(newFile, "new");
            File.WriteAllText(lockedFile, "locked");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-10));
            File.SetLastWriteTimeUtc(newFile, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(lockedFile, DateTime.UtcNow.AddDays(-10));

            using (var lockStream = File.Open(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert("reparse_chain_detects_intermediate_junction", HasReparsePointInChain(Path.Combine(juncPath, "keep.txt")));

                var (_, mapEntries) = InspectTopEntries(tempDir, 20);
                var juncEntry = mapEntries.FirstOrDefault(e => e.Name.Equals("junc_sentinel", StringComparison.OrdinalIgnoreCase));
                Assert("space_map_skips_junction", juncEntry != null && juncEntry.IsReparsePoint && juncEntry.SizeBytes == 0);

                var sw = SweepFiles(tempDir, minAgeDays: 3, doApply: true, pruneEmptySubdirs: true);
                Assert("fixture_old_deleted", !File.Exists(oldFile) && sw.DeletedFiles == 1);
                Assert("fixture_recent_preserved", File.Exists(newFile) && sw.SkippedRecent == 1);
                Assert("fixture_locked_preserved", File.Exists(lockedFile) && sw.SkippedLocked == 1);
                Assert("fixture_junction_and_sentinel_intact", Directory.Exists(juncPath) && File.Exists(sentinelFile) && sw.SkippedJunctions >= 1);
            }

            // 5. P0/P1 regression assertions (portable)
            string uvParent = Path.Combine(LocalApp, "uv");
            Assert("p0_container_ancestor_delete_blocked", IsProtectedForDelete(uvParent));
            var mockParentRecycle = new CleanCandidate
            {
                Zone = ZoneId.GptCodex,
                Tier = CleanTier.RecycleCandidate,
                ActionType = CleanActionType.RecycleDirectoryOrFile,
                Path = uvParent,
                CanSelect = true
            };
            var parentOut = ExecuteCandidate(mockParentRecycle);
            Assert("p0_execute_blocks_container_ancestor_before_recycle", parentOut.Blocked && !parentOut.Succeeded);

            Assert("fail_closed_invalid_path_protected", IsProtectedForDelete(@"C:\") && IsProtectedForDelete("bad\0path") && IsProtectedForDelete(""));

            // Test configurable ExtraWorkspaceRoots & RecycleBatchDirectories per-member allowlist + sibling whitelist
            var origSettings = SettingsStore.Load();
            string syntheticWs = Path.Combine(sandbox, "ws");
            try
            {
                var patched = origSettings.Clone();
                patched.ExtraWorkspaceRoots.Add(syntheticWs);
                SettingsStore.Save(patched);

                Assert("batch_member_scope_validator",
                    IsValidWorkspaceBatchMember(Path.Combine(syntheticWs, @"demo\_tmp")) &&
                    !IsValidWorkspaceBatchMember(Path.Combine(syntheticWs, @"demo\src")) &&
                    !IsValidWorkspaceBatchMember(@"C:\Windows\Temp\_tmp"));

                string sibWl = Path.Combine(syntheticWs, "keep_sibling");
                SettingsStore.AddWhitelist(sibWl);
                var mockBatch = new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.SafeOnline,
                    ActionType = CleanActionType.RecycleBatchDirectories,
                    Path = syntheticWs,
                    BatchPaths = new List<string> { Path.Combine(syntheticWs, @"nonexistent\_tmp") },
                    CanSelect = true
                };
                var batchOut = ExecuteCandidate(mockBatch);
                Assert("batch_not_blocked_by_sibling_whitelist", !batchOut.Blocked && batchOut.Succeeded);
            }
            finally
            {
                SettingsStore.Save(origSettings);
            }

            bool parallelOk = true;
            try
            {
                Parallel.For(0, 40, i =>
                {
                    _ = SettingsStore.IsWhitelisted(Path.Combine(sandbox, $"item_{i}"));
                });
            }
            catch { parallelOk = false; }
            Assert("settings_store_parallel_thread_safety", parallelOk);

            bool cancelOk = false;
            try
            {
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                _ = MeasureDirectory(tempDir, cts.Token);
            }
            catch (OperationCanceledException) { cancelOk = true; }
            Assert("measure_directory_honors_cancellation", cancelOk);

            var inpcCand = new CleanCandidate
            {
                Zone = ZoneId.GptCodex,
                Tier = CleanTier.OfflineCache,
                CanSelect = true,
                IsSelected = true
            };
            var firedProps = new HashSet<string>();
            inpcCand.PropertyChanged += (_, ev) => { if (ev.PropertyName != null) firedProps.Add(ev.PropertyName); };
            inpcCand.ApplyProcessLockState(isRunning: true);
            Assert("candidate_inpc_process_lock_sync",
                !inpcCand.CanSelect && !inpcCand.IsSelected &&
                firedProps.Contains(nameof(CleanCandidate.CanSelect)) &&
                firedProps.Contains(nameof(CleanCandidate.IsSelected)) &&
                firedProps.Contains(nameof(CleanCandidate.TierBadge)) &&
                firedProps.Contains(nameof(CleanCandidate.Reason)) &&
                firedProps.Contains(nameof(CleanCandidate.VerdictImpactText)));

            // 6. v3.0 Claude Code strict read-only fixture (file-history + unknown dir + real NTFS junction -> 0 deletions, 0 traversal!)
            string claudeMock = Path.Combine(sandbox, "mock_claude");
            string claudeHist = Path.Combine(claudeMock, "file-history");
            string claudeUnk = Path.Combine(claudeMock, "custom-unknown");
            string claudeJunc = Path.Combine(claudeMock, "linked_ext");
            Directory.CreateDirectory(claudeHist);
            Directory.CreateDirectory(claudeUnk);
            string histFile = Path.Combine(claudeHist, "old_rev.bak");
            string unkFile = Path.Combine(claudeUnk, "notes.txt");
            File.WriteAllText(histFile, "KEEP-HISTORY");
            File.WriteAllText(unkFile, "KEEP-UNKNOWN");
            File.SetLastWriteTimeUtc(histFile, DateTime.UtcNow.AddDays(-60));
            using (var mk2 = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{claudeJunc}\" \"{sentinelDir}\"")
            { CreateNoWindow = true, UseShellExecute = false }))
            {
                mk2?.WaitForExit(5000);
            }
            try
            {
                var claudeRep = ZoneScanner.ScanClaudeDirectory(claudeMock, new ZoneProcessInfo { Zone = ZoneId.ClaudeCode });
                Assert("claude_fixture_zero_deletable_candidates",
                    claudeRep.Candidates.Count >= 3 &&
                    claudeRep.Candidates.All(c => !c.CanSelect && c.ActionType == CleanActionType.None && c.IsReadOnlyDiagnostic) &&
                    claudeRep.SafeOnlineBytes == 0 && claudeRep.RecycleCandidateBytes == 0);
                var juncCand = claudeRep.Candidates.FirstOrDefault(c => c.Path.Equals(claudeJunc, StringComparison.OrdinalIgnoreCase));
                Assert("claude_fixture_junction_not_traversed",
                    juncCand != null && juncCand.JunctionCount == 1 && juncCand.SizeBytes == 0 &&
                    File.Exists(histFile) && File.Exists(unkFile) && File.Exists(sentinelFile));

                // Even if forced, ExecuteCandidate MUST block any ReadOnlyZone or IsReadOnlyDiagnostic candidate!
                var forcedClaude = new CleanCandidate
                {
                    Zone = ZoneId.ClaudeCode,
                    Tier = CleanTier.SafeOnline,
                    ActionType = CleanActionType.SweepExpiredFiles,
                    Path = claudeHist,
                    CanSelect = true
                };
                var claudeExec = ExecuteCandidate(forcedClaude);
                Assert("claude_readonly_zone_execute_blocked", claudeExec.Blocked && !claudeExec.Succeeded && File.Exists(histFile));

                var forcedRadar = new CleanCandidate
                {
                    Zone = ZoneId.AiToolchains,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.RecycleDirectoryOrFile,
                    IsReadOnlyDiagnostic = true,
                    Path = Path.Combine(LocalApp, @"pnpm\store"),
                    CanSelect = true
                };
                var radarExec = ExecuteCandidate(forcedRadar);
                Assert("readonly_diagnostic_candidate_execute_blocked", radarExec.Blocked && !radarExec.Succeeded && !forcedRadar.CanSelect);

                // Cancelled ZoneScanner reports ScanStatus.Cancelled (never silently Status.Ok with 0 items!)
                using var cancelledCts = new CancellationTokenSource();
                cancelledCts.Cancel();
                var cancelledRep = ZoneScanner.ScanZone(ZoneId.ClaudeCode, null, cancelledCts.Token);
                Assert("cancelled_scan_reports_cancelled_status", cancelledRep.Status == ScanStatus.Cancelled);

                // CLI JSON contract check (in-process on lightweight claude-code zone -> schemaVersion=1.0, valid JSON)
                var (cliCode, cliJson) = CliRunner.ExecuteDryRunInternal(asJson: true, singleZone: ZoneId.ClaudeCode);
                using var doc = JsonDocument.Parse(cliJson);
                Assert("cli_dryrun_json_schema_valid",
                    cliCode == 0 &&
                    doc.RootElement.GetProperty("schemaVersion").GetString() == CliRunner.SchemaVersion &&
                    doc.RootElement.GetProperty("readOnly").GetBoolean() &&
                    doc.RootElement.GetProperty("zones").GetArrayLength() == 1);

                // 7. v3.0 Red-Team P0/P1 Hardening Regression Suite
                // 7A. Executor authorization gate: bypassing scanner with an unauthorized temp folder MUST block with 0 deletions!
                string unauthDir = Path.Combine(sandbox, "unauth_target");
                Directory.CreateDirectory(unauthDir);
                string unauthFile = Path.Combine(unauthDir, "must_survive.tmp");
                File.WriteAllText(unauthFile, "DO-NOT-DELETE");
                File.SetLastWriteTimeUtc(unauthFile, DateTime.UtcNow.AddDays(-30));

                var forgedToolchainCand = new CleanCandidate
                {
                    Zone = ZoneId.AiToolchains,
                    Tier = CleanTier.SafeOnline,
                    ActionType = CleanActionType.SweepExpiredFiles,
                    Path = unauthDir,
                    MinAgeDays = 1,
                    CanSelect = true
                };
                var forgedToolchainOut = ExecuteCandidate(forgedToolchainCand);
                Assert("p0_executor_blocks_unauthorized_ai_toolchains_dir",
                    forgedToolchainOut.Blocked && !forgedToolchainOut.Succeeded && File.Exists(unauthFile));

                var forgedAgRecycle = new CleanCandidate
                {
                    Zone = ZoneId.Antigravity,
                    Tier = CleanTier.RecycleCandidate,
                    ActionType = CleanActionType.RecycleDirectoryOrFile,
                    Path = unauthDir,
                    CanSelect = true
                };
                var forgedAgOut = ExecuteCandidate(forgedAgRecycle);
                Assert("p0_executor_blocks_unauthorized_antigravity_recycle",
                    forgedAgOut.Blocked && !forgedAgOut.Succeeded && File.Exists(unauthFile));

                var crossZoneCand = new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.SafeOnline,
                    ActionType = CleanActionType.SweepExpiredFiles,
                    Path = Path.Combine(UserHome, @".gemini\antigravity\cache"),
                    CanSelect = true
                };
                var crossZoneOut = ExecuteCandidate(crossZoneCand);
                Assert("p0_executor_blocks_cross_zone_path_mismatch", crossZoneOut.Blocked && !crossZoneOut.Succeeded);

                // 7B. ValidateCustomRootPath rejects drive roots, OS dirs, user home, redlines, and junctions
                Assert("p1_validate_custom_root_rejects_dangerous_paths",
                    !ValidateCustomRootPath(@"C:\", out _) &&
                    !ValidateCustomRootPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out _) &&
                    !ValidateCustomRootPath(UserHome, out _) &&
                    !ValidateCustomRootPath(LocalApp, out _) &&
                    !ValidateCustomRootPath(Path.Combine(UserHome, ".claude"), out _) &&
                    !ValidateCustomRootPath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), out _) &&
                    !ValidateCustomRootPath(juncPath, out _) &&
                    ValidateCustomRootPath(unauthDir, out _));

                // 7C. SweepFiles shouldAbort callback stops remaining deletions mid-sweep
                string abortDir = Path.Combine(sandbox, "abort_sweep");
                Directory.CreateDirectory(abortDir);
                string ab1 = Path.Combine(abortDir, "a.tmp");
                string ab2 = Path.Combine(abortDir, "b.tmp");
                File.WriteAllText(ab1, "1");
                File.WriteAllText(ab2, "2");
                File.SetLastWriteTimeUtc(ab1, DateTime.UtcNow.AddDays(-20));
                File.SetLastWriteTimeUtc(ab2, DateTime.UtcNow.AddDays(-20));
                int abortCalls = 0;
                var abSw = SweepFiles(abortDir, minAgeDays: 1, doApply: true, pruneEmptySubdirs: false,
                    shouldAbort: () => ++abortCalls >= 4); // allows initial entry + 1 file, then aborts before 2nd file
                Assert("p1_sweep_abort_callback_stops_remaining_deletes",
                    abSw.AbortedByCallback && abSw.DeletedFiles <= 1 && (File.Exists(ab1) || File.Exists(ab2)));

                // 7D. Claude scanner ancestor-chain junction guard produces explicit 0B diagnostic skip instead of traversing
                var ancestorJuncRep = ZoneScanner.ScanClaudeDirectory(claudeJunc, new ZoneProcessInfo { Zone = ZoneId.ClaudeCode });
                Assert("p1_claude_ancestor_junction_blocked",
                    ancestorJuncRep.Candidates.Count == 1 &&
                    ancestorJuncRep.Candidates[0].IsReadOnlyDiagnostic &&
                    ancestorJuncRep.Candidates[0].JunctionCount == 1 &&
                    ancestorJuncRep.Candidates[0].SizeBytes == 0);

                // 7E. CLI mixed-status priority contract: error > cancelled > partial > ok
                var stErrCan = CliRunner.ComputeOverallStatus(new[]
                {
                    new ZoneScanReport { Status = ScanStatus.Cancelled },
                    new ZoneScanReport { Status = ScanStatus.Error }
                });
                var stCanPar = CliRunner.ComputeOverallStatus(new[]
                {
                    new ZoneScanReport { Status = ScanStatus.Partial },
                    new ZoneScanReport { Status = ScanStatus.Cancelled }
                });
                var stParOk = CliRunner.ComputeOverallStatus(new[]
                {
                    new ZoneScanReport { Status = ScanStatus.Ok },
                    new ZoneScanReport { Status = ScanStatus.Partial }
                });
                var stOk = CliRunner.ComputeOverallStatus(new[] { new ZoneScanReport { Status = ScanStatus.Ok } });
                Assert("p1_cli_mixed_status_priority_error_over_cancelled",
                    stErrCan == ("error", 3) &&
                    stCanPar == ("cancelled", 3) &&
                    stParOk == ("partial", 3) &&
                    stOk == ("ok", 0));

                // 7F. CLI cancellation propagates through ExecuteDryRunInternal -> exit code 3 + status="cancelled"
                var (canCode, canJson) = CliRunner.ExecuteDryRunInternal(asJson: true, singleZone: ZoneId.ClaudeCode, ct: cancelledCts.Token);
                using var canDoc = JsonDocument.Parse(canJson);
                Assert("p1_cli_cancelled_token_returns_exit3",
                    canCode == 3 && canDoc.RootElement.GetProperty("status").GetString() == "cancelled");

                // 8. v3.2 AI IDEs, Local AI / VHDX, Controlled Read-Only Community Packs, i18n & Settings Regression Suite
                Assert("v32_redline_cursor_user_and_vsix",
                    IsProtectedPath(Path.Combine(Roaming, @"Cursor\User\globalStorage\state.vscdb")) &&
                    IsProtectedPath(Path.Combine(Roaming, @"Cursor\User\globalStorage\ext\Cache\foo.bin")) &&
                    IsProtectedPath(Path.Combine(Roaming, @"Cursor\CachedExtensionVSIXs\ms-python.vsix")) &&
                    !IsProtectedPath(Path.Combine(Roaming, @"Cursor\Cache\data_0")));
                Assert("v32_redline_windsurf_trae_auth",
                    IsProtectedPath(Path.Combine(Roaming, @"Windsurf\Network\Cookies")) &&
                    IsProtectedPath(Path.Combine(Roaming, @"Windsurf\CachedExtensionVSIXs\pkg.vsix")) &&
                    IsProtectedPath(Path.Combine(Roaming, @"Trae\User\settings.json")) &&
                    IsProtectedPath(Path.Combine(LocalApp, @"Docker\wsl\disk\docker_data.vhdx")));

                Assert("v32_ai_ide_executor_allows_only_top_level_cache",
                    IsAuthorizedExecutionTarget(new CleanCandidate
                    {
                        Zone = ZoneId.AiIdes,
                        Tier = CleanTier.OfflineCache,
                        ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                        Path = Path.Combine(Roaming, @"Cursor\Cache"),
                        CanSelect = true
                    }, out _) &&
                    !IsAuthorizedExecutionTarget(new CleanCandidate
                    {
                        Zone = ZoneId.AiIdes,
                        Tier = CleanTier.OfflineCache,
                        ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                        Path = Path.Combine(Roaming, @"Cursor\CachedExtensionVSIXs"),
                        CanSelect = true
                    }, out _) &&
                    !IsAuthorizedExecutionTarget(new CleanCandidate
                    {
                        Zone = ZoneId.AiIdes,
                        Tier = CleanTier.OfflineCache,
                        ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                        Path = Path.Combine(Roaming, @"Cursor\User\globalStorage\ext\Cache"),
                        CanSelect = true
                    }, out _));

                var forcedLocalEco = new CleanCandidate
                {
                    Zone = ZoneId.LocalAiEcosystem,
                    Tier = CleanTier.SafeOnline,
                    ActionType = CleanActionType.SweepExpiredFiles,
                    Path = unauthDir,
                    CanSelect = true
                };
                var localEcoOut = ExecuteCandidate(forcedLocalEco);
                Assert("v32_local_ecosystem_readonly_execute_blocked", localEcoOut.Blocked && !localEcoOut.Succeeded && File.Exists(unauthFile));

                // 8B. WSL2/Docker VHDX O(1) read-only fixture
                string vhdxRoot = Path.Combine(sandbox, "Docker", "wsl", "disk");
                Directory.CreateDirectory(vhdxRoot);
                string vhdxFile = Path.Combine(vhdxRoot, "ext4.vhdx");
                File.WriteAllBytes(vhdxFile, new byte[16384]);
                var vhdxHits = ZoneScanner.ScanVhdxFiles(new[] { Path.Combine(sandbox, "Docker", "wsl") });
                Assert("v32_vhdx_readonly_diagnostic_fixture",
                    vhdxHits.Count == 1 &&
                    vhdxHits[0].IsReadOnlyDiagnostic &&
                    !vhdxHits[0].CanSelect &&
                    vhdxHits[0].ActionType == CleanActionType.None &&
                    vhdxHits[0].SizeBytes == 16384 &&
                    File.Exists(vhdxFile));

                // 8C. Controlled Read-Only Community Diagnostic Pack security suite
                Assert("v32_pack_rejects_traversal_unc_and_sensitive_paths",
                    !DiagnosticPackLoader.TryResolveSafePackPath(@"%USERPROFILE%\..\Windows\System32", out _, out _) &&
                    !DiagnosticPackLoader.TryResolveSafePackPath(@"%USERPROFILE%\.ssh", out _, out _) &&
                    !DiagnosticPackLoader.TryResolveSafePackPath(@"%USERPROFILE%\Documents\work", out _, out _) &&
                    !DiagnosticPackLoader.TryResolveSafePackPath(@"%WINDIR%\Temp", out _, out _) &&
                    !DiagnosticPackLoader.TryResolveSafePackPath(@"\\evil-server\share\ai", out _, out _) &&
                    !DiagnosticPackLoader.TryResolveSafePackPath(@"%USERPROFILE%", out _, out _));

                string packDir = Path.Combine(sandbox, "packs");
                Directory.CreateDirectory(packDir);
                // Malicious pack trying mode="delete" MUST be rejected
                File.WriteAllText(Path.Combine(packDir, "bad-delete.json"), """
                {
                  "schemaVersion": "1.0",
                  "packId": "evil",
                  "name": "Evil Pack",
                  "mode": "delete",
                  "entries": [{ "id": "x", "title": "Bad", "pathTemplate": "%LOCALAPPDATA%\\Temp" }]
                }
                """, new UTF8Encoding(false));

                // Valid read-only pack pointing into this isolated sandbox under %LOCALAPPDATA%\Temp\...
                string sandboxRelFromLocalApp = Path.GetRelativePath(LocalApp, vhdxRoot);
                if (!sandboxRelFromLocalApp.StartsWith("..", StringComparison.Ordinal))
                {
                    string escapedRel = sandboxRelFromLocalApp.Replace("\\", "\\\\");
                    File.WriteAllText(Path.Combine(packDir, "good-radar.json"), $$"""
                    {
                      "schemaVersion": "1.0",
                      "packId": "test-radar",
                      "name": "Test Radar",
                      "mode": "read-only",
                      "entries": [
                        { "id": "ok1", "title": "Isolated Radar Dir", "pathTemplate": "%LOCALAPPDATA%\\{{escapedRel}}", "hint": "test" },
                        { "id": "bad1", "title": "Escape", "pathTemplate": "%USERPROFILE%\\..\\Windows" }
                      ]
                    }
                    """, new UTF8Encoding(false));

                    var loadedEntries = DiagnosticPackLoader.LoadValidEntriesFromDirectory(packDir, out var packRejects);
                    var scannedPackCands = DiagnosticPackLoader.ScanPacksInDirectories(new[] { packDir }, out _);
                    Assert("v32_pack_rejects_delete_mode_and_loads_valid_readonly",
                        loadedEntries.Count == 1 &&
                        packRejects.Count >= 2 &&
                        scannedPackCands.Count == 1 &&
                        scannedPackCands[0].IsReadOnlyDiagnostic &&
                        !scannedPackCands[0].CanSelect &&
                        scannedPackCands[0].ActionType == CleanActionType.None &&
                        scannedPackCands[0].SizeBytes >= 16384);
                }
                else
                {
                    // Fallback if %TEMP% is relocated outside %LOCALAPPDATA%: still verify bad-delete pack rejected
                    var loadedEntries = DiagnosticPackLoader.LoadValidEntriesFromDirectory(packDir, out var packRejects);
                    Assert("v32_pack_rejects_delete_mode_and_loads_valid_readonly",
                        loadedEntries.Count == 0 && packRejects.Count >= 1);
                }

                // 8D. i18n dictionary parity & v3.2 settings normalization
                Assert("v32_i18n_loc_zh_en_parity", Loc.VerifyParity());
                // Verify per-IDE process check does not false-trigger when nonexistent/stopped IDE path is passed
                var stoppedIdeCand = new CleanCandidate
                {
                    Zone = ZoneId.AiIdes,
                    Tier = CleanTier.OfflineCache,
                    ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                    Path = Path.Combine(Roaming, @"Windsurf\Cache"),
                    ProcessOwnerTag = "Windsurf",
                    CanSelect = true
                };
                bool windsurfActuallyRunning = allProcs[ZoneId.AiIdes].RunningProcesses.Any(p => p.Equals("Windsurf", StringComparison.OrdinalIgnoreCase));
                Assert("v32_per_ide_process_check_matches_live_state",
                    IsOfflineTargetProcessRunning(stoppedIdeCand, out _) == windsurfActuallyRunning);

                var origSetV32 = SettingsStore.Load();
                try
                {
                    // Regression for P0 Bugfix: CustomCodexCacheRoot MUST NOT be self-blocked by its own internal runtimes/staging redline,
                    // and a parent ExtraWorkspaceRoot containing inner ExtraProtectedSubtrees MUST remain valid while protecting the inner dir!
                    string codexCustomTest = Path.Combine(sandbox, "custom_codex_cache");
                    string wsWithInnerProt = Path.Combine(sandbox, "ws_parent");
                    string innerProtDir = Path.Combine(wsWithInnerProt, "keep_core");
                    Directory.CreateDirectory(Path.Combine(codexCustomTest, "temp"));
                    Directory.CreateDirectory(Path.Combine(codexCustomTest, "runtimes"));
                    Directory.CreateDirectory(innerProtDir);

                    var probe = origSetV32.Clone();
                    probe.UiLanguage = "fr-FR"; // unsupported -> must normalize to zh-CN
                    probe.LowSpaceAlertThresholdGB = 9999; // out of range -> must clamp to 200
                    probe.EnableTrayLowSpaceAlert = false;
                    probe.CustomCodexCacheRoot = codexCustomTest;
                    probe.ExtraWorkspaceRoots.Add(wsWithInnerProt);
                    probe.ExtraProtectedSubtrees.Add(innerProtDir);
                    SettingsStore.Save(probe);
                    var reloaded = SettingsStore.Load();
                    Assert("v32_settings_i18n_and_tray_normalization",
                        reloaded.UiLanguage == "zh-CN" &&
                        reloaded.LowSpaceAlertThresholdGB == 200 &&
                        !reloaded.EnableTrayLowSpaceAlert);
                    Assert("bugfix_custom_codex_root_not_self_blocked_by_runtimes",
                        ValidateCustomRootPath(codexCustomTest, out _) &&
                        IsProtectedForDelete(Path.Combine(codexCustomTest, "runtimes")) &&
                        IsAuthorizedExecutionTarget(new CleanCandidate
                        {
                            Zone = ZoneId.GptCodex,
                            Tier = CleanTier.SafeOnline,
                            ActionType = CleanActionType.SweepExpiredFiles,
                            Path = Path.Combine(codexCustomTest, "temp"),
                            CanSelect = true
                        }, out _));
                    Assert("bugfix_workspace_root_with_inner_protected_subdir_allowed",
                        ValidateCustomRootPath(wsWithInnerProt, out _) &&
                        !ValidateCustomRootPath(innerProtDir, out _) &&
                        IsProtectedForDelete(innerProtDir));

                    // 9. v3.2.1 Three-Tier Auto-Discovered Junction Target Contract + Fast MeasureDirectory Accuracy
                    string juncParentRoot = Path.Combine(sandbox, "codex_parent_with_junc");
                    string juncStagingTarget = Path.Combine(juncParentRoot, "plugin-staging");
                    string juncStagingTemp = Path.Combine(juncParentRoot, "temp");
                    Directory.CreateDirectory(juncStagingTarget);
                    Directory.CreateDirectory(juncStagingTemp);
                    string stagingKeep = Path.Combine(juncStagingTarget, "keep.dat");
                    File.WriteAllBytes(stagingKeep, new byte[2048]);
                    try
                    {
                        TestExtraAutoJunctionTargets = new[] { NormalizePath(juncStagingTarget) };
                        var probe2 = probe.Clone();
                        probe2.CustomCodexCacheRoot = juncParentRoot;
                        SettingsStore.Save(probe2);

                        // Contract 1: parent root ALLOWED for config & traversal; junction target REJECTED as root & traversal;
                        // Contract 2: BOTH parent root and junction target HARD-PROTECTED against whole-dir deletion!
                        Assert("v321_auto_junction_target_three_tier_contract",
                            ValidateCustomRootPath(juncParentRoot, out _) &&
                            !IsProtectedForTraversal(juncParentRoot) &&
                            IsProtectedForTraversal(juncStagingTarget) &&
                            !ValidateCustomRootPath(juncStagingTarget, out _) &&
                            IsProtectedForDelete(juncParentRoot) &&
                            IsProtectedForDelete(juncStagingTarget));

                        // Whole-directory recycle on parent or junction target MUST be blocked by ExecuteCandidate!
                        var wholeParentAttempt = ExecuteCandidate(new CleanCandidate
                        {
                            Zone = ZoneId.GptCodex,
                            Tier = CleanTier.RecycleCandidate,
                            ActionType = CleanActionType.RecycleDirectoryOrFile,
                            Path = juncParentRoot,
                            CanSelect = true
                        });
                        var wholeTargetAttempt = ExecuteCandidate(new CleanCandidate
                        {
                            Zone = ZoneId.GptCodex,
                            Tier = CleanTier.RecycleCandidate,
                            ActionType = CleanActionType.RecycleDirectoryOrFile,
                            Path = juncStagingTarget,
                            CanSelect = true
                        });
                        Assert("v321_executor_blocks_parent_and_auto_junction_whole_delete",
                            wholeParentAttempt.Blocked && !wholeParentAttempt.Succeeded &&
                            wholeTargetAttempt.Blocked && !wholeTargetAttempt.Succeeded &&
                            File.Exists(stagingKeep));
                    }
                    finally
                    {
                        TestExtraAutoJunctionTargets = null;
                    }

                    // Fast FileSystemEnumerable MeasureDirectory exact byte accuracy + junction skip check
                    var fastStats = MeasureDirectory(tempDir);
                    Assert("v321_fast_measure_exact_and_skips_junction",
                        fastStats.JunctionCount >= 1 && fastStats.FileCount >= 2 && fastStats.TotalBytes > 0);

                    // === v3.3.0 Regression Tests ===
                    // 1. NuGet HTTP v3-cache & go-build authorized in AiToolchains; Bun / PyTorch / Cargo / Gradle / NuGet packages strictly blocked
                    Assert("v330_toolchains_allows_nuget_v3_and_gobuild_only",
                        IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, @"NuGet\v3-cache") }, out _) &&
                        IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, "go-build") }, out _));

                    Assert("v330_toolchains_blocks_bun_pytorch_cargo_gradle_nuget_pkgs",
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(UserHome, @".bun\install\cache") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(UserHome, @".cache\torch") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(UserHome, @".cargo\registry") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(UserHome, @".gradle\caches") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.AiToolchains, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(UserHome, @".nuget\packages") }, out _));

                    // 2. Claude Desktop vm_bundles strictly read-only (never deletable by executor)
                    Assert("v330_claude_desktop_vm_bundles_strictly_readonly",
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.ClaudeCode, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(Roaming, @"Claude\vm_bundles") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.ClaudeCode, ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton, Path = Path.Combine(Roaming, @"Claude\Cache") }, out _));

                    // 3. Squarified Treemap pure math: area preservation, positive bounds, non-positive filtering, zero container safety
                    var tmRects = TreemapControl.ComputeSquarifiedRects(new[] { 600.0, 250.0, 100.0, 50.0, 0.0, -10.0 }, new System.Windows.Rect(0, 0, 800, 400));
                    double tmSumArea = tmRects.Where(r => !r.IsEmpty).Sum(r => r.Width * r.Height);
                    var tmEmpty = TreemapControl.ComputeSquarifiedRects(new[] { 100.0 }, new System.Windows.Rect(0, 0, 0, 0));
                    Assert("v330_treemap_squarified_area_and_edge_cases",
                        tmRects.Length == 6 &&
                        Math.Abs(tmSumArea - (800.0 * 400.0)) < 1.0 &&
                        tmRects[4].IsEmpty && tmRects[5].IsEmpty &&
                        tmEmpty.Length == 1 && tmEmpty[0].IsEmpty);

                    // 4. Dropped folder validator rejects UNC, device paths, wildcards before touching filesystem; accepts valid local folder
                    Assert("v330_drop_folder_blocks_unc_and_device_paths_before_io",
                        !TryValidateLocalDroppedFolder(@"\\127.0.0.1\c$\Windows", out _, out _) &&
                        !TryValidateLocalDroppedFolder(@"\\?\C:\Windows", out _, out _) &&
                        !TryValidateLocalDroppedFolder(@"C:\foo*\bar", out _, out _) &&
                        TryValidateLocalDroppedFolder(tempDir, out var validDropNorm, out _) &&
                        validDropNorm.Equals(tempDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

                    // 5. Transactional settings import rejects hostile root / bad threshold without mutating active settings; accepts clean backup
                    string badImportPath = Path.Combine(sandbox, "hostile-settings.json");
                    File.WriteAllText(badImportPath, "{\"TempMinAgeDays\":3,\"WorkspaceMinSizeMB\":200,\"WorkspaceMinAgeDays\":7,\"LowSpaceAlertThresholdGB\":30,\"CustomCodexCacheRoot\":\"C:\\\\Windows\"}", new UTF8Encoding(false));
                    string badRangePath = Path.Combine(sandbox, "badrange-settings.json");
                    File.WriteAllText(badRangePath, "{\"TempMinAgeDays\":0,\"WorkspaceMinSizeMB\":200,\"WorkspaceMinAgeDays\":7,\"LowSpaceAlertThresholdGB\":30}", new UTF8Encoding(false));
                    string goodExportPath = Path.Combine(sandbox, "valid-settings.json");
                    SettingsStore.ExportToFile(goodExportPath);
                    Assert("v330_settings_import_rejects_hostile_root_and_accepts_valid",
                        !SettingsStore.TryImportFromFile(badImportPath, out _, commit: false) &&
                        !SettingsStore.TryImportFromFile(badRangePath, out _, commit: false) &&
                        SettingsStore.TryImportFromFile(goodExportPath, out _, commit: false));

                    // 6. UpdateCheckService semver comparison & pinned GitHub release URL construction
                    bool cmpUp = UpdateCheckService.TryCompareVersions("v3.3.0", "v3.4.0", out bool hasUp1, out string norm1);
                    bool cmpSame = UpdateCheckService.TryCompareVersions("v3.3.0", "v3.3.0", out bool hasUp2, out _);
                    bool cmpBad = UpdateCheckService.TryCompareVersions("v3.3.0", "javascript:alert(1)", out _, out _);
                    string pinnedUrl = UpdateCheckService.BuildPinnedReleaseTagUrl("v3.4.0");
                    Assert("v330_update_semver_compare_and_pinned_url",
                        cmpUp && hasUp1 && norm1 == "v3.4.0" &&
                        cmpSame && !hasUp2 && !cmpBad &&
                        pinnedUrl == "https://github.com/wwd177/ai-cleaner/releases/tag/v3.4.0");

                    // 7. Theme normalization + bilingual 1:1 key parity after v3.3.0 keys added
                    Assert("v330_theme_normalization_and_loc_parity",
                        ThemeManager.NormalizeTheme("DARK") == "dark" &&
                        ThemeManager.NormalizeTheme("unknown") == "light" &&
                        Loc.VerifyParity());

                    // === v3.4.0 C-Drive & Multi-Drive Smart Audit Regression Tests ===
                    // 1. P0 Red-Team Counterexample: redirected %TEMP% pointing to arbitrary project folder with old files MUST be blocked!
                    string fakeEnvTemp = Path.Combine(sandbox, "redirected-env-temp");
                    Directory.CreateDirectory(fakeEnvTemp);
                    string oldSrcFile = Path.Combine(fakeEnvTemp, "important_old_source.cs");
                    File.WriteAllText(oldSrcFile, "keep me safe");
                    File.SetLastWriteTimeUtc(oldSrcFile, DateTime.UtcNow.AddDays(-60));
                    var poisonedTempAttempt = ExecuteCandidate(new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = CleanTier.SafeOnline,
                        ActionType = CleanActionType.SweepExpiredFiles,
                        Path = fakeEnvTemp,
                        MinAgeDays = 3,
                        CanSelect = true
                    });
                    Assert("v340_system_drives_blocks_env_temp_poisoning",
                        poisonedTempAttempt.Blocked && !poisonedTempAttempt.Succeeded && File.Exists(oldSrcFile));

                    // 2. OS Caution items (WinSxS, Installer, Package Cache, hiberfil.sys, pagefile.sys, drive root) strictly blocked
                    bool blkWinSxS = ExecuteCandidate(new CleanCandidate { Zone = ZoneId.SystemDrives, Tier = CleanTier.RecycleCandidate, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(WindowsDir, "WinSxS"), CanSelect = true }).Blocked;
                    bool blkInstaller = ExecuteCandidate(new CleanCandidate { Zone = ZoneId.SystemDrives, Tier = CleanTier.RecycleCandidate, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(WindowsDir, "Installer"), CanSelect = true }).Blocked;
                    bool blkPkgCache = ExecuteCandidate(new CleanCandidate { Zone = ZoneId.SystemDrives, Tier = CleanTier.RecycleCandidate, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(ProgramDataDir, "Package Cache"), CanSelect = true }).Blocked;
                    bool blkHiber = ExecuteCandidate(new CleanCandidate { Zone = ZoneId.SystemDrives, Tier = CleanTier.RecycleCandidate, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(SystemDriveRoot, "hiberfil.sys"), CanSelect = true }).Blocked;
                    bool blkRoot = ExecuteCandidate(new CleanCandidate { Zone = ZoneId.SystemDrives, Tier = CleanTier.RecycleCandidate, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = SystemDriveRoot, CanSelect = true }).Blocked;
                    Assert("v340_system_drives_blocks_caution_and_os_folders",
                        blkWinSxS && blkInstaller && blkPkgCache && blkHiber && blkRoot);

                    // 3. Trusted user caches authorized in SystemDrives; arbitrary AppData paths rejected
                    Assert("v340_system_drives_allows_only_trusted_user_caches",
                        IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, "Temp") }, out _) &&
                        IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, "D3DSCache") }, out _) &&
                        IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, @"NVIDIA\DXCache") }, out _) &&
                        IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, "CrashDumps") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.SweepExpiredFiles, Path = Path.Combine(LocalApp, "Microsoft") }, out _));

                    // 4. Downloads gate blocks whole Downloads folder, subdirectories, and non-installer docs
                    string dlFolder = GetDownloadsFolderPath();
                    Assert("v340_downloads_blocks_whole_folder_subdirs_and_docs",
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = dlFolder }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(dlFolder, "report.pdf") }, out _) &&
                        !IsAuthorizedExecutionTarget(new CleanCandidate { Zone = ZoneId.SystemDrives, ActionType = CleanActionType.RecycleDirectoryOrFile, Path = Path.Combine(dlFolder, "sub", "setup.msi") }, out _));

                    // 5. Marker-gated build artifacts: *.csproj -> bin MUST be blocked; *.csproj -> obj with project.assets.json & package.json -> node_modules allowed ONLY inside authorized ExtraWorkspaceRoot
                    string wsDemo = Path.Combine(sandbox, "ws-marker-test");
                    string dotNetProj = Path.Combine(wsDemo, "MyApp");
                    string dotNetBin = Path.Combine(dotNetProj, "bin");
                    string dotNetObj = Path.Combine(dotNetProj, "obj");
                    string nodeProj = Path.Combine(wsDemo, "WebApp");
                    string nodeMods = Path.Combine(nodeProj, "node_modules");
                    Directory.CreateDirectory(dotNetBin);
                    Directory.CreateDirectory(dotNetObj);
                    Directory.CreateDirectory(nodeMods);
                    File.WriteAllText(Path.Combine(dotNetProj, "MyApp.csproj"), "<Project/>");
                    File.WriteAllText(Path.Combine(dotNetObj, "project.assets.json"), "{}");
                    File.WriteAllText(Path.Combine(nodeProj, "package.json"), "{}");
                    var probeMarker = origSetV32.Clone();
                    probeMarker.ExtraWorkspaceRoots = new List<string> { wsDemo };
                    SettingsStore.Save(probeMarker);
                    try
                    {
                        bool binBlocked = !IsAuthorizedMarkerGatedBuildArtifact(dotNetBin, out _);
                        bool objAllowed = IsAuthorizedMarkerGatedBuildArtifact(dotNetObj, out var s1) && s1 == ".NET MSBuild";
                        bool nmAllowed = IsAuthorizedMarkerGatedBuildArtifact(nodeMods, out var s2) && s2 == "Node.js";
                        // Remove project.assets.json -> obj must immediately be rejected!
                        File.Delete(Path.Combine(dotNetObj, "project.assets.json"));
                        bool objWithoutAssetsBlocked = !IsAuthorizedMarkerGatedBuildArtifact(dotNetObj, out _);
                        Assert("v340_marker_gated_build_artifact_blocks_csproj_bin_allows_obj_with_assets",
                            binBlocked && objAllowed && nmAllowed && objWithoutAssetsBlocked);
                    }
                    finally
                    {
                        SettingsStore.Save(origSetV32);
                    }

                    // 6. O(1) hidden system file metadata probe distinguishes existing file vs missing file
                    string probeOk = TryQueryHiddenSystemFileSize(oldSrcFile, out long okBytes);
                    string probeMiss = TryQueryHiddenSystemFileSize(Path.Combine(sandbox, "nonexistent-hiber.sys"), out long missBytes);
                    Assert("v340_hidden_system_file_probe_distinguishes_missing_vs_ok",
                        probeOk == "ok" && okBytes > 0 && probeMiss == "missing" && missBytes == 0);

                    // 7. IsCautionAlert candidate can NEVER be selected or executed even if caller forces CanSelect/IsSelected
                    var cautionCand = new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.RecycleDirectoryOrFile,
                        Path = Path.Combine(WindowsDir, "WinSxS"),
                        IsCautionAlert = true,
                        CanSelect = true,
                        IsSelected = true
                    };
                    var cautionExec = ExecuteCandidate(cautionCand);
                    Assert("v340_caution_alert_cannot_be_selected_even_if_forced",
                        !cautionCand.CanSelect && !cautionCand.IsSelected && cautionExec.Blocked && !cautionExec.Succeeded);

                    // 8. All 8 zones registered, system-drives slug resolves, and bilingual parity holds
                    Assert("v340_8_zones_registered_and_loc_parity",
                        ZoneCatalog.All.Count == 8 &&
                        ZoneCatalog.TryParseSlug("system-drives", out var parsedSys) && parsedSys == ZoneId.SystemDrives &&
                        Loc.VerifyParity());

                    // === v3.4.1 Deep Audit Security Hardening Regression Suite ===
                    // 1. P0 Antigravity .gemini\antigravity\scratch MUST NEVER be authorized or executed by SweepExpiredFiles / One-Click Green
                    string agScratchDir = Path.Combine(UserHome, @".gemini\antigravity\scratch");
                    var scratchSweepCand = new CleanCandidate
                    {
                        Zone = ZoneId.Antigravity,
                        Tier = CleanTier.SafeOnline,
                        ActionType = CleanActionType.SweepExpiredFiles,
                        Path = agScratchDir,
                        MinAgeDays = 7,
                        CanSelect = true
                    };
                    var scratchSweepOut = ExecuteCandidate(scratchSweepCand);
                    Assert("v341_p0_antigravity_scratch_hard_redline_and_not_authorized",
                        IsProtectedPath(agScratchDir) &&
                        !IsAuthorizedExecutionTarget(scratchSweepCand, out _) &&
                        scratchSweepOut.Blocked && !scratchSweepOut.Succeeded);

                    // 2. Importing a dry-run JSON scan report MUST be rejected and MUST preserve existing whitelist!
                    string wlPreserveTarget = Path.Combine(sandbox, "must_keep_wl_item");
                    SettingsStore.AddWhitelist(wlPreserveTarget);
                    string fakeReportFile = Path.Combine(sandbox, "v341-dryrun-report.json");
                    File.WriteAllText(fakeReportFile, cliJson, new UTF8Encoding(false));
                    bool importedScanReport = SettingsStore.TryImportFromFile(fakeReportFile, out _, commit: true);
                    string arbitraryJsonFile = Path.Combine(sandbox, "random.json");
                    File.WriteAllText(arbitraryJsonFile, "{\"foo\":123,\"bar\":\"baz\"}", new UTF8Encoding(false));
                    bool importedRandom = SettingsStore.TryImportFromFile(arbitraryJsonFile, out _, commit: true);
                    Assert("v341_import_rejects_dryrun_scan_report_and_preserves_whitelist",
                        !importedScanReport && !importedRandom && SettingsStore.IsWhitelisted(wlPreserveTarget));

                    // 3. Cross-process atomic read-modify-write preserves external whitelist edits when toggling theme!
                    string extWl = Path.Combine(sandbox, "added_by_other_process");
                    var rawDisk = JsonSerializer.Deserialize<CleanerSettings>(File.ReadAllText(isolatedSettingsPath, Encoding.UTF8))!;
                    rawDisk.WhitelistedPaths.Add(extWl);
                    File.WriteAllText(isolatedSettingsPath, JsonSerializer.Serialize(rawDisk), new UTF8Encoding(false));
                    bool themeSaved = SettingsStore.TryUpdateAndSave(s => s.UiTheme = "dark", out _);
                    var afterTheme = SettingsStore.ReloadFromDisk();
                    Assert("v341_cross_process_update_and_save_preserves_external_whitelist",
                        themeSaved && afterTheme.UiTheme == "dark" && SettingsStore.IsWhitelisted(extWl));

                    // 4. Whole-directory recycle MUST inspect descendants and block nested Electron Partition storage & ComfyUI projects!
                    string wsDescRoot = Path.Combine(sandbox, "ws_desc_guard");
                    string projWithElectron = Path.Combine(wsDescRoot, "old_electron_work");
                    string nestedLocalStorage = Path.Combine(projWithElectron, @"Partitions\hub\Local Storage");
                    string projWithComfy = Path.Combine(wsDescRoot, "old_ai_bundle");
                    string nestedComfy = Path.Combine(projWithComfy, @"ComfyUI\models");
                    Directory.CreateDirectory(nestedLocalStorage);
                    Directory.CreateDirectory(nestedComfy);
                    string elecFile = Path.Combine(nestedLocalStorage, "leveldb.ldb");
                    string comfyFile = Path.Combine(nestedComfy, "checkpoint.safetensors");
                    File.WriteAllText(elecFile, "AUTH-DATA");
                    File.WriteAllText(comfyFile, "WEIGHTS");
                    File.SetLastWriteTimeUtc(elecFile, DateTime.UtcNow.AddDays(-30));
                    File.SetLastWriteTimeUtc(comfyFile, DateTime.UtcNow.AddDays(-30));
                    SettingsStore.TryUpdateAndSave(s => s.ExtraWorkspaceRoots = new List<string> { wsDescRoot }, out _);
                    var elecStats = MeasureDirectory(projWithElectron, checkProtectedDescendants: true);
                    var comfyStats = MeasureDirectory(projWithComfy, checkProtectedDescendants: true);
                    var elecExec = ExecuteCandidate(new CleanCandidate
                    {
                        Zone = ZoneId.GptCodex,
                        Tier = CleanTier.RecycleCandidate,
                        ActionType = CleanActionType.RecycleDirectoryOrFile,
                        Path = projWithElectron,
                        CanSelect = true
                    });
                    var comfyExec = ExecuteCandidate(new CleanCandidate
                    {
                        Zone = ZoneId.GptCodex,
                        Tier = CleanTier.RecycleCandidate,
                        ActionType = CleanActionType.RecycleDirectoryOrFile,
                        Path = projWithComfy,
                        CanSelect = true
                    });
                    Assert("v341_whole_dir_recycle_blocks_protected_electron_and_comfyui_descendants",
                        elecStats.ProtectedDescendantCount > 0 && comfyStats.ProtectedDescendantCount > 0 &&
                        elecExec.Blocked && !elecExec.Succeeded && File.Exists(elecFile) &&
                        comfyExec.Blocked && !comfyExec.Succeeded && File.Exists(comfyFile));

                    // 5. MeasureRecycleExpiredChildrenPreview matches RecycleExpiredChildren 1:1 (skips recent updater & mixed-age subdir)
                    string previewTestRoot = Path.Combine(sandbox, "preview_align");
                    string mixedSub = Path.Combine(previewTestRoot, "mixed_group");
                    string oldSub = Path.Combine(previewTestRoot, "old_group");
                    Directory.CreateDirectory(mixedSub);
                    Directory.CreateDirectory(oldSub);
                    string mixedOld = Path.Combine(mixedSub, "old.png");
                    string mixedNew = Path.Combine(mixedSub, "new.png");
                    string oldGroupFile = Path.Combine(oldSub, "old2.png");
                    string freshUpdater = Path.Combine(previewTestRoot, "setup_new.exe");
                    File.WriteAllBytes(mixedOld, new byte[4096]);
                    File.WriteAllBytes(mixedNew, new byte[2048]);
                    File.WriteAllBytes(oldGroupFile, new byte[8192]);
                    File.WriteAllBytes(freshUpdater, new byte[4096]);
                    File.SetLastWriteTimeUtc(mixedOld, DateTime.UtcNow.AddDays(-30));
                    File.SetLastWriteTimeUtc(mixedNew, DateTime.UtcNow.AddHours(-2));
                    File.SetLastWriteTimeUtc(oldGroupFile, DateTime.UtcNow.AddDays(-30));
                    Directory.SetLastWriteTimeUtc(oldSub, DateTime.UtcNow.AddDays(-30));
                    File.SetLastWriteTimeUtc(freshUpdater, DateTime.UtcNow.AddHours(-2));
                    var alignedPreview = MeasureRecycleExpiredChildrenPreview(previewTestRoot, minAgeDays: 14);
                    Assert("v341_recycle_preview_matches_executor_mixed_age_and_updater_floor",
                        alignedPreview.EligibleBytes == 8192 && alignedPreview.EligibleFiles == 1 && alignedPreview.SkippedRecent >= 2);

                    // 6. Fine-grained child whitelist protects ONLY the whitelisted file without locking the whole cache container!
                    string fineCacheDir = Path.Combine(sandbox, "fine_cache");
                    Directory.CreateDirectory(fineCacheDir);
                    string keepChild = Path.Combine(fineCacheDir, "keep_me.dat");
                    string sweepChild = Path.Combine(fineCacheDir, "expired.dat");
                    File.WriteAllBytes(keepChild, new byte[1024]);
                    File.WriteAllBytes(sweepChild, new byte[2048]);
                    File.SetLastWriteTimeUtc(keepChild, DateTime.UtcNow.AddDays(-20));
                    File.SetLastWriteTimeUtc(sweepChild, DateTime.UtcNow.AddDays(-20));
                    SettingsStore.AddWhitelist(keepChild);
                    bool containerNotLocked = !SettingsStore.IsWhitelisted(fineCacheDir, protectAncestors: false);
                    var fineSw = SweepFiles(fineCacheDir, minAgeDays: 3, doApply: true, pruneEmptySubdirs: false);
                    Assert("v341_child_whitelist_does_not_lock_parent_cache_container",
                        containerNotLocked && File.Exists(keepChild) && !File.Exists(sweepChild) &&
                        fineSw.DeletedFiles == 1 && fineSw.SkippedProtected >= 1);

                    // 7. SpaceMapInspectResult honestly flags missing folders and NTFS junctions as Inaccessible (never 0 B / 0 items lie)
                    var smMissing = InspectTopEntriesDetailed(Path.Combine(sandbox, "does_not_exist_xyz"));
                    var smJunc = InspectTopEntriesDetailed(juncPath);
                    Assert("v341_space_map_reports_inaccessible_missing_and_junction_honestly",
                        smMissing.Inaccessible && !smMissing.Exists && !string.IsNullOrEmpty(smMissing.ErrorMessage) &&
                        smJunc.Inaccessible && smJunc.IsReparsePoint && !string.IsNullOrEmpty(smJunc.ErrorMessage));

                    // 8. Misspelled/unknown CLI arguments stay in CLI mode and return exit code 2 (never launch GUI!)
                    Assert("v341_cli_unknown_flag_routes_to_cli_and_returns_exit2",
                        CliRunner.IsCliInvocation(new[] { "--dryrun" }) &&
                        CliRunner.IsCliInvocation(new[] { "--unknown-flag" }) &&
                        !CliRunner.IsCliInvocation(Array.Empty<string>()) &&
                        !CliRunner.IsCliInvocation(new[] { "--qa-capture", sandbox }) &&
                        CliRunner.Run(new[] { "--dryrun" }) == 2);

                    // 9. Monotonic cumulative freed vs recycled accounting
                    SettingsStore.RecordCumulativeTotals(4096, 8192);
                    SettingsStore.RecordCumulativeTotals(1024, 2048);
                    var cumTotals = SettingsStore.GetCumulativeTotals();
                    Assert("v341_cumulative_totals_monotonic_and_separates_recycled",
                        cumTotals.CumulativeFreedBytes >= 5120 && cumTotals.CumulativeRecycledBytes >= 10240);

                    // 10. Corrupted settings.json triggers Fail-Closed lock, refuses silent overwrite, blocks ExecuteCandidate, and backs up on reset!
                    File.WriteAllText(isolatedSettingsPath, "{ corrupted_json_without_end", new UTF8Encoding(false));
                    _ = SettingsStore.ReloadFromDisk();
                    bool detectedCorrupt = SettingsStore.IsSettingsCorrupted;
                    bool refusedSilentSave = !SettingsStore.TryUpdateAndSave(s => s.UiTheme = "light", out _);
                    var blockedWhenCorrupt = ExecuteCandidate(new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = CleanTier.SafeOnline,
                        ActionType = CleanActionType.SweepExpiredFiles,
                        Path = Path.Combine(LocalApp, "Temp"),
                        CanSelect = true
                    });
                    bool resetOk = SettingsStore.TryBackupAndResetCorruptedSettings(out var corruptBak, out _);
                    Assert("v341_corrupted_settings_fail_closed_blocks_execution_and_no_overwrite",
                        detectedCorrupt && refusedSilentSave &&
                        blockedWhenCorrupt.Blocked && !blockedWhenCorrupt.Succeeded &&
                        resetOk && !string.IsNullOrEmpty(corruptBak) && File.Exists(corruptBak) &&
                        !SettingsStore.IsSettingsCorrupted);
                }
                finally
                {
                    SettingsStore.Save(origSetV32);
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(claudeJunc))
                    {
                        using var rm2 = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{claudeJunc}\"")
                        { CreateNoWindow = true, UseShellExecute = false });
                        rm2?.WaitForExit(5000);
                    }
                }
                catch { }
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(juncPath))
                {
                    using var rm = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{juncPath}\"")
                    { CreateNoWindow = true, UseShellExecute = false });
                    rm?.WaitForExit(5000);
                }
                if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
            }
            catch { }
        }
        } // end EnterIsolatedTestScope

        // Final proof: real %LOCALAPPDATA%\AICleaner\settings.json was NEVER touched by --self-test!
        bool realSettingsExistedAfter = File.Exists(realSettingsPath);
        DateTime realSettingsMtimeAfter = realSettingsExistedAfter ? File.GetLastWriteTimeUtc(realSettingsPath) : DateTime.MinValue;
        long realSettingsLenAfter = realSettingsExistedAfter ? new FileInfo(realSettingsPath).Length : -1;
        Assert("v341_selftest_never_touches_real_user_settings_json",
            realSettingsExistedBefore == realSettingsExistedAfter &&
            realSettingsMtimeBefore == realSettingsMtimeAfter &&
            realSettingsLenBefore == realSettingsLenAfter);

        return (allPass, lines);
    }
}
