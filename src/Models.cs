using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace AICleaner;

public enum ZoneId
{
    Antigravity,
    GptCodex,
    DeepSeekHarness,
    ClaudeCode,
    AiToolchains,
    AiIdes,
    LocalAiEcosystem,
    SystemDrives
}

public enum ScanStatus
{
    Ok,
    Partial,
    Cancelled,
    Error
}

public enum CleanTier
{
    SafeOnline,       // 绿区：应用运行中也可安全清理超期未占用文件
    RecycleCandidate, // 黄区：人工勾选后移入 Windows 回收站（可撤销）
    OfflineCache,     // 蓝区：需先退出该专区应用后清理内部文件（保留目录骨架与联接）
    ProtectedSkipped  // 红区 / 只读诊断雷达 / 白名单 / 含联接 / 72h 活跃：自动保护跳过，禁止勾选
}

public enum CleanActionType
{
    None,
    SweepExpiredFiles,
    OfflineSweepFilesKeepSkeleton,
    RecycleDirectoryOrFile,
    RecycleExpiredChildren,
    RecycleBatchDirectories
}

public sealed class CleanCandidate : INotifyPropertyChanged
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal CleanupExecutionPlan? ExecutionPlan { get; set; }
    public IReadOnlyDictionary<string, int> ScanSkippedReasons { get; internal set; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<string, int>.Empty;
    private bool _isSelected;
    private bool _canSelect;
    private string _reason = "";
    private string _statusText = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ZoneId Zone { get; set; }
    public CleanTier Tier { get; set; } = CleanTier.ProtectedSkipped;
    public CleanActionType ActionType { get; set; }
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Path { get; set; } = "";
    public List<string> BatchPaths { get; set; } = new();
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public long JunctionCount { get; set; }
    public long LockedCount { get; set; }
    public long RecentSkippedCount { get; set; }
    public DateTime NewestWriteLocal { get; set; }
    public int MinAgeDays { get; set; }
    public bool PruneEmptySubdirs { get; set; }
    public bool IsRecommended { get; set; }
    public bool IsUserWhitelisted { get; set; }
    public bool IsReadOnlyDiagnostic { get; set; }
    /// <summary>True for high-risk OS/storage caution alerts (e.g. WinSxS, hiberfil.sys, low disk space) that must NEVER be deleted automatically.</summary>
    public bool IsCautionAlert { get; set; }
    /// <summary>Optional explicit size label when raw byte count is restricted or hardlinked (e.g. "需管理员查看").</summary>
    public string SizeOverrideText { get; set; } = "";
    public bool EnforceActive72hFloor { get; set; } = true;
    public string ActionHint { get; set; } = "";
    /// <summary>Optional official CLI maintenance command for strictly read-only items (copyable by user, never auto-executed).</summary>
    public string OfficialCommand { get; set; } = "";
    public bool HasOfficialCommand => !string.IsNullOrWhiteSpace(OfficialCommand);
    /// <summary>Optional specific process owner name for multi-product zones (e.g. "Cursor" / "Windsurf" / "Trae").</summary>
    public string ProcessOwnerTag { get; set; } = "";

    /// <summary>Stable logical identity across rescans so user selections survive refreshes safely.</summary>
    public string StableKey => $"{Zone}|{ActionType}|{Path.Trim().ToLowerInvariant()}|{Title}";

    public bool CanSelect
    {
        get => _canSelect;
        set
        {
            bool effective = !IsReadOnlyDiagnostic && !IsCautionAlert && value;
            if (_canSelect != effective)
            {
                _canSelect = effective;
                if (!_canSelect && _isSelected)
                {
                    _isSelected = false;
                    OnPropertyChanged(nameof(IsSelected));
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(TierBadge));
                OnPropertyChanged(nameof(TierColorHex));
                OnPropertyChanged(nameof(TierBorderHex));
                OnPropertyChanged(nameof(TierInkHex));
                OnPropertyChanged(nameof(VerdictImpactText));
            }
        }
    }

    public string Reason
    {
        get => _reason;
        set
        {
            if (_reason != value)
            {
                _reason = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Atomically synchronizes OfflineCache lock state, selection, reason, and all derived UI bindings.</summary>
    public void ApplyProcessLockState(bool isRunning)
    {
        if (Tier != CleanTier.OfflineCache) return;
        CanSelect = !isRunning;
        if (isRunning) IsSelected = false;
        Reason = isRunning
            ? (Loc.IsEnglish ? "Locked while app is running; exit the app cleanly to unlock." : "当前应用正在运行，已自动加锁；请正常退出应用后刷新再清理")
            : (Loc.IsEnglish ? "App exited — offline cache unlocked (preserves folder skeleton & login state)." : "应用已退出，离线缓存已解锁，可安全清理（保留目录骨架与登录态）");
    }

    public void NotifyLocalizationChanged()
    {
        OnPropertyChanged(nameof(TierBadge));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(VerdictImpactText));
    }

    public void NotifyThemeChanged()
    {
        OnPropertyChanged(nameof(TierColorHex));
        OnPropertyChanged(nameof(TierBorderHex));
        OnPropertyChanged(nameof(TierInkHex));
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var next = CanSelect && !IsReadOnlyDiagnostic && !IsCautionAlert && value;
            if (_isSelected != next)
            {
                _isSelected = next;
                OnPropertyChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText != value)
            {
                _statusText = value;
                OnPropertyChanged();
            }
        }
    }

    public string SizeText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(SizeOverrideText))
                return SizeOverrideText;
            if (Tier == CleanTier.ProtectedSkipped && SizeBytes == 0 && !IsReadOnlyDiagnostic && !IsCautionAlert)
                return Loc.IsEnglish ? "Protected" : "受保护";
            return FormatBytes(SizeBytes);
        }
    }
    public string LastWriteText => NewestWriteLocal == DateTime.MinValue ? "-" : NewestWriteLocal.ToString("yyyy-MM-dd HH:mm");

    // Kleaner-style Plain-English Impact Verdict shown in the bottom Inspector Strip
    public string VerdictImpactText
    {
        get
        {
            if (Loc.IsEnglish)
            {
                if (IsUserWhitelisted)
                    return "User Whitelisted: skipped permanently during scans and cleanup. Right-click or open Rules to remove.";
                if (IsCautionAlert)
                    return "System Caution Alert (Never Auto-Deleted): high-risk Windows/storage component or low-space warning. Use official Windows tools or copy the CLI command manually.";
                if (IsReadOnlyDiagnostic)
                    return "Read-Only Radar (Never Auto-Deleted): protects edit rollback snapshots, hardlink stores, pinned browsers, VHDX disks, or local models.";
                return Tier switch
                {
                    CleanTier.SafeOnline => ActionType == CleanActionType.RecycleExpiredChildren || ActionType == CleanActionType.RecycleBatchDirectories
                        ? "Safe Online · Reversible: moved to Windows Recycle Bin without affecting running AI apps."
                        : "Safe Online · Auto-Rebuilt: sweeps only expired unlocked cache files; apps rebuild automatically.",
                    CleanTier.RecycleCandidate => "Recycle Bin Slimming: unchecked by default; sends safely to Windows Recycle Bin (restorable while within Recycle Bin quota).",
                    CleanTier.OfflineCache => CanSelect
                        ? "Offline Cache · Unlocked: target app has exited; clears browser/shader cache while preserving auth & folder skeleton."
                        : "Locked While Running: target app is active; exit cleanly and refocus AI Cleaner to auto-unlock.",
                    CleanTier.ProtectedSkipped => "Hard Redline Protected: holds core conversations, credentials, runtimes, or NTFS junctions — permanently blocked.",
                    _ => Reason
                };
            }
            if (IsUserWhitelisted)
                return "已加入用户永久白名单：扫描与清理均会自动跳过，如需取消可在右键或「规则/白名单」中移出。";
            if (IsCautionAlert)
                return "系统高危警戒 · 严禁自动删除：涉及 Windows 核心组件、虚拟内存/休眠文件、软件卸载库或磁盘低空间预警，仅提供只读警示与官方安全维护命令参考。";
            if (IsReadOnlyDiagnostic)
                return "只读诊断雷达 · 绝不自动删除：此项涉及用户历史回滚、硬链接存储、锁定版本浏览器、虚拟盘或断点续传模型，仅展示体积供「空间雷达」查看。";
            return Tier switch
            {
                CleanTier.SafeOnline => ActionType == CleanActionType.RecycleExpiredChildren || ActionType == CleanActionType.RecycleBatchDirectories
                    ? "在线安全 · 可撤销：执行时移入 Windows 回收站，不影响运行中的 AI 客户端，需要时可随时还原。"
                    : "在线安全 · 自动重建：仅清理超期且未被占用的临时/缓存文件，应用下次需要会自动重建。",
                CleanTier.RecycleCandidate => "回收站瘦身 · 人工确认：默认不自动勾选，确认后移入 Windows 回收站（未超目标盘回收站上限时可随时还原），绝不静默永久销毁。",
                CleanTier.OfflineCache => CanSelect
                    ? "离线缓存 · 可重建：当前应用已退出，清理后仅释放浏览器渲染/着色器缓存，完整保留登录态、Cookies 与目录联接骨架。"
                    : "运行中自动加锁：检测到该专区应用正在运行，为防缓存锁冲突已禁止勾选；正常退出应用切回本窗口将自动解锁。",
                CleanTier.ProtectedSkipped => "红区硬保护 · 严禁触碰：该目录包含核心对话、凭据、运行环境或 NTFS 目录联接，引擎底层双次校验永久拦截。",
                _ => Reason
            };
        }
    }

    public string TierBadge
    {
        get
        {
            if (Loc.IsEnglish)
            {
                if (IsUserWhitelisted) return "Whitelist";
                if (IsCautionAlert) return "Caution · Alert";
                if (IsReadOnlyDiagnostic) return "Read-Only";
                return Tier switch
                {
                    CleanTier.SafeOnline => "Green · Safe",
                    CleanTier.RecycleCandidate => IsRecommended ? "Yellow · Reco" : "Yellow · Bin",
                    CleanTier.OfflineCache => CanSelect ? "Blue · Offline" : "Locked · Busy",
                    CleanTier.ProtectedSkipped => "Red · Locked",
                    _ => ""
                };
            }
            if (IsUserWhitelisted) return "白名单 · 保留";
            if (IsCautionAlert) return "警戒 · 勿手删";
            if (IsReadOnlyDiagnostic) return "只读 · 诊断雷达";
            return Tier switch
            {
                CleanTier.SafeOnline => "绿 · 在线安全",
                CleanTier.RecycleCandidate => IsRecommended ? "黄 · 推荐回收" : "黄 · 移入回收站",
                CleanTier.OfflineCache => CanSelect ? "蓝 · 离线可清" : "灰 · 需先退出",
                CleanTier.ProtectedSkipped => "红 · 硬保护",
                _ => ""
            };
        }
    }

    // Dual-Theme Frosted Glass Pill Colors (High Legibility WCAG AA+ in Glacier Light & Midnight Aurora Dark)
    public string TierColorHex
    {
        get
        {
            if (ThemeManager.IsDark)
            {
                if (IsUserWhitelisted) return "#162E52";
                if (IsCautionAlert) return "#4A2018";
                if (IsReadOnlyDiagnostic) return "#123438";
                return Tier switch
                {
                    CleanTier.SafeOnline => "#11362A",
                    CleanTier.RecycleCandidate => IsRecommended ? "#3E2C12" : "#352814",
                    CleanTier.OfflineCache => CanSelect ? "#202657" : "#1E2B42",
                    CleanTier.ProtectedSkipped => "#3F1B26",
                    _ => "#1A2945"
                };
            }
            if (IsUserWhitelisted) return "#E6F3FF";
            if (IsCautionAlert) return "#FFF0E6";
            if (IsReadOnlyDiagnostic) return "#E6F7F7";
            return Tier switch
            {
                CleanTier.SafeOnline => "#E4F8EF",
                CleanTier.RecycleCandidate => IsRecommended ? "#FFF1D6" : "#FFF8E6",
                CleanTier.OfflineCache => CanSelect ? "#E9ECFF" : "#EDF2F8",
                CleanTier.ProtectedSkipped => "#FDECEF",
                _ => "#EEF4FB"
            };
        }
    }

    public string TierBorderHex
    {
        get
        {
            if (ThemeManager.IsDark)
            {
                if (IsUserWhitelisted) return "#366AB5";
                if (IsCautionAlert) return "#C2410C";
                if (IsReadOnlyDiagnostic) return "#227875";
                return Tier switch
                {
                    CleanTier.SafeOnline => "#1E785B",
                    CleanTier.RecycleCandidate => IsRecommended ? "#A8741C" : "#8A621B",
                    CleanTier.OfflineCache => CanSelect ? "#4B56B8" : "#364A6E",
                    CleanTier.ProtectedSkipped => "#9B344D",
                    _ => "#344E78"
                };
            }
            if (IsUserWhitelisted) return "#A7D0FC";
            if (IsCautionAlert) return "#FDBA74";
            if (IsReadOnlyDiagnostic) return "#99E0DC";
            return Tier switch
            {
                CleanTier.SafeOnline => "#9FE3C5",
                CleanTier.RecycleCandidate => IsRecommended ? "#F3C36B" : "#F3D999",
                CleanTier.OfflineCache => CanSelect ? "#BCC5FC" : "#CFD9E8",
                CleanTier.ProtectedSkipped => "#F4B8C4",
                _ => "#CFE0F5"
            };
        }
    }

    public string TierInkHex
    {
        get
        {
            if (ThemeManager.IsDark)
            {
                if (IsUserWhitelisted) return "#93C5FD";
                if (IsCautionAlert) return "#FB923C";
                if (IsReadOnlyDiagnostic) return "#5EEAD4";
                return Tier switch
                {
                    CleanTier.SafeOnline => "#34D399",
                    CleanTier.RecycleCandidate => "#FCD34D",
                    CleanTier.OfflineCache => CanSelect ? "#A5B4FC" : "#94A8C7",
                    CleanTier.ProtectedSkipped => "#FDA4AF",
                    _ => "#CBD5E1"
                };
            }
            if (IsUserWhitelisted) return "#1B5BB8";
            if (IsCautionAlert) return "#C2410C";
            if (IsReadOnlyDiagnostic) return "#0F766E";
            return Tier switch
            {
                CleanTier.SafeOnline => "#0A7548",
                CleanTier.RecycleCandidate => "#9A5B04",
                CleanTier.OfflineCache => CanSelect ? "#4238B8" : "#5B6E87",
                CleanTier.ProtectedSkipped => "#B4233C",
                _ => "#334E6E"
            };
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return string.Format(CultureInfo.InvariantCulture, "{0:F2} GB", bytes / (1024.0 * 1024 * 1024));
        if (bytes >= 1024L * 1024)
            return string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytes / (1024.0 * 1024));
        if (bytes >= 1024L)
            return string.Format(CultureInfo.InvariantCulture, "{0:F1} KB", bytes / 1024.0);
        return $"{bytes} B";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ZoneProcessInfo
{
    public ZoneId Zone { get; set; }
    public bool IsRunning => RunningPids.Count > 0;
    public List<string> RunningProcesses { get; set; } = new();
    public List<int> RunningPids { get; set; } = new();
}

public sealed class ZoneScanReport
{
    public ZoneId Zone { get; set; }
    public DateTime ScannedAt { get; set; } = DateTime.Now;
    public ScanStatus Status { get; set; } = ScanStatus.Ok;
    public int AccessDeniedCount { get; set; }
    public int IoErrorCount { get; set; }
    public long ElapsedMs { get; set; }
    public bool IsDetected { get; set; }
    public string? ErrorMessage { get; set; }
    public ZoneProcessInfo ProcessInfo { get; set; } = new();
    public List<CleanCandidate> Candidates { get; set; } = new();

    public long SafeOnlineBytes => Candidates.Where(c => c.Tier == CleanTier.SafeOnline && c.CanSelect && !c.IsReadOnlyDiagnostic).Sum(c => c.SizeBytes);
    public long RecycleCandidateBytes => Candidates.Where(c => c.Tier == CleanTier.RecycleCandidate && c.CanSelect && !c.IsReadOnlyDiagnostic).Sum(c => c.SizeBytes);
    public long RecommendedBytes => Candidates.Where(c => c.IsRecommended && c.CanSelect && !c.IsReadOnlyDiagnostic).Sum(c => c.SizeBytes);
    public long OfflineCacheBytes => Candidates.Where(c => c.Tier == CleanTier.OfflineCache && !c.IsReadOnlyDiagnostic).Sum(c => c.SizeBytes);
    /// <summary>Unlocked offline cache bytes currently selectable (accurately handles per-IDE locking in AiIdes).</summary>
    public long CleanableOfflineCacheBytes => Candidates.Where(c => c.Tier == CleanTier.OfflineCache && c.CanSelect && !c.IsReadOnlyDiagnostic).Sum(c => c.SizeBytes);
    public long DiagnosticBytes => Candidates.Where(c => c.IsReadOnlyDiagnostic && !c.IsCautionAlert).Sum(c => c.SizeBytes);
    public long CautionAlertCount => Candidates.Count(c => c.IsCautionAlert);
    public long ProtectedBytes => Candidates.Where(c => c.Tier == CleanTier.ProtectedSkipped).Sum(c => c.SizeBytes);
}

public sealed class CleanItemOutcome
{
    public string? PlanId { get; set; }
    public Dictionary<string, int> SkippedReasons { get; set; } = new();
    public Dictionary<string, int> ScanSkippedReasons { get; set; } = new();
    public List<string> ProcessedSample { get; set; } = new();
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    public string Action { get; set; } = "";
    public bool Succeeded { get; set; }
    public bool Blocked { get; set; }
    public long FreedBytes { get; set; }
    public long RecycledBytes { get; set; }
    public long CleanedFiles { get; set; }
    public long SkippedLocked { get; set; }
    public long SkippedJunctions { get; set; }
    public int ErrorCount { get; set; }
    public string Message { get; set; } = "";
}

public sealed class CleanRunAudit
{
    public string Timestamp { get; set; } = DateTime.Now.ToString("O");
    public string Zone { get; set; } = "";
    public int SelectedCount { get; set; }
    public long TotalFreedBytes { get; set; }
    public long TotalRecycledBytes { get; set; }
    public List<CleanItemOutcome> Outcomes { get; set; } = new();

    public string DisplayTime =>
        DateTime.TryParse(Timestamp, out var dt) ? dt.ToString("yyyy-MM-dd HH:mm:ss") : Timestamp;
    public string FreedText => CleanCandidate.FormatBytes(TotalFreedBytes);
    public string RecycledText => CleanCandidate.FormatBytes(TotalRecycledBytes);
    public string ZoneLabel => ZoneCatalog.GetByNameOrSlug(Zone)?.LocalizedDisplayName ?? Zone;
    public string SummaryLine
    {
        get
        {
            int ok = Outcomes.Count(o => o.Succeeded);
            int blk = Outcomes.Count(o => o.Blocked);
            if (Loc.IsEnglish)
            {
                return TotalRecycledBytes > 0
                    ? $"OK {ok} · Blocked {blk} · Freed {FreedText} · Recycled {RecycledText}"
                    : $"OK {ok} · Blocked {blk} · Freed {FreedText}";
            }
            return TotalRecycledBytes > 0
                ? $"成功 {ok} 项 · 跳过/拦截 {blk} 项 · 直接释放 {FreedText} · 移入回收站 {RecycledText}"
                : $"成功 {ok} 项 · 跳过/拦截 {blk} 项 · 释放 {FreedText}";
        }
    }
}

public sealed class SpaceMapInspectResult
{
    public bool Exists { get; init; }
    public bool IsReparsePoint { get; init; }
    public bool Inaccessible { get; init; }
    public string? ErrorMessage { get; init; }
    public int AccessDeniedCount { get; init; }
    public int IoErrorCount { get; init; }
    public long TotalBytes { get; init; }
    public List<SpaceMapEntry> Entries { get; init; } = new();
}

public sealed class SpaceMapEntry
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public bool IsReparsePoint { get; set; }
    public bool IsProtected { get; set; }
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public DateTime LastWriteLocal { get; set; }
    public double ShareRatio { get; set; } // 0..1

    public string TypeBadge => IsReparsePoint
        ? (Loc.IsEnglish ? "Link" : "联接")
        : (IsDirectory ? (Loc.IsEnglish ? "Dir" : "目录") : (Loc.IsEnglish ? "File" : "文件"));
    public string SizeText => IsReparsePoint ? (Loc.IsEnglish ? "Skipped" : "联接跳过") : CleanCandidate.FormatBytes(SizeBytes);
    public string ShareText => IsReparsePoint ? "-" : string.Format(CultureInfo.InvariantCulture, "{0:F1}%", ShareRatio * 100.0);
    public double BarWidth => Math.Max(4, Math.Min(112, ShareRatio * 112.0));
    public string LastWriteText => LastWriteLocal == DateTime.MinValue ? "-" : LastWriteLocal.ToString("yyyy-MM-dd HH:mm");
    public string ProtectionNote => IsReparsePoint
        ? (Loc.IsEnglish ? "NTFS Junction (Skipped)" : "NTFS 联接（禁止穿越）")
        : (IsProtected ? (Loc.IsEnglish ? "Redline / Whitelisted" : "红区/白名单保护") : "");
}

public sealed class ZoneSidebarItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isRunning;
    private bool _isDetected;
    private string _procText = "检测进程中...";
    private string _summaryText = "准备扫描...";

    public required ZoneDefinition Definition { get; init; }
    public ZoneId Zone => Definition.Id;
    public string ShortName => Definition.LocalizedShortName;
    public string AccentHex => ThemeManager.IsDark ? Definition.DarkAccentHex : Definition.AccentHex;
    public string IconBgHex => ThemeManager.IsDark ? Definition.DarkIconBgHex : Definition.IconBgHex;
    public string IconPathData => Definition.IconPathData;
    public bool IconFillMode => Definition.IconFillMode;
    public bool IsReadOnlyZone => Definition.IsReadOnlyZone;

    public void NotifyLocalizationChanged() => OnPropertyChanged(nameof(ShortName));
    public void NotifyThemeChanged()
    {
        OnPropertyChanged(nameof(AccentHex));
        OnPropertyChanged(nameof(IconBgHex));
        OnPropertyChanged(nameof(DotColorHex));
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsRunning
    {
        get => _isRunning;
        set { if (_isRunning != value) { _isRunning = value; OnPropertyChanged(); OnPropertyChanged(nameof(DotColorHex)); } }
    }

    public bool IsDetected
    {
        get => _isDetected;
        set { if (_isDetected != value) { _isDetected = value; OnPropertyChanged(); } }
    }

    public string ProcText
    {
        get => _procText;
        set { if (_procText != value) { _procText = value; OnPropertyChanged(); } }
    }

    public string SummaryText
    {
        get => _summaryText;
        set { if (_summaryText != value) { _summaryText = value; OnPropertyChanged(); } }
    }

    public string DotColorHex => IsRunning ? "#10B981" : (IsReadOnlyZone ? "#D97706" : "#8AA0BC");

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DashboardTopItem
{
    public int Rank { get; init; }
    public ZoneId Zone { get; init; }
    public string ZoneShortName { get; init; } = "";
    public string Title { get; init; } = "";
    public string Path { get; init; } = "";
    public string TierBadge { get; init; } = "";
    public long SizeBytes { get; init; }
    public string SizeText => CleanCandidate.FormatBytes(SizeBytes);
    public bool IsReadOnlyDiagnostic { get; init; }
    public bool CanCleanNow { get; init; }
    public string CleanStatusLabel => IsReadOnlyDiagnostic ? (Loc.IsEnglish ? "Read-Only" : "只读诊断") : (CanCleanNow ? (Loc.IsEnglish ? "Reclaimable" : "可清理") : (Loc.IsEnglish ? "Locked/Protected" : "锁定/保护"));
}

/// <summary>Multi-drive real-time health row for the sidebar Disk Health Panel (click any drive to launch Treemap).</summary>
public sealed class DriveHealthItem
{
    public required string RootPath { get; init; }
    public required string LabelText { get; init; }
    public required string FreeText { get; init; }
    public required double UsedPercent { get; init; }
    public required string BarColorHex { get; init; }
    public required string FreeInkHex { get; init; }
    public required string ToolTipText { get; init; }
    public bool IsLowAlert { get; init; }
}
