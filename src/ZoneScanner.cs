using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AICleaner;

public static class ZoneScanner
{
    private static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string LocalApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly Regex HighConfidenceRegex = new(
        @"^(clean-windows|e2e-isolated-.*|fixtures-.*|native-e2e-.*|stage-qa.*|build-tmp.*|tmp-stage.*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ZoneScanReport ScanZone(ZoneId zone, ZoneProcessInfo? preloadedProc = null, CancellationToken ct = default,
        bool codexTempOnly = false, bool useDefaultCodexTemp = false)
    {
        var sw = Stopwatch.StartNew();
        var proc = preloadedProc ?? SafetyGuard.GetZoneProcesses(zone);
        var def = ZoneCatalog.Get(zone);
        try
        {
            ct.ThrowIfCancellationRequested();
            var capturedAt = DateTime.UtcNow;
            string? revision = null;
            string? policyError = null;
            try { revision = SettingsStore.GetCleanupPolicyRevision(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { policyError = ex.Message; }
            var settings = SettingsStore.Load();
            var report = zone switch
            {
                ZoneId.Antigravity => ScanAntigravity(settings, proc, ct),
                ZoneId.GptCodex => ScanGptCodex(settings, proc, ct, codexTempOnly, useDefaultCodexTemp),
                ZoneId.DeepSeekHarness => ScanDeepSeekHarness(settings, proc, ct),
                ZoneId.ClaudeCode => ScanClaudeCode(proc, ct),
                ZoneId.AiToolchains => ScanAiToolchains(settings, proc, ct),
                ZoneId.AiIdes => ScanAiIdes(proc, ct),
                ZoneId.LocalAiEcosystem => ScanLocalAiEcosystem(settings, proc, ct),
                ZoneId.SystemDrives => ScanSystemDrives(settings, proc, ct),
                _ => new ZoneScanReport { Zone = zone, ProcessInfo = proc }
            };
            foreach (var item in report.Candidates.Where(x => x.ActionType != CleanActionType.None &&
                         (x.CanSelect || x.Tier == CleanTier.OfflineCache)))
            {
                string reason = $"无法验证当前清理策略：{policyError}";
                if (revision != null && CleanupExecutionPlan.TryFreeze(item, settings, capturedAt, ct, out reason, scanRevision: revision)) continue;
                item.CanSelect = false;
                item.IsRecommended = false;
                item.Tier = CleanTier.ProtectedSkipped;
                item.ActionType = CleanActionType.None;
                item.Reason = item.ScanSkippedReasons.Count == 0 ? reason :
                    $"{reason} ({CleanupExecutionPlan.DescribeSkips(item.ScanSkippedReasons)})";
            }
            if (policyError != null)
            {
                report.ErrorMessage = policyError;
                report.IoErrorCount++;
            }
            sw.Stop();
            report.ElapsedMs = sw.ElapsedMilliseconds;
            report.IsDetected = def.DetectInstalled() || report.Candidates.Count > 0;
            report.Status = ct.IsCancellationRequested
                ? ScanStatus.Cancelled
                : ((report.AccessDeniedCount > 0 || report.IoErrorCount > 0) ? ScanStatus.Partial : ScanStatus.Ok);
            return report;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new ZoneScanReport
            {
                Zone = zone,
                ProcessInfo = proc,
                IsDetected = def.DetectInstalled(),
                Status = ScanStatus.Cancelled,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ZoneScanReport
            {
                Zone = zone,
                ProcessInfo = proc,
                IsDetected = def.DetectInstalled(),
                Status = ScanStatus.Error,
                ErrorMessage = ex.Message,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
    }

    private static ZoneScanReport ScanAntigravity(CleanerSettings settings, ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = new ZoneScanReport { Zone = ZoneId.Antigravity, ProcessInfo = proc };
        var list = report.Candidates;
        int tempDays = settings.TempMinAgeDays;

        // 1. Safe Online: Updater pending installer residual (exact 1:1 preview matching RecycleExpiredChildren minAgeDays=1)
        string updaterPending = Path.Combine(LocalApp, @"antigravity-updater\pending");
        if (Directory.Exists(updaterPending))
        {
            var swUp = SafetyGuard.MeasureRecycleExpiredChildrenPreview(updaterPending, minAgeDays: 1, ct);
            report.AccessDeniedCount += swUp.AccessDeniedCount;
            report.IoErrorCount += swUp.IoErrorCount;
            if (swUp.EligibleBytes > 0)
            {
                bool wl = SettingsStore.IsWhitelisted(updaterPending, protectAncestors: false);
                string extra = swUp.SkippedRecent > 0 ? $"（自动保留近 1 天 {swUp.SkippedRecent} 项）" : "";
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.Antigravity,
                    Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.SafeOnline,
                    ActionType = wl ? CleanActionType.None : CleanActionType.RecycleExpiredChildren,
                    Title = "旧版更新安装包残留 (antigravity-updater/pending)",
                    Category = "更新器残留",
                    Path = updaterPending,
                    SizeBytes = swUp.EligibleBytes,
                    FileCount = swUp.EligibleFiles,
                    JunctionCount = swUp.SkippedJunctions,
                    RecentSkippedCount = swUp.SkippedRecent,
                    NewestWriteLocal = swUp.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : swUp.NewestEligibleUtc.ToLocalTime(),
                    MinAgeDays = 1,
                    CanSelect = !wl,
                    IsRecommended = !wl,
                    IsUserWhitelisted = wl,
                    Reason = wl ? "已加入用户白名单，永久保留" : $"安装完新版本后超 1 天残留的离线安装包，移入回收站可撤销{extra}",
                    ActionHint = "移入 Windows 回收站（保留目录）"
                });
            }
        }

        // 2. Safe Online: .gemini/antigravity/cache, crashes, logs (NEVER .gemini/antigravity/scratch — default user project workspace!)
        AddOnlineSweepCandidate(report, ZoneId.Antigravity,
            "Antigravity 内部缓存 (.gemini/antigravity/cache)",
            "运行缓存",
            Path.Combine(UserHome, @".gemini\antigravity\cache"),
            minAgeDays: tempDays, pruneEmpty: true,
            reason: $"超 {tempDays} 天未占用的临时缓存文件，在线可安全清理", ct);

        AddOnlineSweepCandidate(report, ZoneId.Antigravity,
            "崩溃转储与日志 (.gemini/antigravity/crashes)",
            "崩溃日志",
            Path.Combine(UserHome, @".gemini\antigravity\crashes"),
            minAgeDays: tempDays, pruneEmpty: true,
            reason: $"超 {tempDays} 天历史崩溃日志，在线可安全清理", ct);

        AddOnlineSweepCandidate(report, ZoneId.Antigravity,
            "Gemini 日志 (.gemini/logs)",
            "运行日志",
            Path.Combine(UserHome, @".gemini\logs"),
            minAgeDays: tempDays, pruneEmpty: true,
            reason: $"超 {tempDays} 天旧日志文件", ct);

        AddOnlineSweepCandidate(report, ZoneId.Antigravity,
            "桌面客户端日志 (Roaming/Antigravity/logs)",
            "运行日志",
            Path.Combine(Roaming, @"Antigravity\logs"),
            minAgeDays: tempDays, pruneEmpty: true,
            reason: $"超 {tempDays} 天旧客户端日志", ct);

        // Hard Red-Zone Read-Only Radar for .gemini/antigravity/scratch (Antigravity default new-project & Git workspace — NEVER auto-deletable!)
        string agScratch = Path.Combine(UserHome, @".gemini\antigravity\scratch");
        if (Directory.Exists(agScratch))
        {
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.Antigravity,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                Title = "Antigravity 默认项目源码工作区 (.gemini/antigravity/scratch)",
                Category = "红区源码保护",
                Path = agScratch,
                SizeBytes = 0,
                SizeOverrideText = Loc.IsEnglish ? "Protected" : "源码保护",
                CanSelect = false,
                Reason = "红区硬保护：Antigravity 默认新建项目与 Git 仓库存放目录，严禁自动或一键清理；如需盘点占用请点击「空间雷达」只读查看",
                ActionHint = "仅限只读空间雷达查看（严禁自动删除）"
            });
        }

        // 3. Yellow Zone: Old conversation brain artifacts (>WorkspaceMinAgeDays) — Parallelized for 4-6x faster NVMe scans!
        string brainDir = Path.Combine(UserHome, @".gemini\antigravity\brain");
        if (Directory.Exists(brainDir) && !SafetyGuard.HasReparsePointInChain(brainDir))
        {
            var nowUtc = DateTime.UtcNow;
            DirectoryInfo[] brainSubs = Array.Empty<DirectoryInfo>();
            try { brainSubs = new DirectoryInfo(brainDir).GetDirectories(); }
            catch (UnauthorizedAccessException) { report.AccessDeniedCount++; }
            catch { }

            var brainBag = new System.Collections.Concurrent.ConcurrentBag<CleanCandidate>();
            int brainDenied = 0;
            Parallel.ForEach(brainSubs, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, sub =>
            {
                ct.ThrowIfCancellationRequested();
                if (SafetyGuard.IsReparsePoint(sub)) return;
                var st = SafetyGuard.MeasureDirectory(sub.FullName, ct);
                if (st.AccessDeniedCount > 0) Interlocked.Add(ref brainDenied, st.AccessDeniedCount);
                if (st.TotalBytes < 10L * 1024 * 1024) return;

                bool wl = SettingsStore.IsWhitelisted(sub.FullName);
                double ageHours = (nowUtc - st.NewestWriteUtc).TotalHours;
                bool active = ageHours < SafetyGuard.HardActiveFloorHours;
                bool withinGrace = (nowUtc - st.NewestWriteUtc).TotalDays < settings.WorkspaceMinAgeDays;

                if (wl || active || withinGrace)
                {
                    brainBag.Add(new CleanCandidate
                    {
                        Zone = ZoneId.Antigravity,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        Title = $"会话产物 brain/{sub.Name[..Math.Min(8, sub.Name.Length)]}...",
                        Category = "会话产物",
                        Path = sub.FullName,
                        SizeBytes = st.TotalBytes,
                        FileCount = st.FileCount,
                        NewestWriteLocal = st.NewestWriteUtc.ToLocalTime(),
                        CanSelect = false,
                        IsUserWhitelisted = wl,
                        Reason = wl ? "已加入用户白名单，永久保留" : (active ? "72 小时内活跃会话，硬保护跳过" : $"不足 {settings.WorkspaceMinAgeDays} 天宽限期，暂保护跳过")
                    });
                }
                else
                {
                    brainBag.Add(new CleanCandidate
                    {
                        Zone = ZoneId.Antigravity,
                        Tier = CleanTier.RecycleCandidate,
                        ActionType = CleanActionType.RecycleDirectoryOrFile,
                        Title = $"历史会话产物 brain/{sub.Name[..Math.Min(8, sub.Name.Length)]}...",
                        MinAgeDays = settings.WorkspaceMinAgeDays,
                        Category = "历史会话产物",
                        Path = sub.FullName,
                        SizeBytes = st.TotalBytes,
                        FileCount = st.FileCount,
                        NewestWriteLocal = st.NewestWriteUtc.ToLocalTime(),
                        CanSelect = st.JunctionCount == 0,
                        Reason = $"超 {settings.WorkspaceMinAgeDays} 天未活动的会话附件/日志（不影响主对话索引），移入回收站可恢复",
                        ActionHint = "移入 Windows 回收站"
                    });
                }
            });
            report.AccessDeniedCount += brainDenied;
            list.AddRange(brainBag);
        }

        // 3.5 Optional user-configured backup folders (via settings.json ExtraBackupDirs)
        foreach (var backupDir in settings.ExtraBackupDirs)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(backupDir) || !SafetyGuard.ValidateCustomRootPath(backupDir, out _) || !Directory.Exists(backupDir)) continue;
            var st = SafetyGuard.MeasureDirectory(backupDir, ct);
            report.AccessDeniedCount += st.AccessDeniedCount;
            if (st.TotalBytes <= 0) continue;
            bool wl = SettingsStore.IsWhitelisted(backupDir);
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.Antigravity,
                Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.RecycleCandidate,
                ActionType = wl ? CleanActionType.None : CleanActionType.RecycleDirectoryOrFile,
                Title = $"自定义备份目录 ({Path.GetFileName(backupDir.TrimEnd('\\', '/'))})",
                Category = "历史备份",
                Path = backupDir,
                SizeBytes = st.TotalBytes,
                FileCount = st.FileCount,
                NewestWriteLocal = st.NewestWriteUtc.ToLocalTime(),
                EnforceActive72hFloor = false,
                CanSelect = !wl && st.JunctionCount == 0,
                IsUserWhitelisted = wl,
                Reason = wl ? "已加入用户白名单，永久保留" : "用户在 settings.json 配置的自定义备份目录，确认无需留档再勾选移入回收站",
                ActionHint = "移入 Windows 回收站"
            });
        }

        // 4. Offline Cache: Roaming/Antigravity & Partitions & Antigravity IDE (preserves Network/LocalStorage/IndexedDB/Service Worker Database)
        string agRoaming = Path.Combine(Roaming, "Antigravity");
        AddOfflineCacheDirs(report, ZoneId.Antigravity, proc.IsRunning, agRoaming,
            new[] { "Cache", "CachedData", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache", "DawnGraphiteCache", "DawnWebGPUCache", "blob_storage", @"Service Worker\CacheStorage", @"Crashpad\reports", @"Crashpad\pending" },
            "Antigravity 浏览器缓存", ct);

        string agPartitions = Path.Combine(agRoaming, "Partitions");
        if (Directory.Exists(agPartitions))
        {
            foreach (var part in new DirectoryInfo(agPartitions).EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                AddOfflineCacheDirs(report, ZoneId.Antigravity, proc.IsRunning, part.FullName,
                    new[] { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", @"Service Worker\CacheStorage" },
                    $"内置浏览器分区 ({part.Name})", ct);
            }
        }

        string agIdeRoaming = Path.Combine(Roaming, "Antigravity IDE");
        if (Directory.Exists(agIdeRoaming))
        {
            AddOfflineCacheDirs(report, ZoneId.Antigravity, proc.IsRunning, agIdeRoaming,
                new[] { "Cache", "CachedData", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", @"Crashpad\reports", @"Crashpad\pending" },
                "Antigravity IDE 缓存", ct);
        }

        // 5. Red-Zone transparency items
        AddProtectedInfoItem(list, ZoneId.Antigravity, "核心对话记录 (.gemini/antigravity/conversations)",
            Path.Combine(UserHome, @".gemini\antigravity\conversations"), "红区硬保护：包含全部历史对话，永不触碰");
        AddProtectedInfoItem(list, ZoneId.Antigravity, "账号与扩展配置 (.gemini/config)",
            Path.Combine(UserHome, @".gemini\config"), "红区硬保护：包含配置与自定义技能");

        report.Candidates = list
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.IsRecommended)
            .ThenByDescending(c => c.SizeBytes)
            .ToList();
        return report;
    }

    private static ZoneScanReport ScanGptCodex(CleanerSettings settings, ZoneProcessInfo proc, CancellationToken ct, bool tempOnly, bool useDefaultTemp)
    {
        var report = new ZoneScanReport { Zone = ZoneId.GptCodex, ProcessInfo = proc };
        var list = report.Candidates;
        int tempDays = settings.TempMinAgeDays;

        // 1. Safe Online: CustomCodexCacheRoot (if configured & validated) + workspace scratch
        string customCache = settings.CustomCodexCacheRoot;
        bool validCustomCache = !string.IsNullOrWhiteSpace(customCache) &&
            SafetyGuard.ValidateCustomRootPath(customCache, out _) &&
            Directory.Exists(customCache);
        if (validCustomCache && !useDefaultTemp)
        {
            AddOnlineSweepCandidate(report, ZoneId.GptCodex,
                "Codex 临时缓存 (temp)",
                "运行临时文件",
                Path.Combine(customCache, "temp"),
                minAgeDays: tempDays, pruneEmpty: true,
                reason: $"超过 {tempDays} 天且未被 ChatGPT.exe 占用的临时文件，自动跳过所有目录联接与占用锁", ct);
        }
        else if (string.IsNullOrWhiteSpace(customCache) || useDefaultTemp)
        {
            AddOnlineSweepCandidate(report, ZoneId.GptCodex, "Codex 临时缓存 (temp)", "运行临时文件",
                Path.Combine(LocalApp, "CodexCleaner", "temp"), tempDays, pruneEmpty: false,
                reason: $"超过 {tempDays} 天的 CodexCleaner 临时文件", ct);
        }
        if (tempOnly) return report;
        if (validCustomCache)
        {
            AddOnlineSweepCandidate(report, ZoneId.GptCodex,
                "Pip 下载缓存 (pip)",
                "包管理缓存",
                Path.Combine(customCache, "pip"),
                minAgeDays: 14, pruneEmpty: true,
                reason: "超过 14 天的 Python 包下载缓存", ct);

            AddOnlineSweepCandidate(report, ZoneId.GptCodex,
                "NPM 下载缓存 (npm)",
                "包管理缓存",
                Path.Combine(customCache, "npm"),
                minAgeDays: 14, pruneEmpty: true,
                reason: "超过 14 天的 Node 包下载缓存", ct);

            AddOnlineSweepCandidate(report, ZoneId.GptCodex,
                "UV 下载缓存 (uv)",
                "包管理缓存",
                Path.Combine(customCache, "uv"),
                minAgeDays: 14, pruneEmpty: true,
                reason: "超过 14 天的 uv Python 包下载缓存", ct);
        }

        // Aggregated safe workspace scratch across validated ExtraWorkspaceRoots (>72h & 0 junctions)
        var validWsRoots = settings.ExtraWorkspaceRoots
            .Where(r => SafetyGuard.ValidateCustomRootPath(r, out _) && Directory.Exists(r))
            .ToArray();
        if (validWsRoots.Length > 0)
        {
            AddWorkspaceScratchBatchCandidate(list, validWsRoots, ct);
            ScanGptWorkspaceCandidates(report, settings, validWsRoots, ct);
        }

        // 3. Offline Cache: CustomCodexCacheRoot browser-cache & desktop-logs (keeps full folder skeleton for MSIX junctions)
        if (validCustomCache)
        {
            AddOfflineSingleDir(report, ZoneId.GptCodex, proc.IsRunning,
                "ChatGPT/Codex 浏览器缓存 (browser-cache)",
                Path.Combine(customCache, "browser-cache"),
                minAgeDays: 0,
                reason: "仅清内部缓存文件，完整保留全部子目录骨架与 MSIX 联接目标", ct);

            AddOfflineSingleDir(report, ZoneId.GptCodex, proc.IsRunning,
                "Codex 桌面旧日志 (desktop-logs)",
                Path.Combine(customCache, "desktop-logs"),
                minAgeDays: tempDays,
                reason: $"超过 {tempDays} 天的历史桌面日志，保留目录本身", ct);

            AddProtectedInfoItem(list, ZoneId.GptCodex, "Codex 运行环境 (runtimes)",
                Path.Combine(customCache, "runtimes"), "红区硬保护：桌面端内置 Node/运行时，严禁删除");
            AddProtectedInfoItem(list, ZoneId.GptCodex, "Codex 联接暂存区 (plugin-staging & command-staging)",
                Path.Combine(customCache, "plugin-staging"), "红区硬保护：被 .codex\\.tmp 与 .codex\\tmp 联接引用，严禁触碰");
        }

        // 4. Red-Zone O(1) SQLite telemetry for %USERPROFILE%\.codex
        AddCodexSqliteTelemetryItem(list);

        report.Candidates = list
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.IsRecommended)
            .ThenByDescending(c => c.SizeBytes)
            .ToList();
        return report;
    }

    private static void AddWorkspaceScratchBatchCandidate(List<CleanCandidate> list, string[] roots, CancellationToken ct)
    {
        var targetNames = SafetyGuard.AllowedBatchScratchNames;
        var skipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "node_modules", ".git", ".venv", "venv", "runtime", "runtimes", "_缓存", "_文件中心", "store", "pnpm-home" };
        var cutoffUtc = DateTime.UtcNow.AddHours(-SafetyGuard.HardActiveFloorHours);

        var matchedPaths = new List<string>();
        long totalBytes = 0;
        long totalFiles = 0;
        DateTime newest = DateTime.MinValue;

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (curr, depth) = stack.Pop();
                if (depth > 5) continue;
                DirectoryInfo di;
                try { di = new DirectoryInfo(curr); } catch { continue; }
                if (SafetyGuard.IsReparsePoint(di)) continue;

                try
                {
                    foreach (var d in di.EnumerateDirectories())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            if (SafetyGuard.IsReparsePoint(d) || skipNames.Contains(d.Name)) continue;
                            if (SafetyGuard.IsProtectedForTraversal(d.FullName)) continue;
                            if (targetNames.Contains(d.Name))
                            {
                                if (SafetyGuard.IsProtectedPath(d.FullName)) continue;
                                var st = SafetyGuard.MeasureDirectory(d.FullName, ct);
                                if (st.JunctionCount > 0 || st.NewestWriteUtc > cutoffUtc) continue;
                                matchedPaths.Add(d.FullName);
                                totalBytes += st.TotalBytes;
                                totalFiles += st.FileCount;
                                if (st.NewestWriteUtc > newest) newest = st.NewestWriteUtc;
                                continue;
                            }
                            if (depth + 1 <= 5) stack.Push((d.FullName, depth + 1));
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }

        if (matchedPaths.Count > 0 && totalBytes > 0)
        {
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.GptCodex,
                Tier = CleanTier.SafeOnline,
                ActionType = CleanActionType.RecycleBatchDirectories,
                Title = $"工作区约定临时目录汇总 (_tmp / __pycache__ · 共 {matchedPaths.Count} 处)",
                Category = "临时编译缓存",
                Path = roots.FirstOrDefault(Directory.Exists) ?? matchedPaths[0],
                BatchPaths = matchedPaths,
                SizeBytes = totalBytes,
                FileCount = totalFiles,
                NewestWriteLocal = newest == DateTime.MinValue ? DateTime.MinValue : newest.ToLocalTime(),
                CanSelect = true,
                IsRecommended = true,
                Reason = $"超过 72 小时无改动且不含目录联接的 {matchedPaths.Count} 个临时缓存目录，移入回收站可还原",
                ActionHint = $"批量将 {matchedPaths.Count} 个临时目录移入 Windows 回收站"
            });
        }
    }

    private static void ScanGptWorkspaceCandidates(ZoneScanReport report, CleanerSettings settings, string[] validWsRoots, CancellationToken ct)
    {
        var list = report.Candidates;
        var nowUtc = DateTime.UtcNow;
        long minBytes = (long)settings.WorkspaceMinSizeMB * 1024L * 1024L;
        int minAgeDays = settings.WorkspaceMinAgeDays;
        var targets = new List<(string Path, string Category, bool IsFile)>();

        foreach (var wsMain in validWsRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(wsMain) || !Directory.Exists(wsMain)) continue;

            string workDir = Path.Combine(wsMain, "work");
            if (Directory.Exists(workDir))
            {
                foreach (var d in new DirectoryInfo(workDir).EnumerateDirectories())
                    targets.Add((d.FullName, "工作区任务目录 (work)", false));
            }

            string outDir = Path.Combine(wsMain, "outputs");
            if (Directory.Exists(outDir))
            {
                foreach (var d in new DirectoryInfo(outDir).EnumerateDirectories())
                    targets.Add((d.FullName, "交付目录 (outputs)", false));
                foreach (var f in new DirectoryInfo(outDir).EnumerateFiles())
                {
                    if (f.Length >= Math.Min(minBytes, 80L * 1024 * 1024))
                        targets.Add((f.FullName, "大型归档文件 (outputs)", true));
                }
            }

            if (!Directory.Exists(workDir) && !Directory.Exists(outDir))
            {
                foreach (var d in new DirectoryInfo(wsMain).EnumerateDirectories())
                    targets.Add((d.FullName, $"工作区子目录 ({Path.GetFileName(wsMain.TrimEnd('\\', '/'))})", false));
            }
        }

        var bag = new System.Collections.Concurrent.ConcurrentBag<CleanCandidate>();
        int deniedAccum = 0;
        int ioAccum = 0;
        Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, t =>
        {
            ct.ThrowIfCancellationRequested();
            string leaf = Path.GetFileName(t.Path);
            bool isHardProt = SafetyGuard.IsProtectedPath(t.Path, includeUserWhitelist: false);
            if (isHardProt)
            {
                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    Title = leaf,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = 0,
                    FileCount = 0,
                    NewestWriteLocal = Directory.Exists(t.Path) ? Directory.GetLastWriteTime(t.Path) : DateTime.MinValue,
                    CanSelect = false,
                    Reason = "红区受保护（源码或工具依赖，免深度遍历）"
                });
                return;
            }

            long sz;
            long files;
            long juncs;
            int protDescendants = 0;
            string? firstProtDesc = null;
            int itemDenied = 0;
            int itemIoErr = 0;
            DateTime newestUtc;

            if (t.IsFile)
            {
                var fi = new FileInfo(t.Path);
                if (!fi.Exists) return;
                sz = fi.Length;
                files = 1;
                juncs = SafetyGuard.IsReparsePoint(fi) ? 1 : 0;
                newestUtc = fi.LastWriteTimeUtc;
            }
            else
            {
                var st = SafetyGuard.MeasureDirectory(t.Path, ct, checkProtectedDescendants: true);
                if (st.AccessDeniedCount > 0) Interlocked.Add(ref deniedAccum, st.AccessDeniedCount);
                if (st.IoErrorCount > 0) Interlocked.Add(ref ioAccum, st.IoErrorCount);
                sz = st.TotalBytes;
                files = st.FileCount;
                juncs = st.JunctionCount;
                protDescendants = st.ProtectedDescendantCount;
                firstProtDesc = st.FirstProtectedDescendant;
                itemDenied = st.AccessDeniedCount;
                itemIoErr = st.IoErrorCount;
                newestUtc = st.NewestWriteUtc;
                if (sz < minBytes) return;
            }

            bool isUserWl = SettingsStore.IsWhitelisted(t.Path);
            double ageHours = (nowUtc - newestUtc).TotalHours;
            double ageDays = (nowUtc - newestUtc).TotalDays;

            if (isUserWl)
            {
                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    Title = leaf,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = sz,
                    FileCount = files,
                    JunctionCount = juncs,
                    NewestWriteLocal = newestUtc.ToLocalTime(),
                    CanSelect = false,
                    IsUserWhitelisted = true,
                    Reason = "已加入用户白名单，永久保留（右键可移除）"
                });
            }
            else if (protDescendants > 0)
            {
                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    Title = leaf,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = sz,
                    FileCount = files,
                    JunctionCount = juncs,
                    NewestWriteLocal = newestUtc.ToLocalTime(),
                    CanSelect = false,
                    Reason = $"内部包含受保护后代（如 ComfyUI / 白名单 / Electron 存储：{Path.GetFileName(firstProtDesc ?? "")}），禁止整目录回收"
                });
            }
            else if (itemDenied > 0 || itemIoErr > 0)
            {
                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    Title = leaf,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = sz,
                    FileCount = files,
                    JunctionCount = juncs,
                    NewestWriteLocal = newestUtc.ToLocalTime(),
                    CanSelect = false,
                    Reason = $"内部存在权限受限({itemDenied})或读取错误({itemIoErr})，为防不完整校验已跳过"
                });
            }
            else if (juncs > 0)
            {
                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    Title = leaf,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = sz,
                    FileCount = files,
                    JunctionCount = juncs,
                    NewestWriteLocal = newestUtc.ToLocalTime(),
                    CanSelect = false,
                    Reason = $"内部含 {juncs} 个目录联接，自动跳过防误删"
                });
            }
            else if (ageHours < SafetyGuard.HardActiveFloorHours || ageDays < minAgeDays)
            {
                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    Title = leaf,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = sz,
                    FileCount = files,
                    NewestWriteLocal = newestUtc.ToLocalTime(),
                    CanSelect = false,
                    Reason = ageHours < SafetyGuard.HardActiveFloorHours ? "72 小时内有写入活动，自动保护" : $"不足 {minAgeDays} 天宽限期，暂保护跳过"
                });
            }
            else
            {
                bool recommended = false;
                string reason = $"超过 {minAgeDays} 天未改动、无联接，移入回收站可还原";
                if (HighConfidenceRegex.IsMatch(leaf))
                {
                    recommended = true;
                    reason = "高置信一次性构建/测试暂存，推荐移入回收站";
                }

                bag.Add(new CleanCandidate
                {
                    Zone = ZoneId.GptCodex,
                    Tier = CleanTier.RecycleCandidate,
                    ActionType = CleanActionType.RecycleDirectoryOrFile,
                    Title = leaf,
                    MinAgeDays = minAgeDays,
                    Category = t.Category,
                    Path = t.Path,
                    SizeBytes = sz,
                    FileCount = files,
                    NewestWriteLocal = newestUtc.ToLocalTime(),
                    CanSelect = true,
                    IsRecommended = recommended,
                    Reason = reason,
                    ActionHint = "移入 Windows 回收站（可撤销）"
                });
            }
        });
        report.AccessDeniedCount += deniedAccum;
        report.IoErrorCount += ioAccum;
        list.AddRange(bag);
    }

    private static ZoneScanReport ScanDeepSeekHarness(CleanerSettings settings, ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = new ZoneScanReport { Zone = ZoneId.DeepSeekHarness, ProcessInfo = proc };
        var list = report.Candidates;
        int tempDays = settings.TempMinAgeDays;

        // 1. Safe Online: Updater pending installer residual (exact 1:1 preview matching RecycleExpiredChildren minAgeDays=1)
        string dshPending = Path.Combine(LocalApp, @"@deepseek-aidsh-desktop-updater\pending");
        if (Directory.Exists(dshPending))
        {
            var swUp = SafetyGuard.MeasureRecycleExpiredChildrenPreview(dshPending, minAgeDays: 1, ct);
            report.AccessDeniedCount += swUp.AccessDeniedCount;
            report.IoErrorCount += swUp.IoErrorCount;
            if (swUp.EligibleBytes > 0)
            {
                bool wl = SettingsStore.IsWhitelisted(dshPending, protectAncestors: false);
                string extra = swUp.SkippedRecent > 0 ? $"（自动保留近 1 天 {swUp.SkippedRecent} 项）" : "";
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.DeepSeekHarness,
                    Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.SafeOnline,
                    ActionType = wl ? CleanActionType.None : CleanActionType.RecycleExpiredChildren,
                    Title = "旧版更新安装包残留 (dsh-desktop-updater/pending)",
                    Category = "更新器残留",
                    Path = dshPending,
                    SizeBytes = swUp.EligibleBytes,
                    FileCount = swUp.EligibleFiles,
                    JunctionCount = swUp.SkippedJunctions,
                    RecentSkippedCount = swUp.SkippedRecent,
                    NewestWriteLocal = swUp.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : swUp.NewestEligibleUtc.ToLocalTime(),
                    MinAgeDays = 1,
                    CanSelect = !wl,
                    IsRecommended = !wl,
                    IsUserWhitelisted = wl,
                    Reason = wl ? "已加入用户白名单，永久保留" : $"安装完毕后超 1 天残留的更新安装程序，移入回收站可还原{extra}",
                    ActionHint = "移入 Windows 回收站（保留目录）"
                });
            }
        }

        // 2. Safe Online: .dsh/cache & desktop logs
        AddOnlineSweepCandidate(report, ZoneId.DeepSeekHarness,
            "DSH 内部缓存 (.dsh/cache)",
            "运行缓存",
            Path.Combine(UserHome, @".dsh\cache"),
            minAgeDays: Math.Max(tempDays, 7), pruneEmpty: true,
            reason: $"超过 {Math.Max(tempDays, 7)} 天未占用的附件与临时缓存", ct);

        AddOnlineSweepCandidate(report, ZoneId.DeepSeekHarness,
            "DSH 桌面日志 (Roaming/@deepseek-ai/dsh-desktop/logs)",
            "运行日志",
            Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop\logs"),
            minAgeDays: tempDays, pruneEmpty: true,
            reason: $"超过 {tempDays} 天的历史客户端日志", ct);

        // 3. Yellow Zone: profile-backups & >14d old attachments
        string profBackups = Path.Combine(UserHome, @".dsh\profile-backups");
        if (Directory.Exists(profBackups))
        {
            foreach (var sub in new DirectoryInfo(profBackups).EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                var st = SafetyGuard.MeasureDirectory(sub.FullName, ct);
                report.AccessDeniedCount += st.AccessDeniedCount;
                if (st.TotalBytes < 1024 * 1024) continue;
                bool wl = SettingsStore.IsWhitelisted(sub.FullName);
                bool active = (DateTime.UtcNow - st.NewestWriteUtc).TotalHours < SafetyGuard.HardActiveFloorHours;
                bool blocked = wl || active || st.JunctionCount > 0;
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.DeepSeekHarness,
                    Tier = blocked ? CleanTier.ProtectedSkipped : CleanTier.RecycleCandidate,
                    ActionType = blocked ? CleanActionType.None : CleanActionType.RecycleDirectoryOrFile,
                    Title = $"历史配置备份 (.dsh/profile-backups/{sub.Name})",
                    Category = "历史备份",
                    Path = sub.FullName,
                    SizeBytes = st.TotalBytes,
                    FileCount = st.FileCount,
                    JunctionCount = st.JunctionCount,
                    NewestWriteLocal = st.NewestWriteUtc.ToLocalTime(),
                    CanSelect = !blocked,
                    IsUserWhitelisted = wl,
                    Reason = wl ? "已加入用户白名单，永久保留" : (st.JunctionCount > 0 ? $"含 {st.JunctionCount} 个联接，跳过" : "历史清理时自动生成的配置备份，确认无需回滚后可移入回收站"),
                    ActionHint = "移入 Windows 回收站"
                });
            }
        }

        string dshAttach = Path.Combine(UserHome, @".dsh\attachments");
        if (Directory.Exists(dshAttach))
        {
            // Align preview 1:1 with RecycleExpiredChildren (whole first-level subdir / file age check)
            var sw = SafetyGuard.MeasureRecycleExpiredChildrenPreview(dshAttach, minAgeDays: 14, ct);
            report.AccessDeniedCount += sw.AccessDeniedCount;
            report.IoErrorCount += sw.IoErrorCount;
            if (sw.EligibleBytes > 0)
            {
                bool wl = SettingsStore.IsWhitelisted(dshAttach, protectAncestors: false);
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.DeepSeekHarness,
                    Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.RecycleCandidate,
                    ActionType = wl ? CleanActionType.None : CleanActionType.RecycleExpiredChildren,
                    Title = "超 14 天聊天旧附件 (.dsh/attachments)",
                    Category = "历史附件",
                    Path = dshAttach,
                    SizeBytes = sw.EligibleBytes,
                    FileCount = sw.EligibleFiles,
                    LockedCount = sw.SkippedLocked,
                    RecentSkippedCount = sw.SkippedRecent,
                    JunctionCount = sw.SkippedJunctions,
                    NewestWriteLocal = sw.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : sw.NewestEligibleUtc.ToLocalTime(),
                    MinAgeDays = 14,
                    CanSelect = !wl,
                    IsUserWhitelisted = wl,
                    Reason = wl ? "已加入用户白名单，永久保留" : $"仅回收整组超过 14 天的旧附件（保留近 14 天 {sw.SkippedRecent} 项），移入回收站可恢复",
                    ActionHint = "超期附件移入 Windows 回收站"
                });
            }
        }

        // 4. Offline Cache: Roaming/@deepseek-ai/dsh-desktop & Partitions
        string dshRoaming = Path.Combine(Roaming, @"@deepseek-ai\dsh-desktop");
        if (Directory.Exists(dshRoaming))
        {
            AddOfflineCacheDirs(report, ZoneId.DeepSeekHarness, proc.IsRunning, dshRoaming,
                new[] { "Cache", "CachedData", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache", "DawnGraphiteCache", "DawnWebGPUCache", "blob_storage", @"Service Worker\CacheStorage", @"Crashpad\reports", @"Crashpad\pending" },
                "DeepSeek Harness 浏览器缓存", ct);

            string dshPartitions = Path.Combine(dshRoaming, "Partitions");
            if (Directory.Exists(dshPartitions))
            {
                foreach (var part in new DirectoryInfo(dshPartitions).EnumerateDirectories())
                {
                    ct.ThrowIfCancellationRequested();
                    AddOfflineCacheDirs(report, ZoneId.DeepSeekHarness, proc.IsRunning, part.FullName,
                        new[] { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", @"Service Worker\CacheStorage" },
                        $"DSH 浏览器分区 ({part.Name})", ct);
                }
            }
        }

        // 5. Red-Zone transparency items
        AddProtectedInfoItem(list, ZoneId.DeepSeekHarness, "DSH 主配置与插件 (.dsh/profiles · 含联接)",
            Path.Combine(UserHome, @".dsh\profiles"), "红区硬保护：桌面配置、插件与目录联接，严禁触碰");
        AddProtectedInfoItem(list, ZoneId.DeepSeekHarness, "DSH 运行时与会话 (.dsh/dsh-runtimes & sessions)",
            Path.Combine(UserHome, @".dsh\dsh-runtimes"), "红区硬保护：运行环境、凭据、技能联接与会话记录");

        report.Candidates = list
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.IsRecommended)
            .ThenByDescending(c => c.SizeBytes)
            .ToList();
        return report;
    }

    // === ZONE 4: Claude Code & Claude Desktop (Strictly Read-Only Diagnostic Mode — ZERO Deletions!) ===
    private static ZoneScanReport ScanClaudeCode(ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = ScanClaudeDirectory(Path.Combine(UserHome, ".claude"), proc, ct);
        AppendClaudeDesktopDiagnostics(report, ct);
        report.Candidates = report.Candidates
            .OrderByDescending(c => c.SizeBytes)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return report;
    }

    private static void AppendClaudeDesktopDiagnostics(ZoneScanReport report, CancellationToken ct)
    {
        var list = report.Candidates;
        void AddClaudeDesktopDir(string title, string category, string path, string reason, string officialCmd = "")
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(path) || SafetyGuard.HasReparsePointInChain(path)) return;
            var st = SafetyGuard.MeasureDirectory(path, ct);
            report.AccessDeniedCount += st.AccessDeniedCount;
            if (st.TotalBytes <= 0 && st.FileCount == 0) return;
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.ClaudeCode,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                Title = title,
                Category = category,
                Path = path,
                SizeBytes = st.TotalBytes,
                FileCount = st.FileCount,
                JunctionCount = st.JunctionCount,
                NewestWriteLocal = st.NewestWriteUtc == DateTime.MinValue ? Directory.GetLastWriteTime(path) : st.NewestWriteUtc.ToLocalTime(),
                CanSelect = false,
                OfficialCommand = officialCmd,
                Reason = reason,
                ActionHint = "严格只读诊断（0 自动删除）"
            });
        }

        string claudeAppData = Path.Combine(Roaming, "Claude");
        if (Directory.Exists(claudeAppData) && !SafetyGuard.HasReparsePointInChain(claudeAppData))
        {
            AddClaudeDesktopDir("Claude Desktop 沙盒虚机镜像 (vm_bundles)", "桌面端虚机雷达",
                Path.Combine(claudeAppData, "vm_bundles"),
                "只读盘点：Claude Desktop / Cowork 隔离沙盒虚拟盘（常膨胀至 10–20 GB）；完全退出 Claude 后可手动移除，重启会自动重建且不影响账号与聊天历史",
                "explorer \"%APPDATA%\\Claude\"");
            AddClaudeDesktopDir("Claude Desktop 浏览器缓存 (Cache / Code Cache)", "桌面端缓存雷达",
                Path.Combine(claudeAppData, "Cache"),
                "只读盘点：Electron 网页渲染缓存；完全退出 Claude Desktop 后可手动清理（保留 claude_desktop_config.json 与登录态）");
            AddClaudeDesktopDir("Claude Desktop 脚本缓存 (Code Cache)", "桌面端缓存雷达",
                Path.Combine(claudeAppData, "Code Cache"),
                "只读盘点：Electron V8 字节码缓存；退出桌面端后可安全清理");
            AddClaudeDesktopDir("Claude Desktop GPU 缓存 (GPUCache)", "桌面端缓存雷达",
                Path.Combine(claudeAppData, "GPUCache"),
                "只读盘点：着色器与图形渲染缓存；退出桌面端后可安全清理");
        }

        string claudeVersions = Path.Combine(UserHome, @".local\share\claude\versions");
        AddClaudeDesktopDir(@"Claude CLI 历史版本 (.local\share\claude\versions)", "历史版本雷达",
            claudeVersions,
            "只读盘点：Claude CLI 自动更新累积的历史二进制版本；可用「空间雷达 · Treemap」查看各版本占用");
    }

    /// <summary>Testable entry point for Claude Code strict read-only diagnostic scanning (never traverses junctions, submits ZERO deletable candidates).</summary>
    public static ZoneScanReport ScanClaudeDirectory(string claudeRoot, ZoneProcessInfo proc, CancellationToken ct = default)
    {
        var report = new ZoneScanReport { Zone = ZoneId.ClaudeCode, ProcessInfo = proc };
        var list = report.Candidates;
        if (!Directory.Exists(claudeRoot))
            return report;
        if (SafetyGuard.HasReparsePointInChain(claudeRoot))
        {
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.ClaudeCode,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                Title = "Claude 根目录含 NTFS 目录联接（已跳过）",
                Category = "联接保护",
                Path = claudeRoot,
                SizeBytes = 0,
                FileCount = 0,
                JunctionCount = 1,
                CanSelect = false,
                Reason = "检测到根目录或其祖先链包含 NTFS 目录联接/符号链接，已严格跳过遍历",
                ActionHint = "只读保护（不穿越联接）"
            });
            return report;
        }

        var knownMeta = new Dictionary<string, (string Title, string Category, string Reason)>(StringComparer.OrdinalIgnoreCase)
        {
            ["debug"] = ("Claude 调试日志 (.claude/debug)", "只读诊断", "只读体积盘点：v3.0 暂不自动清理，可右键「空间雷达」查看明细"),
            ["file-history"] = ("编辑历史回滚副本 (.claude/file-history)", "回滚保护", "硬保护只读：保存用户文件编辑历史，清理会永久丢失历史回滚版本"),
            ["shell-snapshots"] = ("Shell 环境快照 (.claude/shell-snapshots)", "环境快照", "硬保护只读：生命周期未声明为临时缓存，v3.0 严格只读展示"),
            ["projects"] = ("项目会话记录 (.claude/projects)", "核心会话", "红区硬保护：包含全部 Claude Code 会话历史，严禁清理"),
            ["todos"] = ("任务列表 (.claude/todos)", "会话状态", "只读展示：保存历史任务状态，严禁自动删除"),
            ["plans"] = ("规划文档 (.claude/plans)", "规划记录", "只读展示：保存历史工程计划，严禁自动删除"),
            ["cache"] = ("Claude 内部缓存 (.claude/cache)", "只读诊断", "只读盘点：支持通过「空间雷达」下钻查看")
        };

        try
        {
            foreach (var sub in new DirectoryInfo(claudeRoot).EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                bool isRp = SafetyGuard.IsReparsePoint(sub);
                if (isRp)
                {
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.ClaudeCode,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        IsReadOnlyDiagnostic = true,
                        Title = $"目录联接 (.claude/{sub.Name})",
                        Category = "联接保护",
                        Path = sub.FullName,
                        SizeBytes = 0,
                        FileCount = 0,
                        JunctionCount = 1,
                        NewestWriteLocal = sub.LastWriteTime,
                        CanSelect = false,
                        Reason = "NTFS 目录联接：已自动跳过遍历与任何清理操作",
                        ActionHint = "只读保护（不穿越联接）"
                    });
                    continue;
                }

                var st = SafetyGuard.MeasureDirectory(sub.FullName, ct);
                report.AccessDeniedCount += st.AccessDeniedCount;

                bool known = knownMeta.TryGetValue(sub.Name, out var meta);
                string title = known ? meta.Title : $"其他子目录 (.claude/{sub.Name})";
                string cat = known ? meta.Category : "只读诊断";
                string reason = known ? meta.Reason : "未知或扩展目录：遵循红队安全原则仅做只读展示，严禁猜测清理";
                if (st.JunctionCount > 0) reason += $"（内部已跳过 {st.JunctionCount} 个目录联接）";

                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.ClaudeCode,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = title,
                    Category = cat,
                    Path = sub.FullName,
                    SizeBytes = st.TotalBytes,
                    FileCount = st.FileCount,
                    JunctionCount = st.JunctionCount,
                    NewestWriteLocal = st.NewestWriteUtc == DateTime.MinValue ? sub.LastWriteTime : st.NewestWriteUtc.ToLocalTime(),
                    CanSelect = false,
                    Reason = reason,
                    ActionHint = "仅限只读诊断与空间雷达透视"
                });
            }
        }
        catch (UnauthorizedAccessException)
        {
            report.AccessDeniedCount++;
        }

        // O(1) core config / credentials transparency item
        string claudeSettings = Path.Combine(claudeRoot, "settings.json");
        if (File.Exists(claudeSettings))
        {
            AddProtectedInfoItem(list, ZoneId.ClaudeCode, "Claude 核心配置与凭据 (.claude/settings.json)",
                claudeRoot, "红区硬保护：包含账号配置、MCP 设置与凭据，严禁触碰");
        }

        report.Candidates = list
            .OrderByDescending(c => c.SizeBytes)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return report;
    }
    // === ZONE 5: AI Toolchains & Local Model Radar ===
    private static ZoneScanReport ScanAiToolchains(CleanerSettings settings, ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = new ZoneScanReport { Zone = ZoneId.AiToolchains, ProcessInfo = proc };
        var list = report.Candidates;
        int tempDays = settings.TempMinAgeDays;

        // 1. Safe Online: verified ephemeral package download caches (STRICTLY skip if NTFS Junction anywhere in ancestor chain!)
        void AddSharedPkgCache(string title, string path, int ageDays, string reason)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(path)) return;
            if (SafetyGuard.HasReparsePointInChain(path))
            {
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.AiToolchains,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = $"{title}（NTFS 联接已跳过）",
                    Category = "联接保护",
                    Path = path,
                    SizeBytes = 0,
                    JunctionCount = 1,
                    CanSelect = false,
                    Reason = "检测到该缓存目录或其祖先链包含 NTFS 目录联接（已重定向至其他磁盘），自动跳过防止重复统计与误操作",
                    ActionHint = "只读保护（联接）"
                });
                return;
            }
            AddOnlineSweepCandidate(report, ZoneId.AiToolchains, title, "AI 工具链缓存", path, ageDays, pruneEmpty: true, reason, ct);
        }

        AddSharedPkgCache(@"UV 全局包下载缓存 (AppData\Local\uv\cache)", Path.Combine(LocalApp, @"uv\cache"),
            Math.Max(tempDays, 7), $"超过 {Math.Max(tempDays, 7)} 天的 uv 下载缓存，清理后按需自动重下（不影响已建虚拟环境）");
        AddSharedPkgCache(@"Pip 全局下载缓存 (AppData\Local\pip\Cache)", Path.Combine(LocalApp, @"pip\Cache"),
            14, "超过 14 天的 Python pip 下载缓存");
        AddSharedPkgCache(@"NPM 全局下载缓存 (AppData\Local\npm-cache)", Path.Combine(LocalApp, "npm-cache"),
            14, "超过 14 天的 Node npm 下载缓存");
        AddSharedPkgCache(@"NPM 全局下载缓存 (AppData\Roaming\npm-cache)", Path.Combine(Roaming, "npm-cache"),
            14, "超过 14 天的 Node npm 下载缓存");
        AddSharedPkgCache(@"NuGet HTTP 下载缓存 (AppData\Local\NuGet\v3-cache)", Path.Combine(LocalApp, @"NuGet\v3-cache"),
            14, "超过 14 天的 .NET NuGet v3 HTTP 下载缓存（不触碰全局 .nuget\\packages 已还原包）");
        AddSharedPkgCache(@"NuGet 临时缓存 (AppData\Local\NuGet\Cache)", Path.Combine(LocalApp, @"NuGet\Cache"),
            14, "超过 14 天的 .NET NuGet 临时下载缓存");
        AddSharedPkgCache(@"Go 编译产物缓存 (AppData\Local\go-build)", Path.Combine(LocalApp, "go-build"),
            14, "超过 14 天的 Go 增量编译缓存（不触碰 go\\pkg\\mod 模块库，下次编译自动重建）");

        // 2. Strictly Read-Only Diagnostic Radar (NEVER auto-deleted, NEVER counted in reclaimable bytes!)
        void AddReadOnlyRadarDir(string title, string category, string path, string reason, string officialCmd = "")
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(path)) return;
            if (SafetyGuard.HasReparsePointInChain(path))
            {
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.AiToolchains,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = $"{title}（联接跳过）",
                    Category = category,
                    Path = path,
                    SizeBytes = 0,
                    JunctionCount = 1,
                    CanSelect = false,
                    OfficialCommand = officialCmd,
                    Reason = "目录或其祖先链含 NTFS 目录联接，仅记录不穿越",
                    ActionHint = "只读雷达"
                });
                return;
            }
            var st = SafetyGuard.MeasureDirectory(path, ct);
            report.AccessDeniedCount += st.AccessDeniedCount;
            if (st.TotalBytes <= 0 && st.FileCount == 0) return;
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.AiToolchains,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                Title = title,
                Category = category,
                Path = path,
                SizeBytes = st.TotalBytes,
                FileCount = st.FileCount,
                JunctionCount = st.JunctionCount,
                NewestWriteLocal = st.NewestWriteUtc == DateTime.MinValue ? Directory.GetLastWriteTime(path) : st.NewestWriteUtc.ToLocalTime(),
                CanSelect = false,
                OfficialCommand = officialCmd,
                Reason = reason,
                ActionHint = "仅限只读空间雷达查看，不参与自动清理"
            });
        }

        // pnpm & Bun stores: may use NTFS hardlinks — NEVER raw-sweep! Provide official prune commands.
        AddReadOnlyRadarDir(@"pnpm 内容寻址库 (AppData\Local\pnpm\store)", "硬链接只读雷达",
            Path.Combine(LocalApp, @"pnpm\store"),
            "只读诊断（不计入可释放量）：pnpm 使用 NTFS 硬链接，直接删文件会破坏离线安装且虚报释放空间；建议点「复制维护命令」在终端执行 pnpm store prune",
            "pnpm store prune");
        AddReadOnlyRadarDir(@"Bun 全局包缓存 (.bun\install\cache)", "硬链接只读雷达",
            Path.Combine(UserHome, @".bun\install\cache"),
            "只读诊断：Windows 下 Bun 安装缓存可能与项目 node_modules 共享硬链接，建议通过官方命令 bun pm cache rm 安全清理",
            "bun pm cache rm");

        // Modern language package/registry stores (strictly read-only + official CLI commands)
        AddReadOnlyRadarDir(@"NuGet 全局包库 (.nuget\packages)", "开发依赖雷达",
            Path.Combine(UserHome, @".nuget\packages"),
            "只读诊断：.NET 项目全局还原包库，断网时依赖此缓存；如需全面清理建议运行官方命令 dotnet nuget locals all --clear",
            "dotnet nuget locals all --clear");
        AddReadOnlyRadarDir(@"Cargo Rust 注册表缓存 (.cargo\registry)", "开发依赖雷达",
            Path.Combine(UserHome, @".cargo\registry"),
            "只读诊断：Rust crates 下载与索引缓存；清理单项目构建产物请在项目内执行 cargo clean",
            "cargo clean");
        AddReadOnlyRadarDir(@"Gradle 依赖与构建缓存 (.gradle\caches)", "开发依赖雷达",
            Path.Combine(UserHome, @".gradle\caches"),
            "只读诊断：Java / Android / Kotlin 依赖缓存；清理前需先停止后台守护进程 gradle --stop",
            "gradle --stop");
        AddReadOnlyRadarDir(@"Go 模块缓存 (go\pkg\mod)", "开发依赖雷达",
            Path.Combine(UserHome, @"go\pkg\mod"),
            "只读诊断：Go 已下载模块库，清空后下次编译会重新拉取；官方命令 go clean -modcache",
            "go clean -modcache");

        // Playwright & Puppeteer: pinned browser revisions — NEVER delete by age!
        string pwDir = Path.Combine(LocalApp, "ms-playwright");
        if (Directory.Exists(pwDir))
        {
            if (SafetyGuard.HasReparsePointInChain(pwDir))
            {
                AddReadOnlyRadarDir("Playwright 浏览器运行时", "浏览器只读雷达", pwDir,
                    "只读盘点：严禁按天数自动删除项目依赖的浏览器修订版");
            }
            else
            {
                var revs = new DirectoryInfo(pwDir).EnumerateDirectories().Select(d => d.Name).Take(6).ToList();
                string revHint = revs.Count > 0 ? $"（已安装：{string.Join(", ", revs)}{(revs.Count >= 6 ? "..." : "")}）" : "";
                AddReadOnlyRadarDir($"Playwright 浏览器运行时{revHint}", "浏览器只读雷达", pwDir,
                    "只读盘点：旧版本浏览器可能是其他项目锁定的离线测试依赖，严禁按天数自动删除；请用「空间雷达 · Treemap」按需核查");
            }
        }
        AddReadOnlyRadarDir(@"Puppeteer 浏览器缓存 (.cache\puppeteer)", "浏览器只读雷达",
            Path.Combine(UserHome, @".cache\puppeteer"),
            "只读盘点：严禁按天数自动删除项目依赖的浏览器修订版");

        // Local Model Caches: Hugging Face / PyTorch / ModelScope / Ollama / LM Studio — NEVER auto-delete weights or resumable .incomplete!
        AddReadOnlyRadarDir(@"Hugging Face 模型缓存 (.cache\huggingface)", "本地模型雷达",
            Path.Combine(UserHome, @".cache\huggingface"),
            "只读盘点：含模型权重、断点续传 .incomplete 与锁文件，严禁自动清理；可点「空间雷达」或使用官方命令 hf cache delete 交互式删除旧修订",
            "hf cache delete");
        AddReadOnlyRadarDir(@"PyTorch 模型权重缓存 (.cache\torch)", "本地模型雷达",
            Path.Combine(UserHome, @".cache\torch"),
            "只读盘点：PyTorch Hub 与预训练模型权重缓存，严禁自动删除；可用「空间雷达 · Treemap」查看大权重文件");
        AddReadOnlyRadarDir(@"ModelScope 模型缓存 (.cache\modelscope)", "本地模型雷达",
            Path.Combine(UserHome, @".cache\modelscope"),
            "只读盘点：本地模型权重与下载暂存，严禁自动删除");
        AddReadOnlyRadarDir(@"Ollama 本地模型库 (.ollama\models)", "本地模型雷达",
            Path.Combine(UserHome, @".ollama\models"),
            "只读盘点：如需移除旧模型请先查看 ollama list，再执行 ollama rm <model>",
            "ollama list");
        AddReadOnlyRadarDir(@"LM Studio 本地模型 (.cache\lm-studio)", "本地模型雷达",
            Path.Combine(UserHome, @".cache\lm-studio"),
            "只读盘点：本地模型权重库，请使用 LM Studio 内置管理卸载");

        report.Candidates = list
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.IsRecommended)
            .ThenByDescending(c => c.SizeBytes)
            .ToList();
        return report;
    }

    // === ZONE 6: AI IDEs (Cursor / Windsurf / Trae — Per-IDE Process Locking + Verified Top-Level Electron Caches + O(1) state.vscdb) ===
    private static ZoneScanReport ScanAiIdes(ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = new ZoneScanReport { Zone = ZoneId.AiIdes, ProcessInfo = proc };
        var list = report.Candidates;

        var ideSpecs = new (string Name, string RoamingDir, string ProcName)[]
        {
            ("Cursor", Path.Combine(Roaming, "Cursor"), "Cursor"),
            ("Windsurf", Path.Combine(Roaming, "Windsurf"), "Windsurf"),
            ("Trae", Path.Combine(Roaming, "Trae"), "Trae")
        };

        // Strictly verified top-level Electron cache directories ONLY (NEVER touches User/, extensions/, CachedExtensionVSIXs, Network, Local Storage!)
        string[] safeElectronSubdirs =
        {
            "Cache", "CachedData", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache",
            "DawnGraphiteCache", "DawnWebGPUCache", "blob_storage",
            @"Service Worker\CacheStorage", @"Crashpad\reports", @"Crashpad\pending"
        };

        foreach (var ide in ideSpecs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(ide.RoamingDir)) continue;
            if (SafetyGuard.HasReparsePointInChain(ide.RoamingDir))
            {
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.AiIdes,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = $"{ide.Name} 数据目录（NTFS 联接跳过）",
                    Category = "联接保护",
                    Path = ide.RoamingDir,
                    SizeBytes = 0,
                    JunctionCount = 1,
                    CanSelect = false,
                    Reason = "检测到该 IDE 根目录或其祖先链包含 NTFS 目录联接，已安全跳过"
                });
                continue;
            }

            bool thisIdeRunning = proc.RunningProcesses.Any(p => p.Equals(ide.ProcName, StringComparison.OrdinalIgnoreCase));

            // 1. Offline Cache (per-IDE lock so running Cursor never blocks cleaning exited Windsurf!)
            foreach (var sub in safeElectronSubdirs)
            {
                ct.ThrowIfCancellationRequested();
                string full = Path.Combine(ide.RoamingDir, sub);
                if (!Directory.Exists(full) || SafetyGuard.HasReparsePointInChain(full)) continue;
                var sw = SafetyGuard.PreviewSweepFiles(full, minAgeDays: 0, ct);
                report.AccessDeniedCount += sw.AccessDeniedCount;
                if (sw.EligibleBytes < 1024 * 1024) continue;

                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.AiIdes,
                    Tier = CleanTier.OfflineCache,
                    ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                    ProcessOwnerTag = ide.ProcName,
                    Title = $"{ide.Name} 离线缓存 / {sub}",
                    Category = "AI IDE 离线缓存",
                    Path = full,
                    SizeBytes = sw.EligibleBytes,
                    FileCount = sw.EligibleFiles,
                    LockedCount = sw.SkippedLocked,
                    NewestWriteLocal = sw.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : sw.NewestEligibleUtc.ToLocalTime(),
                    MinAgeDays = 0,
                    CanSelect = !thisIdeRunning,
                    Reason = thisIdeRunning
                        ? $"{ide.Name} 正在运行，已自动加锁；退出 {ide.Name} 后可安全清理（保留扩展、User 设置与登录态）"
                        : $"{ide.Name} 已退出，可安全清理渲染/着色器缓存（不删扩展、CachedExtensionVSIXs 与登录态）",
                    ActionHint = "清理内部缓存文件（保留目录骨架）"
                });
            }

            // 2. O(1) Read-Only Diagnostic: User\globalStorage\state.vscdb (+ wal/shm)
            string globalStorage = Path.Combine(ide.RoamingDir, @"User\globalStorage");
            string stateDb = Path.Combine(globalStorage, "state.vscdb");
            if (File.Exists(stateDb) && !SafetyGuard.HasReparsePointInChain(stateDb))
            {
                static long SafeLen(string p) { try { return File.Exists(p) ? new FileInfo(p).Length : 0; } catch { return 0; } }
                long dbBytes = SafeLen(stateDb) + SafeLen(stateDb + "-wal") + SafeLen(stateDb + "-shm") + SafeLen(stateDb + ".backup");
                if (dbBytes > 0)
                {
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.AiIdes,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        IsReadOnlyDiagnostic = true,
                        Title = $"{ide.Name} 状态数据库 (User/globalStorage/state.vscdb)",
                        Category = "SQLite 只读诊断",
                        Path = globalStorage,
                        SizeBytes = dbBytes,
                        FileCount = 1,
                        NewestWriteLocal = File.GetLastWriteTime(stateDb),
                        CanSelect = false,
                        Reason = "只读 O(1) 体积诊断：含 AI 对话索引、工作区状态与插件配置，严禁自动删库；体积过大时建议在 IDE 内清理旧历史",
                        ActionHint = "仅限只读诊断"
                    });
                }
            }

            // 3. Read-Only Radar: User\workspaceStorage
            string wsStorage = Path.Combine(ide.RoamingDir, @"User\workspaceStorage");
            if (Directory.Exists(wsStorage) && !SafetyGuard.HasReparsePointInChain(wsStorage))
            {
                var st = SafetyGuard.MeasureDirectory(wsStorage, ct);
                report.AccessDeniedCount += st.AccessDeniedCount;
                if (st.TotalBytes > 0)
                {
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.AiIdes,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        IsReadOnlyDiagnostic = true,
                        Title = $"{ide.Name} 工作区存储 (User/workspaceStorage)",
                        Category = "工作区只读雷达",
                        Path = wsStorage,
                        SizeBytes = st.TotalBytes,
                        FileCount = st.FileCount,
                        JunctionCount = st.JunctionCount,
                        NewestWriteLocal = st.NewestWriteUtc == DateTime.MinValue ? Directory.GetLastWriteTime(wsStorage) : st.NewestWriteUtc.ToLocalTime(),
                        CanSelect = false,
                        Reason = "只读盘点：含各项目聊天/索引缓存，可点「空间雷达」按项目体积下钻排查",
                        ActionHint = "仅限空间雷达只读透视"
                    });
                }
            }

            // 4. Red-Zone protection notice for extensions / CachedExtensionVSIXs
            AddProtectedInfoItem(list, ZoneId.AiIdes, $"{ide.Name} 核心配置、登录态与扩展 (User / CachedExtensionVSIXs)",
                Path.Combine(ide.RoamingDir, "User"), "红区硬保护：包含账号、设置、快捷键、扩展与 VSIX 离线缓存，绝不触碰");
        }

        report.Candidates = list
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.SizeBytes)
            .ToList();
        return report;
    }

    // === ZONE 7: Local AI Ecosystem, WSL2/Docker VHDX & Read-Only Community Packs (Strictly Read-Only — ZERO Deletions!) ===
    private static ZoneScanReport ScanLocalAiEcosystem(CleanerSettings settings, ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = new ZoneScanReport { Zone = ZoneId.LocalAiEcosystem, ProcessInfo = proc };
        var list = report.Candidates;

        void AddLocalRadarDir(string title, string category, string path, string reason)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(path)) return;
            if (SafetyGuard.HasReparsePointInChain(path))
            {
                list.Add(new CleanCandidate
                {
                    Zone = ZoneId.LocalAiEcosystem,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = $"{title}（联接跳过）",
                    Category = category,
                    Path = path,
                    SizeBytes = 0,
                    JunctionCount = 1,
                    CanSelect = false,
                    Reason = "目录或其祖先链包含 NTFS 目录联接，仅记录不穿越",
                    ActionHint = "只读雷达"
                });
                return;
            }
            var st = SafetyGuard.MeasureDirectory(path, ct);
            report.AccessDeniedCount += st.AccessDeniedCount;
            if (st.TotalBytes <= 0 && st.FileCount == 0) return;
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.LocalAiEcosystem,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                Title = title,
                Category = category,
                Path = path,
                SizeBytes = st.TotalBytes,
                FileCount = st.FileCount,
                JunctionCount = st.JunctionCount,
                NewestWriteLocal = st.NewestWriteUtc == DateTime.MinValue ? Directory.GetLastWriteTime(path) : st.NewestWriteUtc.ToLocalTime(),
                CanSelect = false,
                Reason = reason,
                ActionHint = "严格只读诊断（0 自动删除）"
            });
        }

        // 1. Cline / Roo Code / Continue agent plugin data across VS Code & AI IDEs
        var ideGlobalStorageParents = new (string HostName, string GlobalStoragePath)[]
        {
            ("VS Code", Path.Combine(Roaming, @"Code\User\globalStorage")),
            ("Cursor", Path.Combine(Roaming, @"Cursor\User\globalStorage")),
            ("Windsurf", Path.Combine(Roaming, @"Windsurf\User\globalStorage")),
            ("Trae", Path.Combine(Roaming, @"Trae\User\globalStorage"))
        };

        foreach (var (hostName, gs) in ideGlobalStorageParents)
        {
            if (!Directory.Exists(gs) || SafetyGuard.HasReparsePointInChain(gs)) continue;

            AddLocalRadarDir($"Cline 任务历史 ({hostName})", "AI 插件只读雷达",
                Path.Combine(gs, "saoudrizwan.claude-dev"),
                "只读盘点：Cline 历史任务快照与截图占用，建议在插件历史面板按需清理");
            AddLocalRadarDir($"Roo Code 任务历史 ({hostName})", "AI 插件只读雷达",
                Path.Combine(gs, "rooveterinaryinc.roo-cline"),
                "只读盘点：Roo Code 任务记录与检查点，严禁直接删目录；可用「空间雷达」查看明细");
        }
        AddLocalRadarDir(@"Continue 本地索引与配置 (.continue)", "AI 插件只读雷达",
            Path.Combine(UserHome, ".continue"),
            "只读盘点：含代码库向量索引与历史对话，严禁自动删除");

        // 2. WSL2 & Docker Desktop ext4.vhdx virtual disk bloat O(1) audit
        var vhdxRoots = new[]
        {
            Path.Combine(LocalApp, @"Docker\wsl"),
            Path.Combine(LocalApp, "wsl"),
            Path.Combine(LocalApp, "Packages")
        };
        list.AddRange(ScanVhdxFiles(vhdxRoots, ct));

        // 3. ComfyUI local assets (models / output — read-only!)
        var comfyCandidates = new List<string>
        {
            Path.Combine(UserHome, "ComfyUI"),
            Path.Combine(LocalApp, @"Programs\@comfyorgcomfyui-electron")
        };
        foreach (var ws in settings.ExtraWorkspaceRoots)
        {
            if (SafetyGuard.ValidateCustomRootPath(ws, out _) && Directory.Exists(ws))
                comfyCandidates.Add(Path.Combine(ws, "ComfyUI"));
        }
        foreach (var cRoot in comfyCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(cRoot) || SafetyGuard.HasReparsePointInChain(cRoot)) continue;
            AddLocalRadarDir($"ComfyUI 模型库 ({Path.GetFileName(cRoot)}/models)", "本地生成式 AI 雷达",
                Path.Combine(cRoot, "models"),
                "只读盘点：Checkpoint / LoRA / VAE 权重文件，严禁自动删除；点「空间雷达」查看大权重");
            AddLocalRadarDir($"ComfyUI 输出图库 ({Path.GetFileName(cRoot)}/output)", "本地生成式 AI 雷达",
                Path.Combine(cRoot, "output"),
                "只读盘点：历史生成图像/视频作品，严禁自动删除");
        }

        // 4. Controlled Read-Only Community Diagnostic Packs (%LOCALAPPDATA%\AICleaner\packs & app\packs)
        var packItems = DiagnosticPackLoader.ScanInstalledPacks(out int packDenied, ct);
        report.AccessDeniedCount += packDenied;
        list.AddRange(packItems);

        report.Candidates = list
            .OrderByDescending(c => c.SizeBytes)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return report;
    }

    // === ZONE 8: System C: & Multi-Drive Smart Audit (Safe Caches + Caution Alerts + Multi-Drive Radar) ===
    private static ZoneScanReport ScanSystemDrives(CleanerSettings settings, ZoneProcessInfo proc, CancellationToken ct)
    {
        var report = new ZoneScanReport { Zone = ZoneId.SystemDrives, ProcessInfo = proc };
        var list = report.Candidates;
        int tempFloorDays = Math.Max(settings.TempMinAgeDays, 3);
        int shaderDays = 7;

        // 1. GREEN SAFE ONLINE: Strictly hardcoded trusted user-space caches (NEVER arbitrary %TEMP% env redirects!)
        var trustedCaches = new (string Title, string Category, string Path, int MinDays, bool PruneEmpty, string Reason)[]
        {
            (@"用户临时目录 (AppData\Local\Temp)", "系统临时文件", Path.Combine(LocalApp, "Temp"), tempFloorDays, true,
                $"超过 {tempFloorDays} 天且未被占用的 Windows 用户临时文件，清理时自动跳过占用锁与全部 NTFS 联接"),
            (@"应用崩溃转储 (AppData\Local\CrashDumps)", "崩溃诊断转储", Path.Combine(LocalApp, "CrashDumps"), tempFloorDays, true,
                $"超过 {tempFloorDays} 天的应用崩溃 .dmp 内存转储文件（保留近 {tempFloorDays} 天便于排障）"),
            (@"Windows 错误报告归档 (WER\ReportArchive)", "错误报告归档", Path.Combine(LocalApp, @"Microsoft\Windows\WER\ReportArchive"), 7, true,
                "超过 7 天的 Windows 历史错误报告归档"),
            (@"Windows 错误报告队列 (WER\ReportQueue)", "错误报告归档", Path.Combine(LocalApp, @"Microsoft\Windows\WER\ReportQueue"), 7, true,
                "超过 7 天的 Windows 待传错误报告队列"),
            (@"DirectX 着色器缓存 (AppData\Local\D3DSCache)", "图形着色器缓存", Path.Combine(LocalApp, "D3DSCache"), shaderDays, false,
                "超过 7 天的 Windows DirectX 着色器缓存；清理后游戏/图形应用首次启动会按需自动重建"),
            (@"NVIDIA DX 着色器缓存 (NVIDIA\DXCache)", "GPU 着色器缓存", Path.Combine(LocalApp, @"NVIDIA\DXCache"), shaderDays, false,
                "超过 7 天的 NVIDIA DirectX 着色器缓存（保留目录骨架；下次启动游戏会按需重编）"),
            (@"NVIDIA OpenGL 缓存 (NVIDIA\GLCache)", "GPU 着色器缓存", Path.Combine(LocalApp, @"NVIDIA\GLCache"), shaderDays, false,
                "超过 7 天的 NVIDIA OpenGL 着色器缓存"),
            (@"NVIDIA 旧版着色器缓存 (NV_Cache)", "GPU 着色器缓存", Path.Combine(LocalApp, @"NVIDIA Corporation\NV_Cache"), shaderDays, false,
                "超过 7 天的 NVIDIA 传统着色器缓存"),
            (@"AMD DX 着色器缓存 (AMD\DxCache)", "GPU 着色器缓存", Path.Combine(LocalApp, @"AMD\DxCache"), shaderDays, false,
                "超过 7 天的 AMD DirectX 着色器缓存"),
            (@"AMD OpenGL 缓存 (AMD\GLCache)", "GPU 着色器缓存", Path.Combine(LocalApp, @"AMD\GLCache"), shaderDays, false,
                "超过 7 天的 AMD OpenGL 着色器缓存"),
            (@"Intel 着色器缓存 (Intel\ShaderCache)", "GPU 着色器缓存", Path.Combine(LocalApp, @"Intel\ShaderCache"), shaderDays, false,
                "超过 7 天的 Intel 核显着色器缓存")
        };

        var greenBag = new System.Collections.Concurrent.ConcurrentBag<CleanCandidate>();
        int deniedAccum = 0;
        int ioAccum = 0;
        Parallel.ForEach(trustedCaches, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, spec =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(spec.Path)) return;
            if (SafetyGuard.HasReparsePointInChain(spec.Path))
            {
                greenBag.Add(new CleanCandidate
                {
                    Zone = ZoneId.SystemDrives,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = $"{spec.Title}（NTFS 联接已跳过）",
                    Category = "联接保护",
                    Path = spec.Path,
                    SizeBytes = 0,
                    JunctionCount = 1,
                    CanSelect = false,
                    Reason = "目录或其祖先链含 NTFS 联接（可能已重定向至其他盘），安全跳过不清理"
                });
                return;
            }
            var sw = SafetyGuard.PreviewSweepFiles(spec.Path, spec.MinDays, ct);
            if (sw.AccessDeniedCount > 0) Interlocked.Add(ref deniedAccum, sw.AccessDeniedCount);
            if (sw.IoErrorCount > 0) Interlocked.Add(ref ioAccum, sw.IoErrorCount);
            if (sw.EligibleBytes < 1024 * 1024 && sw.EligibleFiles < 10) return;
            if (sw.EligibleBytes <= 0) return;

            bool wl = SettingsStore.IsWhitelisted(spec.Path, protectAncestors: false);
            string protNote = sw.SkippedProtected > 0 ? $" / 白名单保护 {sw.SkippedProtected}" : "";
            string extra = $"（跳过近期 {sw.SkippedRecent} / 联接 {sw.SkippedJunctions}{protNote}，清理时自动跳过占用锁）";
            greenBag.Add(new CleanCandidate
            {
                Zone = ZoneId.SystemDrives,
                Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.SafeOnline,
                ActionType = wl ? CleanActionType.None : CleanActionType.SweepExpiredFiles,
                Title = spec.Title,
                Category = spec.Category,
                Path = spec.Path,
                SizeBytes = sw.EligibleBytes,
                FileCount = sw.EligibleFiles,
                LockedCount = sw.SkippedLocked,
                RecentSkippedCount = sw.SkippedRecent,
                JunctionCount = sw.SkippedJunctions,
                NewestWriteLocal = sw.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : sw.NewestEligibleUtc.ToLocalTime(),
                MinAgeDays = spec.MinDays,
                PruneEmptySubdirs = spec.PruneEmpty,
                CanSelect = !wl,
                IsRecommended = !wl,
                IsUserWhitelisted = wl,
                Reason = wl ? "已加入用户白名单，永久保留" : (spec.Reason + extra),
                ActionHint = "直接安全清理超期未占用缓存文件"
            });
        });
        report.AccessDeniedCount += deniedAccum;
        report.IoErrorCount += ioAccum;
        list.AddRange(greenBag);

        // If %TEMP% env var was redirected away from standard %LOCALAPPDATA%\Temp, surface read-only notice ONLY (never auto-authorize!)
        string? envTemp = Environment.GetEnvironmentVariable("TEMP");
        if (!string.IsNullOrWhiteSpace(envTemp) &&
            SafetyGuard.TryNormalizePath(envTemp, out var envTempNorm) &&
            SafetyGuard.TryNormalizePath(Path.Combine(LocalApp, "Temp"), out var stdTempNorm) &&
            !envTempNorm.Equals(stdTempNorm, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(envTemp))
        {
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.SystemDrives,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                Title = $"自定义环境变量 %TEMP% 重定向目录 ({Path.GetFileName(envTemp.TrimEnd('\\'))})",
                Category = "只读安全提示",
                Path = envTemp,
                SizeBytes = 0,
                SizeOverrideText = Loc.IsEnglish ? "Read-Only" : "只读提示",
                CanSelect = false,
                Reason = "检测到系统环境变量 %TEMP% 被自定义重定向至非标准位置；为防环境变量劫持误删工作目录，不授予自动清理权限，可点「空间雷达」查看"
            });
        }

        // 2. YELLOW RECYCLE CANDIDATES:
        // 2A. Shallow Downloads folder large installers/images (distinguishing .msi/.msix vs unconfirmed .exe/.iso; NEVER recommended by default!)
        string dlDir = SafetyGuard.GetDownloadsFolderPath();
        if (Directory.Exists(dlDir) && !SafetyGuard.HasReparsePointInChain(dlDir))
        {
            var dlCutoffUtc = DateTime.UtcNow.AddDays(-Math.Max(settings.WorkspaceMinAgeDays, 14));
            try
            {
                foreach (var fi in new DirectoryInfo(dlDir).EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();
                    if (SafetyGuard.IsReparsePoint(fi)) continue;
                    string ext = fi.Extension;
                    if (!SafetyGuard.AllowedDownloadsInstallerExts.Contains(ext)) continue;
                    bool isDefinitiveInstaller = SafetyGuard.HighConfidenceInstallerExts.Contains(ext);
                    long minSize = isDefinitiveInstaller ? 50L * 1024 * 1024 : 100L * 1024 * 1024;
                    if (fi.Length < minSize || fi.LastWriteTimeUtc > dlCutoffUtc) continue;

                    bool wl = SettingsStore.IsWhitelisted(fi.FullName);
                    string roleTitle = isDefinitiveInstaller
                        ? $"下载目录安装包 · {fi.Name}"
                        : $"下载目录大型可执行/镜像 (请确认用途) · {fi.Name}";
                    string roleReason = isDefinitiveInstaller
                        ? $"位于下载目录且超过 {Math.Max(settings.WorkspaceMinAgeDays, 14)} 天未修改的 {ext.ToUpperInvariant()} 安装包；确认软件已安装完成可移入回收站"
                        : $"用途未确认的大型 {ext.ToUpperInvariant()} 文件（可能是绿色便携软件或系统恢复镜像，运行不更新修改时间）；移入回收站前请先人工核对！";
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.RecycleCandidate,
                        ActionType = wl ? CleanActionType.None : CleanActionType.RecycleDirectoryOrFile,
                        Title = roleTitle,
                        MinAgeDays = Math.Max(settings.WorkspaceMinAgeDays, 14),
                        Category = isDefinitiveInstaller ? "下载安装包" : "待确认大文件",
                        Path = fi.FullName,
                        SizeBytes = fi.Length,
                        FileCount = 1,
                        NewestWriteLocal = fi.LastWriteTime,
                        CanSelect = !wl,
                        IsRecommended = false, // NEVER auto-recommend Downloads executables/installers!
                        IsUserWhitelisted = wl,
                        EnforceActive72hFloor = true,
                        Reason = wl ? "已加入用户白名单，永久保留" : roleReason,
                        ActionHint = "移入 Windows 回收站（绝不静默永久删除）"
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (UnauthorizedAccessException) { report.AccessDeniedCount++; }
            catch { report.IoErrorCount++; }
        }

        // 2B. Cross-drive Marker-Gated build artifacts inside validated ExtraWorkspaceRoots (excludes bin!)
        ScanMarkerGatedWorkspaceBuildArtifacts(report, settings, ct);

        // 3. CAUTION ALERTS (IsCautionAlert = true -> distinct orange-red badge, NEVER auto-deletable, official CLI guidance)
        string sysRoot = SafetyGuard.SystemDriveRoot;
        string winDir = SafetyGuard.WindowsDir;
        string progData = SafetyGuard.ProgramDataDir;

        // 3A. All fixed drives health & low-space alert + one-click Treemap radar entry
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
            {
                ct.ThrowIfCancellationRequested();
                string letter = d.Name.TrimEnd('\\', ':');
                double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);
                double freeGb = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                double usedPct = totalGb > 0 ? (1.0 - freeGb / totalGb) * 100.0 : 0;
                bool isSys = d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase);
                bool low = freeGb < settings.LowSpaceAlertThresholdGB || (100.0 - usedPct) < 15.0;
                string volLabel = "";
                try { if (!string.IsNullOrWhiteSpace(d.VolumeLabel)) volLabel = $" ({d.VolumeLabel})"; } catch { }

                if (low)
                {
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        IsReadOnlyDiagnostic = true,
                        IsCautionAlert = true,
                        Title = $"磁盘空间警戒：{letter} 盘{(isSys ? " [系统盘]" : "")}{volLabel} 仅剩 {freeGb:F1} GB ({usedPct:F0}% 已用)",
                        Category = "磁盘低空间警戒",
                        Path = d.Name,
                        SizeBytes = d.TotalSize - d.AvailableFreeSpace,
                        SizeOverrideText = $"余 {freeGb:F1} GB",
                        CanSelect = false,
                        Reason = $"剩余空间已低于预警门槛（{settings.LowSpaceAlertThresholdGB} GB 或 15%），建议选中本行点「透视 / 空间雷达 · Treemap」按块定位占空间大户（绝不自动删整盘）"
                    });
                }
                else if (!isSys)
                {
                    // Non-system fixed drive healthy summary card -> instant one-click Treemap drill-down for D:/E:/F:...
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        IsReadOnlyDiagnostic = true,
                        Title = $"本地数据盘透视入口：{letter} 盘{volLabel}（已用 {usedPct:F0}% · 余 {freeGb:F1} GB / 共 {totalGb:F0} GB）",
                        Category = "多盘空间雷达",
                        Path = d.Name,
                        SizeBytes = 0,
                        SizeOverrideText = $"余 {freeGb:F1} GB",
                        CanSelect = false,
                        Reason = $"只读多盘入口：未纳入授权工作区的其他盘绝不越权删除；选中本行点「透视」或直接单击侧栏「{letter} 盘」即可用交互式 Treemap 空间地图逐层排查大文件"
                    });
                }

                // Probe pagefile.sys / swapfile.sys / hiberfil.sys on every local fixed drive (O(1) Win32 metadata, no 0 B lie!)
                void AddSystemRootFileAlert(string fileName, string titleZh, string reasonZh, string cmd = "")
                {
                    string fp = Path.Combine(d.Name, fileName);
                    string status = SafetyGuard.TryQueryHiddenSystemFileSize(fp, out long sz);
                    if (status == "missing") return;
                    string? ov = status == "ok" ? "" : (Loc.IsEnglish ? "Admin Req." : "需管理员查看");
                    list.Add(new CleanCandidate
                    {
                        Zone = ZoneId.SystemDrives,
                        Tier = CleanTier.ProtectedSkipped,
                        ActionType = CleanActionType.None,
                        IsReadOnlyDiagnostic = true,
                        IsCautionAlert = true,
                        Title = $"{titleZh} ({letter}:\\{fileName})",
                        Category = "系统高危警戒",
                        Path = fp,
                        SizeBytes = status == "ok" ? sz : 0,
                        SizeOverrideText = ov ?? "",
                        FileCount = 1,
                        CanSelect = false,
                        OfficialCommand = cmd,
                        Reason = reasonZh
                    });
                }

                AddSystemRootFileAlert("hiberfil.sys", "Windows 休眠镜像文件",
                    "高危警戒：严禁手动删除！需管理员终端调整：powercfg /h /type reduced 会缩减体积但关闭完全休眠（仅保留快速启动）；powercfg /h off 会彻底关闭休眠与快速启动",
                    "powercfg /h /type reduced");
                AddSystemRootFileAlert("pagefile.sys", "Windows 虚拟内存页面文件",
                    "高危警戒：系统内核实时锁定，严禁手动删除！如需从 C 盘迁移至其他盘，请通过「系统高级属性 -> 性能设置 -> 高级 -> 虚拟内存」安全调整");
                AddSystemRootFileAlert("swapfile.sys", "Windows UWP 应用交换文件",
                    "高危警戒：现代应用挂起内存交换文件，由系统内核托管，严禁手动删除");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { report.AccessDeniedCount++; }
        catch { report.IoErrorCount++; }

        // 3B. Critical Windows OS folders caution radar (ZERO heavy/misleading hardlink crawl on WinSxS!)
        void AddOsFolderCaution(string title, string path, string sizeLabel, string reason, string officialCmd = "", bool onlyIfExists = true)
        {
            if (onlyIfExists && !Directory.Exists(path)) return;
            list.Add(new CleanCandidate
            {
                Zone = ZoneId.SystemDrives,
                Tier = CleanTier.ProtectedSkipped,
                ActionType = CleanActionType.None,
                IsReadOnlyDiagnostic = true,
                IsCautionAlert = true,
                Title = title,
                Category = "系统高危警戒",
                Path = path,
                SizeBytes = 0,
                SizeOverrideText = sizeLabel,
                CanSelect = false,
                OfficialCommand = officialCmd,
                Reason = reason
            });
        }

        AddOsFolderCaution(@"Windows.old 系统升级回滚备份", Path.Combine(sysRoot, "Windows.old"),
            Loc.IsEnglish ? "OS Backup" : "系统旧版备份",
            "高危大户警戒（常占 15–30 GB）：严禁直接手工删除！确认系统升级稳定无需回退后，请运行 Windows 官方「磁盘清理 (cleanmgr) -> 清理系统文件 -> 以前的 Windows 安装」安全释放",
            "cleanmgr", onlyIfExists: true);

        AddOsFolderCaution(@"Windows 组件存储 (Windows\WinSxS)", Path.Combine(winDir, "WinSxS"),
            Loc.IsEnglish ? "Hardlinked" : "硬链接(勿手删)",
            "极高危警戒：WinSxS 含大量系统硬链接（资源管理器统计会虚高），手动删除必致系统崩溃蓝屏！如需瘦身请以管理员运行官方 DISM 命令（仅清理已替代旧组件，保留最近更新回滚能力）",
            "Dism.exe /Online /Cleanup-Image /StartComponentCleanup");

        AddOsFolderCaution(@"Windows MSI 安装/卸载库 (Windows\Installer)", Path.Combine(winDir, "Installer"),
            Loc.IsEnglish ? "Critical OS" : "高危核心库",
            "极高危警戒：保存已安装软件的 .msi/.msp 卸载与修复元数据，盲目删除会导致 Office / 驱动 / 大型软件永久无法卸载、修复或更新，严禁手删！");

        AddOsFolderCaution(@"软件修复安装缓存 (ProgramData\Package Cache)", Path.Combine(progData, "Package Cache"),
            Loc.IsEnglish ? "Repair Cache" : "修复核心库",
            "高危警戒：存放 Visual Studio / .NET / VC++ 运行库安装修复包，直接删除会导致后续版本修复或升级失败，建议由对应安装器自行管理");

        AddOsFolderCaution(@"Windows 更新下载缓存 (SoftwareDistribution\Download)", Path.Combine(winDir, @"SoftwareDistribution\Download"),
            Loc.IsEnglish ? "System Tool" : "需系统清理",
            "系统维护警戒：需先由 Windows 官方机制暂停更新服务后再清理，建议使用 Windows 磁盘清理（cleanmgr -> 清理系统文件 -> Windows 更新清理）或「系统 -> 存储感知」安全释放",
            "cleanmgr");

        string doCache = Path.Combine(progData, @"Microsoft\Windows\DeliveryOptimization\Cache");
        AddOsFolderCaution(@"Windows 传递优化缓存 (DeliveryOptimization)", doCache,
            Loc.IsEnglish ? "System Tool" : "需管理员命令",
            "系统维护警戒：P2P 更新分发缓存，需管理员 PowerShell 运行官方命令 Delete-DeliveryOptimizationCache -Force 安全释放（会清除已缓存的更新分发包）",
            "Delete-DeliveryOptimizationCache -Force");

        report.Candidates = list
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.IsCautionAlert)
            .ThenByDescending(c => c.IsRecommended)
            .ThenByDescending(c => c.SizeBytes)
            .ToList();
        return report;
    }

    private static void ScanMarkerGatedWorkspaceBuildArtifacts(ZoneScanReport report, CleanerSettings settings, CancellationToken ct)
    {
        var validWsRoots = settings.ExtraWorkspaceRoots
            .Where(r => SafetyGuard.ValidateCustomRootPath(r, out _) && Directory.Exists(r))
            .ToArray();
        if (validWsRoots.Length == 0) return;

        var targetDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "node_modules", ".next", ".nuxt", "target", "obj" };
        var skipDescent = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", ".venv", "venv", "node_modules", "target", "obj", "bin", "_缓存" };
        int ageDays = Math.Max(settings.WorkspaceMinAgeDays, 7);
        var cutoffUtc = DateTime.UtcNow.AddDays(-ageDays);
        long minBytes = Math.Max((long)settings.WorkspaceMinSizeMB * 1024L * 1024L, 100L * 1024 * 1024);

        var discovered = new List<(string Path, string Stack)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in validWsRoots)
        {
            ct.ThrowIfCancellationRequested();
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (curr, depth) = stack.Pop();
                if (depth > 4) continue;
                DirectoryInfo di;
                try { di = new DirectoryInfo(curr); } catch { continue; }
                if (SafetyGuard.IsReparsePoint(di)) continue;

                try
                {
                    foreach (var d in di.EnumerateDirectories())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (SafetyGuard.IsReparsePoint(d)) continue;
                        if (SafetyGuard.IsProtectedForTraversal(d.FullName)) continue;

                        if (targetDirs.Contains(d.Name))
                        {
                            if (SafetyGuard.IsAuthorizedMarkerGatedBuildArtifact(d.FullName, out var stackName) &&
                                SafetyGuard.TryNormalizePath(d.FullName, out var norm) &&
                                seen.Add(norm))
                            {
                                discovered.Add((d.FullName, stackName));
                            }
                            continue;
                        }
                        if (!skipDescent.Contains(d.Name) && depth + 1 <= 4)
                            stack.Push((d.FullName, depth + 1));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (UnauthorizedAccessException) { report.AccessDeniedCount++; }
                catch { report.IoErrorCount++; }
            }
        }

        if (discovered.Count == 0) return;
        var bag = new System.Collections.Concurrent.ConcurrentBag<CleanCandidate>();
        int denied = 0;
        int ioErrs = 0;
        Parallel.ForEach(discovered, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, item =>
        {
            ct.ThrowIfCancellationRequested();
            var st = SafetyGuard.MeasureDirectory(item.Path, ct, checkProtectedDescendants: true);
            if (st.AccessDeniedCount > 0 || st.IoErrorCount > 0)
            {
                if (st.AccessDeniedCount > 0) Interlocked.Add(ref denied, st.AccessDeniedCount);
                if (st.IoErrorCount > 0) Interlocked.Add(ref ioErrs, st.IoErrorCount);
                return; // Red-team rule: incomplete/restricted build trees are skipped for recycling!
            }
            if (st.ProtectedDescendantCount > 0 || st.JunctionCount > 0 || st.TotalBytes < minBytes || st.NewestWriteUtc > cutoffUtc) return;

            string projName = Path.GetFileName(Path.GetDirectoryName(item.Path) ?? "") ?? "";
            string leaf = Path.GetFileName(item.Path);
            string drive = Path.GetPathRoot(item.Path)?.TrimEnd('\\') ?? "";
            bag.Add(new CleanCandidate
            {
                Zone = ZoneId.SystemDrives,
                Tier = CleanTier.RecycleCandidate,
                ActionType = CleanActionType.RecycleDirectoryOrFile,
                Title = $"[{drive}] 过期构建产物 ({item.Stack}) · {projName}\\{leaf}",
                MinAgeDays = ageDays,
                Category = "跨盘开发构建缓存",
                Path = item.Path,
                SizeBytes = st.TotalBytes,
                FileCount = st.FileCount,
                NewestWriteLocal = st.NewestWriteUtc.ToLocalTime(),
                CanSelect = true,
                IsRecommended = false,
                EnforceActive72hFloor = true,
                Reason = $"已验证同级存在 {item.Stack} 项目标记、整树无联接且全部子文件超 {ageDays} 天未改动；移入回收站后下次可通过依赖安装/构建自动再生",
                ActionHint = "移入 Windows 回收站（不含源代码，绝不静默永久删除）"
            });
        });
        report.AccessDeniedCount += denied;
        report.IoErrorCount += ioErrs;
        report.Candidates.AddRange(bag);
    }

    /// <summary>Testable O(1) shallow scanner for WSL2 / Docker Desktop .vhdx virtual disk files (never follows junctions, strictly read-only).</summary>
    public static List<CleanCandidate> ScanVhdxFiles(IEnumerable<string> roots, CancellationToken ct = default)
    {
        var found = new List<CleanCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || SafetyGuard.HasReparsePointInChain(root))
                continue;

            bool isPackagesRoot = Path.GetFileName(root.TrimEnd('\\', '/')).Equals("Packages", StringComparison.OrdinalIgnoreCase);
            if (isPackagesRoot)
            {
                try
                {
                    foreach (var pkg in new DirectoryInfo(root).EnumerateDirectories())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (SafetyGuard.IsReparsePoint(pkg)) continue;
                        string ls = Path.Combine(pkg.FullName, "LocalState");
                        if (!Directory.Exists(ls) || SafetyGuard.IsReparsePoint(ls)) continue;
                        AddVhdxDirectFiles(ls, $"WSL2 虚拟磁盘 ({pkg.Name})", found, seen);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                continue;
            }

            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((root, 0));
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (curr, depth) = queue.Dequeue();
                if (depth > 3) continue;
                if (SafetyGuard.IsReparsePoint(curr)) continue;

                string labelPrefix = curr.Contains("Docker", StringComparison.OrdinalIgnoreCase)
                    ? "Docker Desktop 虚拟磁盘"
                    : "WSL2 虚拟磁盘";
                AddVhdxDirectFiles(curr, labelPrefix, found, seen);

                if (depth < 3)
                {
                    try
                    {
                        foreach (var sub in new DirectoryInfo(curr).EnumerateDirectories())
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!SafetyGuard.IsReparsePoint(sub))
                                queue.Enqueue((sub.FullName, depth + 1));
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
        }
        return found;
    }

    private static void AddVhdxDirectFiles(string dir, string labelPrefix, List<CleanCandidate> dest, HashSet<string> seen)
    {
        try
        {
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*.vhdx"))
            {
                if (SafetyGuard.IsReparsePoint(fi)) continue;
                string norm = SafetyGuard.NormalizePath(fi.FullName);
                if (string.IsNullOrEmpty(norm) || !seen.Add(norm)) continue;
                if (fi.Length <= 0) continue;

                string parentName = Path.GetFileName(dir.TrimEnd('\\', '/'));
                dest.Add(new CleanCandidate
                {
                    Zone = ZoneId.LocalAiEcosystem,
                    Tier = CleanTier.ProtectedSkipped,
                    ActionType = CleanActionType.None,
                    IsReadOnlyDiagnostic = true,
                    Title = $"{labelPrefix} ({parentName}/{fi.Name})",
                    Category = "WSL2 / Docker 虚拟盘",
                    Path = fi.FullName,
                    SizeBytes = fi.Length,
                    FileCount = 1,
                    NewestWriteLocal = fi.LastWriteTime,
                    CanSelect = false,
                    OfficialCommand = labelPrefix.Contains("Docker", StringComparison.OrdinalIgnoreCase)
                        ? "docker system prune && wsl --shutdown"
                        : "wsl --shutdown",
                    Reason = "严格只读诊断：展示文件逻辑大小（稀疏虚拟盘实际占用可能更小，不计入可释放量）；安全压缩步骤：先在终端运行 wsl --shutdown，再执行 Optimize-VHD -Mode Full 或 diskpart compact vdisk（绝不直接删文件！）",
                    ActionHint = "只读虚拟盘巡检（绝不删除）"
                });
            }
        }
        catch { }
    }

    private static void AddOnlineSweepCandidate(
        ZoneScanReport report, ZoneId zone, string title, string category,
        string path, int minAgeDays, bool pruneEmpty, string reason, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(path)) return;
        var sw = SafetyGuard.PreviewSweepFiles(path, minAgeDays, ct);
        report.AccessDeniedCount += sw.AccessDeniedCount;
        report.IoErrorCount += sw.IoErrorCount;
        if (sw.EligibleBytes <= 0 && sw.EligibleFiles <= 0) return;

        bool wl = SettingsStore.IsWhitelisted(path, protectAncestors: false);
        string protNote = sw.SkippedProtected > 0 ? $" / 白名单保护 {sw.SkippedProtected}" : "";
        string extra = $"（跳过近期 {sw.SkippedRecent} / 联接 {sw.SkippedJunctions}{protNote}，清理时自动跳过占用文件）";
        report.Candidates.Add(new CleanCandidate
        {
            Zone = zone,
            Tier = wl ? CleanTier.ProtectedSkipped : CleanTier.SafeOnline,
            ActionType = wl ? CleanActionType.None : CleanActionType.SweepExpiredFiles,
            Title = title,
            Category = category,
            Path = path,
            SizeBytes = sw.EligibleBytes,
            FileCount = sw.EligibleFiles,
            LockedCount = sw.SkippedLocked,
            RecentSkippedCount = sw.SkippedRecent,
            JunctionCount = sw.SkippedJunctions,
            NewestWriteLocal = sw.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : sw.NewestEligibleUtc.ToLocalTime(),
            MinAgeDays = minAgeDays,
            PruneEmptySubdirs = pruneEmpty,
            CanSelect = !wl,
            IsRecommended = !wl,
            IsUserWhitelisted = wl,
            Reason = wl ? "已加入用户白名单，永久保留" : (reason + extra),
            ActionHint = "直接安全清理超期未占用文件"
        });
    }

    private static void AddOfflineSingleDir(
        ZoneScanReport report, ZoneId zone, bool appRunning,
        string title, string path, int minAgeDays, string reason, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Directory.Exists(path)) return;
        var sw = SafetyGuard.PreviewSweepFiles(path, minAgeDays, ct);
        report.AccessDeniedCount += sw.AccessDeniedCount;
        report.IoErrorCount += sw.IoErrorCount;
        if (sw.EligibleBytes <= 0 && sw.EligibleFiles <= 0) return;

        report.Candidates.Add(new CleanCandidate
        {
            Zone = zone,
            Tier = CleanTier.OfflineCache,
            ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
            Title = title,
            Category = "离线浏览器/日志缓存",
            Path = path,
            SizeBytes = sw.EligibleBytes,
            FileCount = sw.EligibleFiles,
            LockedCount = sw.SkippedLocked,
            NewestWriteLocal = sw.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : sw.NewestEligibleUtc.ToLocalTime(),
            MinAgeDays = minAgeDays,
            CanSelect = !appRunning,
            Reason = appRunning ? "当前应用正在运行，已自动加锁；请正常退出应用后刷新再清理" : reason,
            ActionHint = "清理内部缓存文件（保留目录骨架与联接）"
        });
    }

    private static void AddOfflineCacheDirs(
        ZoneScanReport report, ZoneId zone, bool appRunning,
        string baseDir, string[] subNames, string groupTitle, CancellationToken ct)
    {
        if (!Directory.Exists(baseDir)) return;
        var existing = subNames
            .Select(sub => (Sub: sub, Full: Path.Combine(baseDir, sub)))
            .Where(x => Directory.Exists(x.Full))
            .ToArray();
        if (existing.Length == 0) return;

        var bag = new System.Collections.Concurrent.ConcurrentBag<CleanCandidate>();
        int deniedAccum = 0;
        int ioAccum = 0;
        Parallel.ForEach(existing, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, x =>
        {
            ct.ThrowIfCancellationRequested();
            var sw = SafetyGuard.PreviewSweepFiles(x.Full, minAgeDays: 0, ct);
            if (sw.AccessDeniedCount > 0) Interlocked.Add(ref deniedAccum, sw.AccessDeniedCount);
            if (sw.IoErrorCount > 0) Interlocked.Add(ref ioAccum, sw.IoErrorCount);
            if (sw.EligibleBytes < 1024 * 1024) return;

            bag.Add(new CleanCandidate
            {
                Zone = zone,
                Tier = CleanTier.OfflineCache,
                ActionType = CleanActionType.OfflineSweepFilesKeepSkeleton,
                Title = $"{groupTitle} / {x.Sub}",
                Category = "离线浏览器缓存",
                Path = x.Full,
                SizeBytes = sw.EligibleBytes,
                FileCount = sw.EligibleFiles,
                LockedCount = sw.SkippedLocked,
                NewestWriteLocal = sw.NewestEligibleUtc == DateTime.MinValue ? DateTime.MinValue : sw.NewestEligibleUtc.ToLocalTime(),
                MinAgeDays = 0,
                CanSelect = !appRunning,
                Reason = appRunning ? "应用运行中自动加锁；正常退出该应用后可安全清理（保留登录态）" : "应用已退出，可安全清理渲染/网页缓存（不删 Cookies/登录态）",
                ActionHint = "清理内部缓存文件（保留目录骨架）"
            });
        });

        report.AccessDeniedCount += deniedAccum;
        report.IoErrorCount += ioAccum;
        var existingKeys = new HashSet<string>(report.Candidates.Select(c => c.StableKey), StringComparer.OrdinalIgnoreCase);
        foreach (var cand in bag.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase))
        {
            if (existingKeys.Add(cand.StableKey))
                report.Candidates.Add(cand);
        }
    }

    private static void AddCodexSqliteTelemetryItem(List<CleanCandidate> list)
    {
        string codexDir = Path.Combine(UserHome, ".codex");
        if (!Directory.Exists(codexDir)) return;

        // O(1) FileInfo.Length inspection (<0.2ms, zero recursive crawl!)
        static long SafeFileLen(string p)
        {
            try { return File.Exists(p) ? new FileInfo(p).Length : 0; } catch { return 0; }
        }

        long threadDb = SafeFileLen(Path.Combine(codexDir, "thread_history_1.sqlite"))
                      + SafeFileLen(Path.Combine(codexDir, "thread_history_1.sqlite-wal"));
        long logsDb = SafeFileLen(Path.Combine(codexDir, "logs_2.sqlite"))
                    + SafeFileLen(Path.Combine(codexDir, "logs_2.sqlite-wal"));
        long stateDb = SafeFileLen(Path.Combine(codexDir, "state_5.sqlite"))
                     + SafeFileLen(Path.Combine(codexDir, "state_5.sqlite-wal"));
        long totalDb = threadDb + logsDb + stateDb;

        string telemetry = totalDb > 0
            ? $"红区硬保护：含会话库 thread_history ({CleanCandidate.FormatBytes(threadDb)})、logs_2 ({CleanCandidate.FormatBytes(logsDb)}) 与 7 个联接；依 openai/codex #51361/#34061 建议严禁删库，可右键「透视大文件」只读查看"
            : "红区硬保护：会话 SQLite、插件、技能与 7 个目录联接";

        list.Add(new CleanCandidate
        {
            Zone = ZoneId.GptCodex,
            Tier = CleanTier.ProtectedSkipped,
            ActionType = CleanActionType.None,
            Title = @"Codex 核心目录与 SQLite 数据库 (%USERPROFILE%\.codex)",
            Category = "红区保护项",
            Path = codexDir,
            SizeBytes = totalDb,
            FileCount = 0,
            CanSelect = false,
            Reason = telemetry,
            ActionHint = "仅限只读诊断，绝不自动删除"
        });
    }

    private static void AddProtectedInfoItem(List<CleanCandidate> list, ZoneId zone, string title, string path, string reason)
    {
        if (!Directory.Exists(path)) return;
        // Fast O(1) info entry: avoid scanning 100k+ files inside protected runtimes/profiles/.codex!
        list.Add(new CleanCandidate
        {
            Zone = zone,
            Tier = CleanTier.ProtectedSkipped,
            ActionType = CleanActionType.None,
            Title = title,
            Category = "红区保护项",
            Path = path,
            SizeBytes = 0,
            FileCount = 0,
            NewestWriteLocal = Directory.GetLastWriteTime(path),
            CanSelect = false,
            Reason = reason
        });
    }
}
