using System.IO;
using System.Collections.ObjectModel;

namespace AICleaner;

internal sealed class PlannedTarget
{
    private readonly HashSet<SafeFileSnapshot>? _files;
    internal string AuthorizedRoot { get; }
    internal SafeFileSnapshot Snapshot { get; }
    internal string Path => Snapshot.FullPath;
    internal bool IsDirectory => Snapshot.IsDirectory;
    internal long Bytes { get; }
    internal long FileCount { get; }
    internal DateTime NewestUtc { get; }
    internal IReadOnlyList<SafeFileSnapshot> Children { get; }
    internal bool CheckProjectMarkers { get; }

    internal PlannedTarget(string root, SafeFileSnapshot entry, List<SafeFileSnapshot>? children = null, bool checkProjects = true)
    {
        AuthorizedRoot = root;
        Snapshot = entry;
        CheckProjectMarkers = checkProjects;
        Children = children?.AsReadOnly() ?? (IReadOnlyList<SafeFileSnapshot>)Array.Empty<SafeFileSnapshot>();
        _files = children?.Where(x => !x.IsDirectory).ToHashSet();
        Bytes = entry.IsDirectory ? Children.Where(x => !x.IsDirectory).Sum(x => x.Length) : entry.Length;
        FileCount = entry.IsDirectory ? Children.Count(x => !x.IsDirectory) : 1;
        NewestUtc = Children.Append(entry).Max(x => x.CreationTimeUtc > x.LastWriteTimeUtc ? x.CreationTimeUtc : x.LastWriteTimeUtc);
    }

    internal bool ContainsFile(SafeFileSnapshot member) => !member.IsDirectory &&
        (IsDirectory ? _files!.Contains(member) : Snapshot == member);
}

internal sealed class CleanupExecutionPlan
{
    private const int MaxEntries = 5000;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly CleanCandidate _owner;
    private readonly (ZoneId Zone, CleanActionType Action, string Path, string Id) _binding;
    private readonly HashSet<PlannedTarget> _members;
    internal IReadOnlyList<PlannedTarget> Targets { get; }
    internal DateTime CutoffUtc { get; }
    internal DateTime CapturedAtUtc { get; }
    internal string PlanId { get; }
    internal string SettingsRevisionHash { get; }
    internal IReadOnlyDictionary<string, int> ScanSkippedReasons { get; }

    private CleanupExecutionPlan(CleanCandidate item, List<PlannedTarget> targets, DateTime date, DateTime cutoff, string revision)
    {
        _owner = item;
        _binding = (item.Zone, item.ActionType, item.Path, item.Id);
        Targets = targets.AsReadOnly();
        _members = targets.ToHashSet();
        CapturedAtUtc = date;
        CutoffUtc = cutoff;
        SettingsRevisionHash = revision;
        ScanSkippedReasons = item.ScanSkippedReasons;
        PlanId = Guid.NewGuid().ToString("N");
    }

    private void Attach()
    {
        _owner.SizeBytes = Targets.Sum(x => x.Bytes);
        _owner.FileCount = Targets.Sum(x => x.FileCount);
        _owner.NewestWriteLocal = Targets.Max(x => x.NewestUtc).ToLocalTime();
        if (Targets.Any(t => t.IsDirectory))
            _owner.ActionHint = Loc.IsEnglish ? "Recycle only the files recorded in this scan; keep directories and new files."
                : "仅将本次扫描列出的文件逐个移入回收站，保留目录骨架和新增文件。";
        _owner.ExecutionPlan = this;
    }

    internal static bool TryValidate(CleanCandidate item, out string reason)
    {
        var plan = item.ExecutionPlan;
        if (plan == null || !ReferenceEquals(plan._owner, item) ||
            plan._binding != (item.Zone, item.ActionType, item.Path, item.Id))
        {
            reason = "缺少匹配当前扫描的清理清单，请重新扫描。";
            return false;
        }
        return plan.IsCurrent(out reason);
    }

    private bool IsCurrent(out string reason)
    {
        if (!ReferenceEquals(_owner.ExecutionPlan, this))
        {
            reason = "清理清单已被替换，请重新扫描。";
            return false;
        }
        var age = DateTime.UtcNow - CapturedAtUtc;
        if (age < TimeSpan.Zero || age >= Lifetime)
        {
            reason = "清理清单已过期，请重新扫描。";
            return false;
        }
        try
        {
            if (SettingsRevisionHash == SettingsStore.GetCleanupPolicyRevision())
            {
                reason = "";
                return true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        reason = "清理策略已变更或无法验证，请重新扫描。";
        return false;
    }

    internal static bool TryRestrict(CleanCandidate item, int minimumAgeDays, Func<PlannedTarget, bool> allowed, out string reason)
    {
        if (!TryValidate(item, out reason)) return false;
        var prior = item.ExecutionPlan!;
        item.ExecutionPlan = null;
        var cutoff = prior.CapturedAtUtc.AddDays(-Math.Max(0, minimumAgeDays));
        if (cutoff > prior.CutoffUtc) cutoff = prior.CutoffUtc;
        var counts = new Dictionary<string, int>(prior.ScanSkippedReasons);
        var targets = new List<PlannedTarget>();
        foreach (var t in prior.Targets)
        {
            string? skip = t.NewestUtc > cutoff ? "SkippedAdditionalRetention" : !allowed(t) ? "SkippedAdditionalProtection" : null;
            if (skip == null) targets.Add(t);
            else counts[skip] = counts.GetValueOrDefault(skip) + 1;
        }
        item.ScanSkippedReasons = new ReadOnlyDictionary<string, int>(counts);
        if (targets.Count == 0)
        {
            reason = "应用额外保护或保留期限后无可清项目。";
            return false;
        }
        new CleanupExecutionPlan(item, targets, prior.CapturedAtUtc, cutoff, prior.SettingsRevisionHash).Attach();
        return true;
    }

    internal static bool TryFreeze(CleanCandidate item, CleanerSettings settings, DateTime scannedAtUtc, CancellationToken ct,
        out string reason, int minimumAgeDays = 0, string? scanRevision = null)
    {
        item.ExecutionPlan = null;
        var counts = new Dictionary<string, int>();
        item.ScanSkippedReasons = new ReadOnlyDictionary<string, int>(counts);
        void Skip(string key) => counts[key] = counts.GetValueOrDefault(key) + 1;
        try
        {
            if (item.FileCount > MaxEntries)
            {
                Skip("SkippedPlanLimit");
                reason = "预计文件数已超过 5,000，已转为只读。";
                return false;
            }
            int days = Math.Max(item.MinAgeDays, minimumAgeDays);
            if (item.ActionType == CleanActionType.SweepExpiredFiles && item.Zone == ZoneId.SystemDrives)
            {
                string leaf = Path.GetFileName(item.Path);
                bool temporary = leaf.Equals("Temp", StringComparison.OrdinalIgnoreCase) ||
                                 leaf.Equals("CrashDumps", StringComparison.OrdinalIgnoreCase);
                days = Math.Max(days, temporary ? Math.Max(3, settings.TempMinAgeDays) : 7);
            }
            if (item.ActionType == CleanActionType.RecycleBatchDirectories ||
                (item.ActionType == CleanActionType.RecycleDirectoryOrFile && item.EnforceActive72hFloor))
                days = Math.Max(days, SafetyGuard.HardActiveFloorHours / 24);
            var cutoff = scannedAtUtc.AddDays(-days);
            string revision = scanRevision ?? SettingsStore.GetCleanupPolicyRevision();
            var targets = new List<PlannedTarget>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = 0;
            int inspected = 0;
            string skippedReason = "";
            void CheckLimit(int addition)
            {
                count = checked(count + addition);
                if (count > MaxEntries) throw new PlanLimitException();
            }
            void Add(PlannedTarget target)
            {
                if (target.FileCount == 0) { Skip("SkippedEmptyTree"); return; }
                if (!paths.Add(target.Path)) { Skip("SkippedDuplicate"); return; }
                CheckLimit(1 + target.Children.Count);
                targets.Add(target);
            }
            void Whole(string root, string path)
            {
                ct.ThrowIfCancellationRequested();
                if (++inspected > MaxEntries * 4) throw new PlanLimitException();
                bool checkProjects = !(item.Zone == ZoneId.SystemDrives &&
                    Path.GetFileName(path).Equals("node_modules", StringComparison.OrdinalIgnoreCase) &&
                    SafetyGuard.IsAuthorizedMarkerGatedBuildArtifact(path, out _));
                try
                {
                    var target = CaptureWhole(root, path, cutoff, checkProjects, ct, MaxEntries - count);
                    Add(target);
                }
                catch (ProtectedEntryException ex) { Skip(ex.Code); skippedReason = ex.Message; }
            }

            switch (item.ActionType)
            {
                case CleanActionType.SweepExpiredFiles:
                case CleanActionType.OfflineSweepFilesKeepSkeleton:
                    var pending = new Stack<string>();
                    pending.Push(item.Path);
                    while (pending.TryPop(out string? dir))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!SafeFileHandleOps.TryOpenDirectory(item.Path, dir, out var lease, out skippedReason))
                        {
                            Skip(HandleSkip(dir, skippedReason)); continue;
                        }
                        using (lease)
                        foreach (var child in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                        {
                            ct.ThrowIfCancellationRequested();
                            if (++inspected > MaxEntries * 4) throw new PlanLimitException();
                            string? skip = MetadataSkip(child.Name, child.Attributes, false);
                            if (skip != null) { Skip(skip); continue; }
                            if (child is DirectoryInfo)
                            {
                                if (!SafetyGuard.IsProtectedForTraversal(child.FullName)) pending.Push(child.FullName);
                                else Skip(PolicySkip(child.FullName, ancestors: false));
                                continue;
                            }
                            skip = AgeSkip(child.CreationTimeUtc, child.LastWriteTimeUtc, cutoff);
                            if (skip != null) { Skip(skip); continue; }
                            if (SafetyGuard.IsProtectedForDelete(child.FullName)) { Skip(PolicySkip(child.FullName)); continue; }
                            if (!SafeFileHandleOps.TryCapture(item.Path, child.FullName, out var snapshot, out skippedReason))
                            {
                                Skip(HandleSkip(child.FullName, skippedReason)); continue;
                            }
                            skip = AgeSkip(snapshot!.CreationTimeUtc, snapshot.LastWriteTimeUtc, cutoff);
                            if (skip != null) { Skip(skip); continue; }
                            Add(new PlannedTarget(item.Path, snapshot, checkProjects: false));
                        }
                    }
                    break;
                case CleanActionType.RecycleExpiredChildren:
                    if (!SafeFileHandleOps.TryOpenDirectory(item.Path, item.Path, out var container, out reason))
                    {
                        Skip(HandleSkip(item.Path, reason)); return false;
                    }
                    using (container)
                        foreach (string child in Directory.EnumerateFileSystemEntries(item.Path)) Whole(item.Path, child);
                    break;
                case CleanActionType.RecycleDirectoryOrFile:
                    Whole(Path.GetDirectoryName(item.Path) ?? throw new IOException("无法确定目标根目录。"), item.Path);
                    break;
                case CleanActionType.RecycleBatchDirectories:
                    foreach (string path in item.BatchPaths.Distinct(StringComparer.OrdinalIgnoreCase))
                        Whole(Path.GetDirectoryName(path) ?? throw new IOException("无法确定批量目录根。"), path);
                    break;
                default:
                    reason = "没有获准的清理动作。";
                    return false;
            }
            if (targets.Count == 0)
            {
                reason = string.IsNullOrEmpty(skippedReason) ? "没有符合双时间戳、身份和保护规则的成员。" : skippedReason;
                return false;
            }
            new CleanupExecutionPlan(item, targets, scannedAtUtc, cutoff, revision).Attach();
            reason = "";
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Skip(ex switch
            {
                PlanLimitException => "SkippedPlanLimit",
                UnauthorizedAccessException => "SkippedAccessDenied",
                _ => "SkippedUnreadable"
            });
            reason = ex.Message;
            return false;
        }
    }

    private sealed class PlanLimitException() : IOException("超出精确清单规模上限，已转为只读。") { }
    private sealed class ProtectedEntryException(string code, string message) : Exception(message)
    {
        internal string Code { get; } = code;
    }

    private static string? AgeSkip(DateTime created, DateTime modified, DateTime cutoff) =>
        created > cutoff ? "SkippedRecentCreation" : modified > cutoff ? "SkippedRecentModification" : null;

    internal static string DescribeSkips(IReadOnlyDictionary<string, int> counts)
    {
        static string Label(string key) => key switch
        {
            "SkippedRecentCreation" => "近期创建", "SkippedRecentModification" => "近期修改",
            "SkippedGitRepo" => "Git 仓库", "SkippedSemanticAsset" => "受保护内容",
            "SkippedCloudPlaceholder" => "云占位", "SkippedReparsePoint" => "联接或符号链接",
            "SkippedHardlink" => "硬链接", "SkippedReadOnly" => "只读属性",
            "SkippedWhitelist" => "白名单", "SkippedProtectedPath" => "系统保护",
            "SkippedLocked" => "占用", "SkippedAccessDenied" => "权限受限",
            "SkippedIdentityUnavailable" => "身份无法验证", "SkippedUnreadable" => "无法完整读取",
            "SkippedPlanLimit" => "规模超限", "SkippedEmptyTree" => "空目录", "SkippedDuplicate" => "重复路径",
            _ => key
        };
        return string.Join(" / ", counts.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x =>
            $"{(Loc.IsEnglish ? x.Key.Replace("Skipped", "") : Label(x.Key))} ×{x.Value}"));
    }

    private static string PolicySkip(string path, bool ancestors = true) =>
        SettingsStore.IsWhitelisted(path, ancestors) ? "SkippedWhitelist" : "SkippedProtectedPath";

    private static string HandleSkip(string path, string reason) => reason switch
    {
        "SkippedCloudPlaceholder" or "SkippedReparsePoint" or "SkippedHardlink" or "SkippedReadOnly" => reason,
        "ProtectedPath" => PolicySkip(path),
        "HandleOpen:5" => "SkippedAccessDenied",
        "HandleOpen:32" or "HandleOpen:33" => "SkippedLocked",
        _ => "SkippedIdentityUnavailable"
    };

    private static string? MetadataSkip(string name, FileAttributes attributes, bool projects)
    {
        if (SemanticContentGuard.IsPlaceholderOrLink(attributes))
            return (attributes & (FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000)) != 0
                ? "SkippedCloudPlaceholder" : "SkippedReparsePoint";
        if (!SemanticContentGuard.Protects(name, projects)) return null;
        return name.Equals(".git", StringComparison.OrdinalIgnoreCase) ? "SkippedGitRepo" : "SkippedSemanticAsset";
    }

    private static PlannedTarget CaptureWhole(string root, string path, DateTime cutoff, bool checkProjects, CancellationToken ct, int limit)
    {
        SafeFileSnapshot Read(string member)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(member);
            var attr = File.GetAttributes(member);
            string? skip = MetadataSkip(name, attr, checkProjects);
            if (skip != null || SafetyGuard.IsProtectedForDelete(member))
                throw new ProtectedEntryException(skip ?? PolicySkip(member), "包含受保护成员：" + name);
            SafeFileSnapshot? snap;
            string why;
            bool ok = attr.HasFlag(FileAttributes.Directory)
                ? SafeFileHandleOps.TryCaptureDirectory(root, member, out snap, out why)
                : SafeFileHandleOps.TryCapture(root, member, out snap, out why);
            if (!ok || snap == null) throw new ProtectedEntryException(HandleSkip(member, why), "成员身份无法验证：" + why);
            skip = AgeSkip(snap.CreationTimeUtc, snap.LastWriteTimeUtc, cutoff);
            if (skip != null) throw new ProtectedEntryException(skip, "含近期创建或修改的成员：" + name);
            return snap;
        }
        var top = Read(path);
        if (!top.IsDirectory) return new PlannedTarget(root, top);
        var children = new List<SafeFileSnapshot>();
        var dirs = new Stack<string>();
        dirs.Push(path);
        while (dirs.TryPop(out var directory))
        {
            if (!SafeFileHandleOps.TryOpenDirectory(root, directory, out var lease, out var why))
                throw new ProtectedEntryException(HandleSkip(directory, why), "目录无法锁定枚举：" + why);
            using (lease)
            foreach (var member in Directory.EnumerateFileSystemEntries(directory))
            {
                if (children.Count + 1 >= limit) throw new PlanLimitException();
                var snap = Read(member);
                children.Add(snap);
                if (snap.IsDirectory) dirs.Push(member);
            }
        }
        children.Sort((a, b) => StringComparer.Ordinal.Compare(a.FullPath, b.FullPath));
        return new PlannedTarget(root, top, children, checkProjects);
    }

    internal bool TryValidateTarget(PlannedTarget target, out string reason)
    {
        if (!_members.Contains(target)) { reason = "目标不属于本次清单。"; return false; }
        if (!IsCurrent(out reason)) return false;
        try
        {
            var current = CaptureWhole(target.AuthorizedRoot, target.Path, CutoffUtc, target.CheckProjectMarkers, default, MaxEntries);
            if (current.Snapshot == target.Snapshot && target.Children.SequenceEqual(current.Children))
                return true;
            reason = "目标成员、身份、大小或时间已变化，请重新扫描。";
        }
        catch (Exception ex) { reason = ex.Message; }
        return false;
    }

    internal bool TryValidateRecycleFile(PlannedTarget target, SafeFileSnapshot member, out string reason)
    {
        if (!_members.Contains(target) || !target.ContainsFile(member))
        {
            reason = "文件不在已确认的回收清单内。";
            return false;
        }
        if (!IsCurrent(out reason)) return false;
        if (!SafeFileHandleOps.TryCapture(target.AuthorizedRoot, member.FullPath, out var live, out reason)) return false;
        if (member != live || !member.IsOldEnough(CutoffUtc))
        {
            reason = "文件身份、大小或时间已变化。";
            return false;
        }
        if (!target.IsDirectory) return true;

        // Previously recycled siblings legitimately change directory timestamps. Check marker names
        // along this file's ancestry instead of invalidating the batch on those timestamp changes.
        try
        {
            for (var dir = Path.GetDirectoryName(member.FullPath); dir != null; dir = Path.GetDirectoryName(dir))
            {
                if (!SafeFileHandleOps.TryOpenDirectory(target.AuthorizedRoot, dir, out var lease, out reason)) return false;
                using (lease)
                {
                    int inspected = 0;
                    foreach (var path in Directory.EnumerateFileSystemEntries(dir))
                    {
                        if (++inspected > MaxEntries || SemanticContentGuard.Protects(Path.GetFileName(path), target.CheckProjectMarkers))
                        {
                            reason = "文件所在目录出现受保护成员或超出清单规模。";
                            return false;
                        }
                    }
                }
                if (dir.Equals(target.Path, StringComparison.OrdinalIgnoreCase)) return true;
            }
            reason = "文件不属于本次回收目录。";
        }
        catch (Exception ex) { reason = ex.Message; }
        return false;
    }
}
