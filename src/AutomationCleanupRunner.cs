using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AICleaner;

internal static class AutomationCleanupRunner
{
    private enum Mode { DailySafe, ScheduledTemp, WorkspaceAudit, OfflineBrowserCache }

    // A request may narrow an installed rule. Paths from stdin never become executable candidates.
    private sealed class Request
    {
        public required Mode Mode { get; init; }
        public string? TempRoot { get; init; }
        public string[] PackageCacheRoots { get; init; } = [];
        public string[] WorkspaceRoots { get; init; } = [];
        public string? BrowserCacheRoot { get; init; }
        public string? DesktopLogsRoot { get; init; }
        public string[] ExtraProtectedSubtrees { get; init; } = [];
        public int TempMinAgeDays { get; init; } = -1;
        public int PackageCacheMinAgeDays { get; init; } = 14;
        public int WorkspaceMinAgeDays { get; init; } = 7;
        public int DesktopLogsMinAgeDays { get; init; } = 3;
        public int MinSizeMB { get; init; } = 200;
        public bool SkipWorkspaceScratchInDaily { get; init; }
    }

    private static readonly JsonSerializerOptions Protocol = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal static int Run(bool apply)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
            throw new ArgumentException("Use the bundled CodexCleaner.ps1 adapter with redirected UTF-8 streams.");
        Console.InputEncoding = new UTF8Encoding(false);
        var request = JsonSerializer.Deserialize<Request>(Console.ReadLine() ?? "", Protocol)
            ?? throw new ArgumentException("Missing automation request.");
        if (SettingsStore.IsSettingsCorrupted)
            throw new InvalidDataException("GUI settings could not be read. Repair the settings before continuing.");
        var settings = SettingsStore.Load();
        var items = BuildPlan(request, settings);
        Reply(new
        {
            mode = request.Mode.ToString(),
            rows = items.Select((c, i) => new { id = i + 1, c.Title, c.Path, c.SizeBytes, c.FileCount, action = c.ActionType.ToString() })
        });
        if (!apply) return 0;

        // Keep the reviewed plan in this process until selection. A closed pipe cancels the operation.
        string? selection = Console.ReadLine();
        if (selection == null) return 0;
        int[] indices = JsonSerializer.Deserialize<int[]>(selection, Protocol)
            ?? throw new ArgumentException("Expected selected row numbers.");
        if (indices.Distinct().Count() != indices.Length || indices.Any(i => i < 1 || i > items.Count))
            throw new ArgumentException("Invalid or duplicate selection. No items were executed.");
        if (indices.Length == 0) { Reply(new { cancelled = true }); return 0; }
        if (SafetyGuard.RequiresLargeCleanupConfirmation(indices.Select(i => items[i - 1])))
            throw new InvalidOperationException("Large direct cleanup requires the second confirmation in the GUI.");

        var audit = new CleanRunAudit { Zone = request.Mode.ToString(), SelectedCount = indices.Length };
        foreach (int index in indices)
        {
            var result = SafetyGuard.ExecuteCandidate(items[index - 1]);
            audit.Outcomes.Add(result);
            audit.TotalFreedBytes += result.FreedBytes;
            audit.TotalRecycledBytes += result.RecycledBytes;
        }
        SafetyGuard.WriteAuditLog(audit);
        SettingsStore.RecordCumulativeTotals(audit.TotalFreedBytes, audit.TotalRecycledBytes);
        Reply(audit);
        return audit.Outcomes.All(r => r.Succeeded && !r.Blocked && r.ErrorCount == 0) ? 0 : 3;
    }

    private sealed record Roots(string Temp, bool UseDefaultTemp, HashSet<string> Packages,
        bool IncludeToolchains, HashSet<string> Workspaces, string Browser, string Logs);

    private static Roots ResolveRoots(Request r, CleanerSettings settings)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string cache = settings.CustomCodexCacheRoot;
        string defaultTemp = Normalize(Path.Combine(local, "CodexCleaner", "temp"));
        string temp = defaultTemp;
        if (r.Mode is Mode.DailySafe or Mode.ScheduledTemp && !string.IsNullOrWhiteSpace(r.TempRoot))
        {
            temp = Normalize(r.TempRoot);
            if (temp != defaultTemp && (string.IsNullOrWhiteSpace(cache) || temp != Normalize(Path.Combine(cache, "temp"))))
                throw new ArgumentException("Register this custom temp root in the GUI before requesting it.");
        }
        var standardPackages = new[] { Path.Combine(local, "uv", "cache"), Path.Combine(local, "pip", "Cache") };
        var officialPackages = standardPackages.Concat(new[] { Path.Combine(local, "npm-cache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm-cache") }).ToArray();
        var allowedPackages = officialPackages.ToList();
        if (!string.IsNullOrEmpty(cache))
            allowedPackages.AddRange(new[] { "pip", "npm", "uv" }.Select(n => Path.Combine(cache, n)));
        var packageRoots = r.Mode == Mode.DailySafe
            ? PickRoots(r.PackageCacheRoots, standardPackages, allowedPackages, "PackageCacheRoots") : [];
        var workRoots = r.Mode is Mode.DailySafe or Mode.WorkspaceAudit
            ? PickRoots(r.WorkspaceRoots, [], settings.ExtraWorkspaceRoots, "WorkspaceRoots") : [];
        return new Roots(temp, temp == defaultTemp, packageRoots, officialPackages.Any(p => packageRoots.Contains(Normalize(p))),
            workRoots, OfflineRoot("browser-cache", r.BrowserCacheRoot), OfflineRoot("desktop-logs", r.DesktopLogsRoot));

        string OfflineRoot(string name, string? requested)
        {
            if (r.Mode != Mode.OfflineBrowserCache || string.IsNullOrWhiteSpace(requested)) return "";
            if (string.IsNullOrWhiteSpace(cache) || Normalize(requested) != Normalize(Path.Combine(cache, name)))
                throw new ArgumentException($"Register the parent of {name} as the GUI Codex cache root.");
            return Normalize(requested);
        }
    }

    private static List<CleanCandidate> BuildPlan(Request r, CleanerSettings settings)
    {
        if (r.TempMinAgeDays is < -1 or > 36500 ||
            new[] { r.PackageCacheMinAgeDays, r.WorkspaceMinAgeDays, r.DesktopLogsMinAgeDays }.Any(d => d is < 0 or > 36500)
            || r.MinSizeMB < 0)
            throw new ArgumentException("Invalid age or size threshold.");
        var roots = ResolveRoots(r, settings);
        if ((r.Mode == Mode.WorkspaceAudit && roots.Workspaces.Count == 0) ||
            (r.Mode == Mode.OfflineBrowserCache && roots.Browser.Length == 0 && roots.Logs.Length == 0))
            return [];
        string[] protectedRoots = r.ExtraProtectedSubtrees.Select(Normalize).ToArray();

        var zones = new List<ZoneId> { ZoneId.GptCodex };
        if (roots.IncludeToolchains)
            zones.Add(ZoneId.AiToolchains);
        var items = new List<CleanCandidate>();
        var seen = new HashSet<(CleanActionType, string)>();
        foreach (var z in zones)
        {
            var report = ZoneScanner.ScanZone(z, codexTempOnly: r.Mode == Mode.ScheduledTemp, useDefaultCodexTemp: roots.UseDefaultTemp);
            if (report.Status != ScanStatus.Ok)
                throw new IOException($"Incomplete {z} scan ({report.Status}). No cleanup was started.");
            if (r.Mode == Mode.OfflineBrowserCache && report.ProcessInfo.IsRunning)
                throw new InvalidOperationException("Exit ChatGPT and Codex before offline cleanup.");
            foreach (var item in report.Candidates.Where(c => c.CanSelect && c.ExecutionPlan != null))
            {
                string path = Normalize(item.Path);
                int? days = item.ActionType switch
                {
                    CleanActionType.SweepExpiredFiles when path == roots.Temp && r.Mode is Mode.DailySafe or Mode.ScheduledTemp
                        => Math.Max(r.Mode == Mode.ScheduledTemp ? 7 : 0, r.TempMinAgeDays),
                    CleanActionType.SweepExpiredFiles when r.Mode == Mode.DailySafe && roots.Packages.Contains(path)
                        => r.PackageCacheMinAgeDays,
                    CleanActionType.RecycleBatchDirectories when r.Mode == Mode.DailySafe && !r.SkipWorkspaceScratchInDaily && roots.Workspaces.Count > 0 => 0,
                    CleanActionType.RecycleDirectoryOrFile when r.Mode == Mode.WorkspaceAudit &&
                        item.SizeBytes >= (long)(item.ExecutionPlan!.Targets.Any(t => t.IsDirectory) ? r.MinSizeMB : 50) * 1024 * 1024
                        => r.WorkspaceMinAgeDays,
                    CleanActionType.OfflineSweepFilesKeepSkeleton when r.Mode == Mode.OfflineBrowserCache && path == roots.Browser => 0,
                    CleanActionType.OfflineSweepFilesKeepSkeleton when r.Mode == Mode.OfflineBrowserCache && path == roots.Logs => r.DesktopLogsMinAgeDays,
                    _ => null
                };
                if (!days.HasValue || !seen.Add((item.ActionType, path))) continue;
                bool workspace = item.ActionType is CleanActionType.RecycleBatchDirectories or CleanActionType.RecycleDirectoryOrFile;
                if (CleanupExecutionPlan.TryRestrict(item, days.Value, t =>
                    {
                        string p = Normalize(t.Path);
                        return (!workspace || roots.Workspaces.Any(w => Inside(p, w))) &&
                               !protectedRoots.Any(w => Inside(p, w) || Inside(w, p));
                    }, out _))
                    items.Add(item);
            }
        }
        return items;

    }

    internal static void CheckLegacyScopes(string fixtureRoot, Action<string, bool> assert)
    {
        var settings = new CleanerSettings { CustomCodexCacheRoot = Path.Combine(fixtureRoot, "custom"), ExtraWorkspaceRoots = [fixtureRoot] };
        var daily = ResolveRoots(new Request { Mode = Mode.DailySafe }, settings);
        var scheduled = ResolveRoots(new Request { Mode = Mode.ScheduledTemp }, settings);
        var offline = ResolveRoots(new Request { Mode = Mode.OfflineBrowserCache }, settings);
        var workspace = ResolveRoots(new Request { Mode = Mode.WorkspaceAudit }, settings);
        assert("v35_automation_legacy_default_scope", daily.UseDefaultTemp && daily.Workspaces.Count == 0 &&
            daily.Packages.Count == 2 && scheduled.UseDefaultTemp && scheduled.Packages.Count == 0 &&
            offline.Browser.Length == 0 && offline.Logs.Length == 0 && workspace.Workspaces.Count == 0);
        string customTemp = Path.Combine(settings.CustomCodexCacheRoot, "temp");
        var explicitDaily = ResolveRoots(new Request { Mode = Mode.DailySafe, TempRoot = customTemp, WorkspaceRoots = [fixtureRoot] }, settings);
        string browser = Path.Combine(settings.CustomCodexCacheRoot, "browser-cache");
        var browserOnly = ResolveRoots(new Request { Mode = Mode.OfflineBrowserCache, BrowserCacheRoot = browser }, settings);
        assert("v35_automation_explicit_scope", explicitDaily.Temp == Normalize(customTemp) &&
            explicitDaily.Workspaces.SetEquals([Normalize(fixtureRoot)]) && browserOnly.Browser == Normalize(browser) && browserOnly.Logs.Length == 0);
        assert("v35_default_temp_execution_rule", SafetyGuard.IsAuthorizedExecutionTarget(new CleanCandidate
            { Zone = ZoneId.GptCodex, ActionType = CleanActionType.SweepExpiredFiles, Path = daily.Temp }, out _));

        string isolated = Directory.CreateDirectory(Path.Combine(fixtureRoot, "automation-fixture")).FullName;
        using var settingsScope = SettingsStore.EnterIsolatedTestScope(Path.Combine(isolated, "policy.json"));
        settings = new CleanerSettings { CustomCodexCacheRoot = isolated, TempMinAgeDays = 3 };
        SettingsStore.Save(settings);
        string temp = Directory.CreateDirectory(Path.Combine(isolated, "temp")).FullName;
        string Sample(string name, int days)
        {
            string file = Path.Combine(temp, name);
            File.WriteAllText(file, name);
            var timestamp = DateTime.UtcNow.AddDays(-days);
            File.SetCreationTimeUtc(file, timestamp);
            File.SetLastWriteTimeUtc(file, timestamp);
            return file;
        }
        string expired = Sample("expired.tmp", 30);
        string retained = Sample("retained.tmp", 4);
        string protectedFile = Sample("protected.tmp", 30);
        var rows = BuildPlan(new Request { Mode = Mode.ScheduledTemp, TempRoot = temp, ExtraProtectedSubtrees = [protectedFile] }, settings);
        string afterPreview = Sample("after-preview.tmp", 30);
        bool isolatedPlan = rows.Count == 1 && rows[0].ExecutionPlan?.Targets.Count == 1 &&
            Normalize(rows[0].ExecutionPlan!.Targets[0].Path) == Normalize(expired);
        var outcome = isolatedPlan ? SafetyGuard.ExecuteCandidate(rows[0]) : null;
        assert("v35_automation_executes_only_restricted_fixture_plan", outcome?.CleanedFiles == 1 && !File.Exists(expired) &&
            File.Exists(retained) && File.Exists(protectedFile) && File.Exists(afterPreview));
    }

    private static HashSet<string> PickRoots(string[] requested, IEnumerable<string> defaults, IEnumerable<string> allowed, string field)
    {
        var roots = (requested.Length > 0 ? requested.AsEnumerable() : defaults).Select(Normalize).ToHashSet();
        if (!roots.IsSubsetOf(allowed.Select(Normalize)))
            throw new ArgumentException($"{field} includes an unregistered root. Check the GUI workspace/cache settings.");
        return roots;
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !SafetyGuard.TryNormalizePath(path, out var normalized))
            throw new ArgumentException("Expected a fully qualified local path beneath a drive root.");
        return normalized;
    }

    private static bool Inside(string path, string root) =>
        path == root || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void Reply<T>(T value)
    {
        Console.WriteLine(JsonSerializer.Serialize(value, Protocol));
        Console.Out.Flush();
    }
}
