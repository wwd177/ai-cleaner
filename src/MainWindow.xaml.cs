using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AICleaner;

public partial class MainWindow : Window
{
    // Frozen static brushes -> zero per-click / per-selection brush heap churn!
    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static readonly SolidColorBrush BrEmerald = FreezeBrush(16, 185, 129);
    private static readonly SolidColorBrush BrSlateDot = FreezeBrush(138, 160, 188);
    private static readonly SolidColorBrush BrAmberText = FreezeBrush(180, 83, 9);
    private static readonly SolidColorBrush BrAmberTextDark = FreezeBrush(251, 191, 36);
    private static readonly SolidColorBrush BrAmberBar = FreezeBrush(245, 158, 11);
    private static readonly SolidColorBrush BrBlueBar = FreezeBrush(37, 99, 235);
    private static readonly SolidColorBrush BrCyanBar = FreezeBrush(14, 165, 233);
    private static readonly SolidColorBrush BrCyanText = FreezeBrush(3, 105, 161);
    private static readonly SolidColorBrush BrCyanTextDark = FreezeBrush(56, 189, 248);
    private static readonly SolidColorBrush BrGreenText = FreezeBrush(10, 122, 78);
    private static readonly SolidColorBrush BrGreenTextDark = FreezeBrush(52, 211, 153);
    private static readonly SolidColorBrush BrDetectBg = FreezeBrush(236, 243, 252);
    private static readonly SolidColorBrush BrDetectBorder = FreezeBrush(200, 223, 248);
    private static readonly SolidColorBrush BrDetectInk = FreezeBrush(71, 98, 130);
    private static readonly SolidColorBrush BrDetectBgDark = FreezeBrush(26, 42, 70);
    private static readonly SolidColorBrush BrDetectBorderDark = FreezeBrush(52, 78, 120);
    private static readonly SolidColorBrush BrDetectInkDark = FreezeBrush(166, 191, 224);
    private static readonly SolidColorBrush BrRunBg = FreezeBrush(226, 248, 238);
    private static readonly SolidColorBrush BrRunBorder = FreezeBrush(158, 226, 196);
    private static readonly SolidColorBrush BrRunInk = FreezeBrush(11, 122, 75);
    private static readonly SolidColorBrush BrRunBgDark = FreezeBrush(16, 54, 42);
    private static readonly SolidColorBrush BrRunBorderDark = FreezeBrush(30, 118, 90);
    private static readonly SolidColorBrush BrRunInkDark = FreezeBrush(52, 211, 153);
    private static readonly SolidColorBrush BrOffBg = FreezeBrush(233, 236, 255);
    private static readonly SolidColorBrush BrOffBorder = FreezeBrush(188, 197, 252);
    private static readonly SolidColorBrush BrOffInk = FreezeBrush(66, 56, 184);
    private static readonly SolidColorBrush BrOffBgDark = FreezeBrush(32, 38, 87);
    private static readonly SolidColorBrush BrOffBorderDark = FreezeBrush(75, 86, 184);
    private static readonly SolidColorBrush BrOffInkDark = FreezeBrush(165, 180, 252);
    private static readonly SolidColorBrush BrInspDefaultBg = FreezeBrush(230, 243, 255);
    private static readonly SolidColorBrush BrInspDefaultBorder = FreezeBrush(167, 208, 252);
    private static readonly SolidColorBrush BrInspDefaultInk = FreezeBrush(27, 91, 184);
    private static readonly SolidColorBrush BrInspDefaultBgDark = FreezeBrush(22, 46, 82);
    private static readonly SolidColorBrush BrInspDefaultBorderDark = FreezeBrush(54, 106, 181);
    private static readonly SolidColorBrush BrInspDefaultInkDark = FreezeBrush(147, 197, 253);
    private static readonly SolidColorBrush BrReadOnlyBg = FreezeBrush(230, 247, 247);
    private static readonly SolidColorBrush BrReadOnlyBorder = FreezeBrush(153, 224, 220);
    private static readonly SolidColorBrush BrReadOnlyInk = FreezeBrush(15, 118, 110);
    private static readonly SolidColorBrush BrReadOnlyBgDark = FreezeBrush(18, 52, 56);
    private static readonly SolidColorBrush BrReadOnlyBorderDark = FreezeBrush(34, 120, 117);
    private static readonly SolidColorBrush BrReadOnlyInkDark = FreezeBrush(94, 234, 212);
    private static readonly ConcurrentDictionary<string, Brush> HexBrushCache = new(StringComparer.OrdinalIgnoreCase);

    private const string MoonGlyphData = "M9.5,2.5 A5,5 0 1 0 11.5,9.5 A4,4 0 1 1 9.5,2.5 Z";
    private const string SunGlyphData = "M7,4 A3,3 0 1 0 7,10 A3,3 0 1 0 7,4 Z M7,1 V2.4 M7,11.6 V13 M1,7 H2.4 M11.6,7 H13 M2.8,2.8 L3.8,3.8 M10.2,10.2 L11.2,11.2 M11.2,2.8 L10.2,3.8 M3.8,10.2 L2.8,11.2";

    private static Brush GetFrozenHexBrush(string hex, Brush fallback) =>
        HexBrushCache.GetOrAdd(hex, h =>
        {
            try
            {
                if (ColorConverter.ConvertFromString(h) is Color col)
                {
                    var br = new SolidColorBrush(col);
                    br.Freeze();
                    return br;
                }
            }
            catch { }
            return fallback;
        });

    private ZoneId _currentZone = ZoneId.Antigravity;
    private readonly Dictionary<ZoneId, ZoneScanReport> _reports = new();
    private Dictionary<ZoneId, ZoneProcessInfo> _procCache = new();
    private readonly HashSet<ZoneId> _scanningZones = new();
    private readonly Dictionary<ZoneId, CancellationTokenSource> _zoneScanCts = new();
    private readonly Dictionary<ZoneId, Dictionary<string, bool>> _scanSelectionEdits = new();
    private readonly Dictionary<ZoneId, ZoneSidebarItem> _sidebarByZone = new();
    private readonly ObservableCollection<ZoneSidebarItem> _activeSidebarZones = new();
    private readonly ObservableCollection<ZoneSidebarItem> _inactiveSidebarZones = new();
    private bool _isCleaning;
    private bool _scheduleInstalled;
    private bool _scheduleLoaded;
    private bool _suppressFilterEvents;
    private long _procRefreshSeq;
    private DateTime _lastActivatedRefreshUtc = DateTime.MinValue;
    private readonly string? _qaCaptureDir;
    private TrayAlertService? _trayService;
    private bool _explicitExitRequested;
    private bool _checkingUpdate;

    public MainWindow(string? qaCaptureDir = null)
    {
        _qaCaptureDir = qaCaptureDir;
        var initSettings = SettingsStore.Load();
        Loc.SetLanguage(initSettings.UiLanguage);
        ThemeManager.ApplyTheme(initSettings.UiTheme);
        InitializeComponent();
        ThemeManager.AttachWindowChrome(this);
        InitializeDynamicSidebar();
        ApplyLocalization();
        SyncThemeButtonAndVisuals();
        _trayService = new TrayAlertService(this, () =>
        {
            _explicitExitRequested = true;
            Dispatcher.Invoke(Close);
        });

        // Never block Windows logoff/shutdown when minimized to tray
        if (Application.Current != null)
        {
            Application.Current.SessionEnding += (_, _) =>
            {
                _explicitExitRequested = true;
                _trayService?.Dispose();
            };
        }

        // Live auto-unlock: when user exits ChatGPT/Antigravity/DSH and switches back,
        // asynchronously re-check processes (~7ms, 0ms UI lag) and auto-unlock Blue offline caches!
        Activated += async (_, _) =>
        {
            if (!IsLoaded || _isCleaning || !string.IsNullOrWhiteSpace(_qaCaptureDir)) return;
            if ((DateTime.UtcNow - _lastActivatedRefreshUtc).TotalSeconds < 2.5) return;
            _lastActivatedRefreshUtc = DateTime.UtcNow;
            await RefreshAllProcessBadgesAsync(syncOfflineLocks: true);
            _ = RefreshRecycleBinAsync();
        };

        Loaded += async (_, _) =>
        {
            _trayService?.SyncWithSettings(SettingsStore.Load(), suppressForQa: !string.IsNullOrWhiteSpace(_qaCaptureDir));
            RefreshDiskSpace();
            RefreshCumulativeFreed();
            RefreshPolicyButtonLabel();
            UpdateZoneChrome();
            _ = RefreshRecycleBinAsync();

            // Single-pass process check first (~7ms), then pass the snapshot to all parallel zone scans!
            var procs = await RefreshAllProcessBadgesAsync(syncOfflineLocks: false);
            var schedTask = RefreshScheduleStatusAsync();
            var scanTasks = ZoneCatalog.All
                .Select(def => ScanSingleZoneAsync(def.Id, silent: true, preloadedProc: procs[def.Id]))
                .ToList();

            await Task.WhenAll(scanTasks.Append(schedTask));

            if (SettingsStore.IsSettingsCorrupted && string.IsNullOrWhiteSpace(_qaCaptureDir))
            {
                bool en = Loc.IsEnglish;
                string errText = en
                    ? $"Warning: settings.json could not be loaded ({SettingsStore.SettingsLoadError}). Cleanup execution is locked to protect your custom whitelist. Open Rules/Whitelist to import a backup or back up & reset."
                    : $"警告：配置文件 settings.json 读取失败或已损坏（{SettingsStore.SettingsLoadError}）。为防止自定义白名单保护失效，已锁定清理执行按钮（未覆盖原文件）；请点击「规则/白名单」修复、导入或备份重置。";
                TxtStatusLine.Text = errText;
                UpdateBusyIndicators(errText);
                MessageBox.Show(this, errText, en ? "Protection Lock Active" : "配置损坏保护锁定", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (!string.IsNullOrWhiteSpace(_qaCaptureDir))
            {
                await RunQaVisualCaptureAndBenchAsync(_qaCaptureDir);
                Close();
            }
        };
    }

    private void InitializeDynamicSidebar()
    {
        _activeSidebarZones.Clear();
        _inactiveSidebarZones.Clear();
        _sidebarByZone.Clear();

        foreach (var def in ZoneCatalog.All)
        {
            bool detected = def.DetectInstalled();
            var item = new ZoneSidebarItem
            {
                Definition = def,
                IsDetected = detected,
                IsSelected = def.Id == _currentZone,
                ProcText = def.IsReadOnlyZone ? "只读诊断模式" : "检测进程中...",
                SummaryText = detected ? "准备扫描..." : "未检测到安装目录"
            };
            _sidebarByZone[def.Id] = item;
            if (detected) _activeSidebarZones.Add(item);
            else _inactiveSidebarZones.Add(item);
        }

        if (_activeSidebarZones.Count == 0 && _inactiveSidebarZones.Count > 0)
        {
            // Ensure at least the first zone is visible at top on a completely clean host
            var first = _inactiveSidebarZones[0];
            _inactiveSidebarZones.RemoveAt(0);
            _activeSidebarZones.Add(first);
        }
        if (_activeSidebarZones.Count > 0 && !_activeSidebarZones.Any(x => x.Zone == _currentZone))
        {
            _currentZone = _activeSidebarZones[0].Zone;
            foreach (var it in _sidebarByZone.Values) it.IsSelected = it.Zone == _currentZone;
        }

        ListActiveZones.ItemsSource = _activeSidebarZones;
        ListInactiveZones.ItemsSource = _inactiveSidebarZones;
        ExpUninstalledZones.Visibility = _inactiveSidebarZones.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExpUninstalledZones.Header = $"未检测到 / 其他专区 ({_inactiveSidebarZones.Count})";
    }

    private void RefreshSidebarDetectionGroups()
    {
        _activeSidebarZones.Clear();
        _inactiveSidebarZones.Clear();
        foreach (var def in ZoneCatalog.All)
        {
            if (!_sidebarByZone.TryGetValue(def.Id, out var item)) continue;
            bool detected = def.DetectInstalled();
            item.IsDetected = detected;
            if (detected) _activeSidebarZones.Add(item);
            else _inactiveSidebarZones.Add(item);
        }
        if (_activeSidebarZones.Count == 0 && _inactiveSidebarZones.Count > 0)
        {
            var first = _inactiveSidebarZones[0];
            _inactiveSidebarZones.RemoveAt(0);
            _activeSidebarZones.Add(first);
        }
        ExpUninstalledZones.Visibility = _inactiveSidebarZones.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ExpUninstalledZones.Header = $"{Loc.T("UninstalledGroup")} ({_inactiveSidebarZones.Count})";
    }

    private void ApplyLocalization()
    {
        Title = Loc.T("AppTitle");
        TxtBrandName.Text = Loc.T("BrandName");
        TxtBrandSub.Text = Loc.T("BrandSub");
        TxtChooseZone.Text = Loc.T("ChooseZone");
        TxtBtnScanAll.Text = Loc.T("BtnScanAll");
        TxtDiskTitle.Text = Loc.T("DiskTitle");
        TxtRecycleLabel.Text = Loc.T("RecycleBin");
        TxtBtnHistory.Text = Loc.T("BtnHistory");
        TxtBtnSettings.Text = Loc.T("BtnSettings");
        TxtBtnRecycle.Text = Loc.T("BtnRecycleBin");
        TxtBtnRedlines.Text = Loc.T("BtnRedlines");
        TxtBtnCmdPalette.Text = Loc.T("BtnCmdPalette");
        TxtBtnOverview.Text = Loc.IsEnglish ? "Overview" : "跨区总览";
        TxtBtnRescan.Text = Loc.T("BtnRescan");
        TxtBtnExport.Text = Loc.T("BtnExport");
        BtnLangToggle.Content = Loc.T("BtnLangToggle");
        TxtThemeToggle.Text = ThemeManager.IsDark ? Loc.T("BtnThemeToLight") : Loc.T("BtnThemeToDark");
        TxtDropTitle.Text = Loc.T("DropOverlayTitle");
        TxtDropSub.Text = Loc.T("DropOverlaySub");
        BtnSelectUnlockedOffline.Content = Loc.T("BtnSelectUnlockedOffline");
        BtnInspectorCopyCmd.Content = Loc.T("BtnCopyOfficialCmd");
        TxtKpiSafeLabel.Text = Loc.T("KpiSafeTitle");
        TxtKpiRecycleLabel.Text = Loc.T("KpiRecycleTitle");
        TxtBreakdownLabel.Text = Loc.T("BreakdownLabel");
        RbFilterAll.Content = Loc.T("FilterAll");
        RbFilterSafe.Content = Loc.T("FilterSafe");
        RbFilterRecycle.Content = Loc.T("FilterRecycle");
        RbFilterOffline.Content = Loc.T("FilterOffline");
        RbFilterProtected.Content = Loc.T("FilterProtected");
        TxtSearchPlaceholder.Text = Loc.T("SearchPlaceholder");
        if (CmbSort.Items.Count >= 4)
        {
            ((ComboBoxItem)CmbSort.Items[0]).Content = Loc.T("SortDefault");
            ((ComboBoxItem)CmbSort.Items[1]).Content = Loc.T("SortSize");
            ((ComboBoxItem)CmbSort.Items[2]).Content = Loc.T("SortTime");
            ((ComboBoxItem)CmbSort.Items[3]).Content = Loc.T("SortName");
        }
        BtnSelectSafe.Content = Loc.T("BtnSelectSafe");
        BtnClearSelection.Content = Loc.T("BtnClearSel");
        BtnSpaceMapToolbar.Content = Loc.T("BtnSpaceRadar");
        BtnLocateToolbar.Content = Loc.T("BtnLocate");
        BtnWhitelistToolbar.Content = Loc.T("BtnWhitelist");
        BtnInspectorSpaceMap.Content = Loc.T("BtnInspectRadar");
        BtnInspectorCopy.Content = Loc.T("BtnCopyPath");
        if (GridCandidates.Columns.Count >= 7)
        {
            GridCandidates.Columns[0].Header = Loc.T("ColSelect");
            GridCandidates.Columns[1].Header = Loc.T("ColTier");
            GridCandidates.Columns[2].Header = Loc.T("ColItemPath");
            GridCandidates.Columns[3].Header = Loc.T("ColSize");
            GridCandidates.Columns[4].Header = Loc.T("ColFiles");
            GridCandidates.Columns[5].Header = Loc.T("ColModified");
            GridCandidates.Columns[6].Header = Loc.T("ColReason");
        }
        bool en = Loc.IsEnglish;
        MenuCtxRadar.Header = en ? "Inspect Large Files (Space Radar · Treemap)" : "透视大文件 (空间雷达 · Treemap)";
        MenuCtxCopyCmd.Header = en ? "Copy Official CLI Maintenance Command" : "复制官方安全维护命令";
        MenuCtxOpen.Header = en ? "Open in File Explorer" : "在资源管理器中打开";
        MenuCtxCopy.Header = en ? "Copy Full Path" : "复制完整路径";
        MenuCtxAddWl.Header = en ? "Add to Permanent Whitelist" : "加入永久保留白名单";
        MenuCtxRemWl.Header = en ? "Remove from Whitelist" : "移出白名单保护";
        TxtSchedulePrefix.Text = en ? "Weekly Auto-Maintenance (CodexSafeTempCleanup): " : "每周自动维护 (CodexSafeTempCleanup)：";
        BtnToggleSchedule.Content = _scheduleInstalled
            ? (en ? "Disable Weekly Task" : "停用定时任务")
            : (en ? "Enable Weekly Task" : "启用每周定时任务");
        ExpUninstalledZones.Header = $"{Loc.T("UninstalledGroup")} ({_inactiveSidebarZones.Count})";
        foreach (var item in _sidebarByZone.Values) item.NotifyLocalizationChanged();
        foreach (var rep in _reports.Values)
        {
            foreach (var c in rep.Candidates) c.NotifyLocalizationChanged();
            UpdateSidebarZoneSummary(rep);
            UpdateSingleSideProc(rep.Zone, rep.ProcessInfo);
        }
        foreach (var (z, p) in _procCache)
            UpdateSingleSideProc(z, p);
        _trayService?.RefreshMenuLocalization();
        RefreshDiskSpace();
        RefreshCumulativeFreed();
        _ = RefreshRecycleBinAsync();
        UpdateZoneChrome();
        UpdateGlobalSafeCleanButton();
        RefreshPolicyButtonLabel();
        UpdateCleanButtonState();
        if (_reports.TryGetValue(_currentZone, out var curRep))
        {
            var def = ZoneCatalog.Get(_currentZone);
            string msg = def.IsReadOnlyZone
                ? (en
                    ? $"{def.LocalizedDisplayName} ready (Strict Read-Only: {CleanCandidate.FormatBytes(curRep.DiagnosticBytes)}, 0 deletable, {curRep.ElapsedMs} ms)."
                    : $"{def.DisplayName} 已就绪（严格只读诊断：共盘点 {CleanCandidate.FormatBytes(curRep.DiagnosticBytes)}，0 删除候选，耗时 {curRep.ElapsedMs} ms）。")
                : (en
                    ? $"{def.LocalizedDisplayName} ready (Green {CleanCandidate.FormatBytes(curRep.SafeOnlineBytes)}, Yellow {CleanCandidate.FormatBytes(curRep.RecycleCandidateBytes)}, Blue {CleanCandidate.FormatBytes(curRep.OfflineCacheBytes)}, {curRep.ElapsedMs} ms)."
                    : $"{def.DisplayName} 已就绪（绿区 {CleanCandidate.FormatBytes(curRep.SafeOnlineBytes)}，黄区 {CleanCandidate.FormatBytes(curRep.RecycleCandidateBytes)}，蓝区 {CleanCandidate.FormatBytes(curRep.OfflineCacheBytes)}，耗时 {curRep.ElapsedMs} ms）。");
            if (curRep.Status == ScanStatus.Partial)
                msg += en ? $" [Access restricted: {curRep.AccessDeniedCount}]" : $" [部分目录权限受限: {curRep.AccessDeniedCount}]";
            TxtStatusLine.Text = msg;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isCleaning)
        {
            e.Cancel = true;
            MessageBox.Show(this,
                "正在执行安全清理，为避免中断当前清理批次与审计日志写入，请等待几秒完成后再关闭窗口。",
                "清理进行中", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // When user opted into Tray Low-Space Alert, minimize to tray on window X unless explicitly exiting or running QA capture
        if (!_explicitExitRequested && string.IsNullOrWhiteSpace(_qaCaptureDir) && _trayService is { IsActive: true })
        {
            e.Cancel = true;
            Hide();
            return;
        }
        _trayService?.Dispose();
        _trayService = null;
        foreach (var cts in _zoneScanCts.Values)
        {
            // Cancel only; each running ScanSingleZoneAsync owns and disposes its own CTS in finally.
            try { cts.Cancel(); } catch { }
        }
        _zoneScanCts.Clear();
        base.OnClosing(e);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            OpenCommandPalette();
            e.Handled = true;
        }
        else if (e.Key == Key.T && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            BtnThemeToggle_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            TxtSearch.Focus();
            TxtSearch.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.D && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && !_isCleaning)
        {
            BtnOverviewDashboard_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(TxtSearch.Text))
        {
            TxtSearch.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.R && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift) && !_isCleaning && _scanningZones.Count == 0)
        {
            BtnScanAllZones_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && !_isCleaning && !_scanningZones.Contains(_currentZone))
        {
            BtnRescanZone_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None &&
                 GridCandidates.IsKeyboardFocusWithin && GridCandidates.SelectedItem is CleanCandidate sel &&
                 sel.CanSelect && e.OriginalSource is not CheckBox and not TextBox and not Button)
        {
            sel.IsSelected = !sel.IsSelected;
            RecordUserSelectionEdit(_currentZone, sel.StableKey, sel.IsSelected);
            UpdateCleanButtonState();
            e.Handled = true;
        }
    }

    private async Task RunQaVisualCaptureAndBenchAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var bench = new StringBuilder();
        var swProc = Stopwatch.StartNew();
        _ = SafetyGuard.GetAllZoneProcesses();
        swProc.Stop();
        bench.AppendLine($"GetAllZoneProcesses_ms={swProc.ElapsedMilliseconds}");

        foreach (var def in ZoneCatalog.All)
        {
            var swScan = Stopwatch.StartNew();
            _ = await Task.Run(() => ZoneScanner.ScanZone(def.Id));
            swScan.Stop();
            bench.AppendLine($"Scan_{def.Slug}_ms={swScan.ElapsedMilliseconds}");
        }

        // Measure pure UI switching latency across all 8 zones!
        foreach (var z in new[] { ZoneId.GptCodex, ZoneId.DeepSeekHarness, ZoneId.ClaudeCode, ZoneId.AiToolchains, ZoneId.AiIdes, ZoneId.LocalAiEcosystem, ZoneId.SystemDrives, ZoneId.Antigravity, ZoneId.GptCodex })
        {
            var swSwitch = Stopwatch.StartNew();
            SwitchToZoneInstant(z);
            UpdateLayout();
            swSwitch.Stop();
            bench.AppendLine($"UiSwitchTo_{ZoneCatalog.Get(z).Slug}_ms={swSwitch.ElapsedMilliseconds}");
        }

        foreach (var def in ZoneCatalog.All)
        {
            SwitchToZoneInstant(def.Id);
            if (GridCandidates.Items.Count > 0)
                GridCandidates.SelectedIndex = 0;
            UpdateLayout();
            await Task.Delay(120);
            SaveVisualPng(Path.Combine(outDir, $"glass-{def.Slug}.png"));
        }

        // Capture Glacier Light English + Midnight Aurora Dark QA screenshots (restore original language & theme in finally!)
        string origLang = Loc.CurrentLanguage;
        string origTheme = ThemeManager.CurrentTheme;
        try
        {
            Loc.SetLanguage("en-US");
            ApplyLocalization();
            SwitchToZoneInstant(ZoneId.Antigravity);
            if (GridCandidates.Items.Count > 0) GridCandidates.SelectedIndex = 0;
            UpdateLayout();
            await Task.Delay(100);
            SaveVisualPng(Path.Combine(outDir, "glass-antigravity-en.png"));

            Loc.SetLanguage("zh-CN");
            ThemeManager.ApplyTheme("dark");
            ApplyLocalization();
            SyncThemeButtonAndVisuals();
            SwitchToZoneInstant(ZoneId.Antigravity);
            if (GridCandidates.Items.Count > 0) GridCandidates.SelectedIndex = 0;
            UpdateLayout();
            await Task.Delay(120);
            SaveVisualPng(Path.Combine(outDir, "glass-antigravity-dark.png"));

            SwitchToZoneInstant(ZoneId.GptCodex);
            if (GridCandidates.Items.Count > 0) GridCandidates.SelectedIndex = 0;
            UpdateLayout();
            await Task.Delay(120);
            SaveVisualPng(Path.Combine(outDir, "glass-gpt-codex-dark.png"));

            SwitchToZoneInstant(ZoneId.SystemDrives);
            if (GridCandidates.Items.Count > 0) GridCandidates.SelectedIndex = 0;
            UpdateLayout();
            await Task.Delay(120);
            SaveVisualPng(Path.Combine(outDir, "glass-system-drives-dark.png"));
        }
        finally
        {
            ThemeManager.ApplyTheme(origTheme);
            Loc.SetLanguage(origLang);
            ApplyLocalization();
            SyncThemeButtonAndVisuals();
        }

        File.WriteAllText(Path.Combine(outDir, "bench.txt"), bench.ToString(), new UTF8Encoding(false));
    }

    private void SaveVisualPng(string path)
    {
        if (Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(1, (int)Math.Round(root.ActualWidth * dpi.DpiScaleX));
        int h = Math.Max(1, (int)Math.Round(root.ActualHeight * dpi.DpiScaleY));
        var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void UpdateBusyIndicators(string? status = null)
    {
        bool anyBusy = _isCleaning || _scanningZones.Count > 0;
        bool currentBusy = _isCleaning || _scanningZones.Contains(_currentZone);

        BarBusy.Visibility = anyBusy ? Visibility.Visible : Visibility.Collapsed;
        BarBusy.IsIndeterminate = anyBusy;
        BtnRescanZone.IsEnabled = !currentBusy;
        BtnScanAllZones.IsEnabled = !anyBusy;
        BtnExportReport.IsEnabled = !currentBusy;
        BtnSettingsSide.IsEnabled = !_isCleaning;
        BtnPolicyQuick.IsEnabled = !_isCleaning;
        BtnWhitelistToolbar.IsEnabled = !_isCleaning;
        BtnSpaceMapToolbar.IsEnabled = !_isCleaning;
        BtnToggleSchedule.IsEnabled = !_isCleaning;
        UpdateGlobalSafeCleanButton();
        if (status != null) TxtStatusLine.Text = status;
        UpdateCleanButtonState();
    }

    private void UpdateGlobalSafeCleanButton()
    {
        bool anyBusy = _isCleaning || _scanningZones.Count > 0;
        bool corrupted = SettingsStore.IsSettingsCorrupted;
        long totalSafe = 0;
        int totalItems = 0;
        foreach (var rep in _reports.Values)
        {
            var items = rep.Candidates.Where(c => c.Tier == CleanTier.SafeOnline && c.CanSelect).ToList();
            totalItems += items.Count;
            totalSafe += items.Sum(c => c.SizeBytes);
        }
        BtnQuickCleanAllSafe.IsEnabled = !anyBusy && !corrupted && totalItems > 0;
        if (corrupted)
        {
            TxtQuickCleanAllSafe.Text = Loc.IsEnglish ? "Config Error · Clean Locked" : "配置异常 · 清理已锁定";
            return;
        }
        TxtQuickCleanAllSafe.Text = totalItems > 0
            ? (Loc.IsEnglish ? $"Clean All Green ({CleanCandidate.FormatBytes(totalSafe)})" : $"一键清全区绿区 ({CleanCandidate.FormatBytes(totalSafe)})")
            : Loc.T("BtnQuickSafeCleanDone");
    }

    private async Task RefreshRecycleBinAsync()
    {
        try
        {
            var (bytes, items) = await Task.Run(SafetyGuard.GetRecycleBinStats);
            if (bytes < 0)
            {
                TxtRecycleBinSize.Text = Loc.IsEnglish ? "N/A" : "不可用";
                return;
            }
            if (bytes > 0 || items > 0)
            {
                TxtRecycleBinSize.Text = Loc.IsEnglish
                    ? $"{CleanCandidate.FormatBytes(bytes)} · {items} items"
                    : $"{CleanCandidate.FormatBytes(bytes)} · {items} 项";
                TxtRecycleBinSize.Foreground = bytes >= 5L * 1024 * 1024 * 1024
                    ? (ThemeManager.IsDark ? BrAmberTextDark : BrAmberText)
                    : (ThemeManager.IsDark ? BrCyanTextDark : BrCyanText);
            }
            else
            {
                TxtRecycleBinSize.Text = Loc.IsEnglish ? "Empty (0 B)" : "空 (0 B)";
                TxtRecycleBinSize.Foreground = ThemeManager.IsDark ? BrGreenTextDark : BrGreenText;
            }
        }
        catch { }
    }

    private void RefreshCumulativeFreed()
    {
        try
        {
            var (freed, recycled) = SettingsStore.GetCumulativeTotals();
            TxtTotalFreed.Text = Loc.IsEnglish
                ? $"Freed {CleanCandidate.FormatBytes(freed)}"
                : $"累计释放 {CleanCandidate.FormatBytes(freed)}";
            TxtTotalFreed.ToolTip = Loc.IsEnglish
                ? $"Monotonic cumulative totals (never shrinks on log rotation): Permanently freed {CleanCandidate.FormatBytes(freed)} · Sent to Recycle Bin {CleanCandidate.FormatBytes(recycled)}"
                : $"单调累计统计（不受日志轮转上限影响）：直接永久释放 {CleanCandidate.FormatBytes(freed)} · 累计移入回收站 {CleanCandidate.FormatBytes(recycled)}（清空回收站后腾出）";
        }
        catch { }
    }

    private void RefreshPolicyButtonLabel()
    {
        var s = SettingsStore.Load();
        BtnPolicyQuick.Content = Loc.IsEnglish
            ? $"Policy: {s.TempMinAgeDays}d/{s.WorkspaceMinSizeMB}M"
            : $"阈值: {s.TempMinAgeDays}天/{s.WorkspaceMinSizeMB}M";
    }

    private void RefreshDiskSpace()
    {
        try
        {
            var settings = SettingsStore.Load();
            bool en = Loc.IsEnglish;
            bool dark = ThemeManager.IsDark;
            string sysRoot = SafetyGuard.SystemDriveRoot;
            var items = new List<DriveHealthItem>();

            var drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .OrderByDescending(d => d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase))
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var d in drives)
            {
                double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);
                if (totalGb <= 0) continue;
                double freeGb = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                double usedPct = Math.Clamp((1.0 - freeGb / totalGb) * 100.0, 0, 100);
                bool isSys = d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase);
                bool critical = freeGb < Math.Min(15.0, settings.LowSpaceAlertThresholdGB * 0.5) || (100.0 - usedPct) < 10.0;
                bool low = freeGb < settings.LowSpaceAlertThresholdGB || (100.0 - usedPct) < 15.0;
                string letter = d.Name.TrimEnd('\\', ':');

                string label = isSys
                    ? (en ? $"Drive {letter} (OS)" : $"{letter} 盘 (系统)")
                    : (en ? $"Drive {letter} (Data)" : $"{letter} 盘 (数据)");
                string freeText = en
                    ? (critical ? $"Alert · {freeGb:F1} GB" : low ? $"Low · {freeGb:F1} GB" : $"{freeGb:F1} GB free")
                    : (critical ? $"警戒 · 余 {freeGb:F1} GB" : low ? $"偏紧 · 余 {freeGb:F1} GB" : $"余 {freeGb:F1} GB");

                string barHex = critical ? "#E11D48" : low ? "#F59E0B" : (isSys ? "#2563EB" : "#0EA5E9");
                string inkHex = critical
                    ? (dark ? "#FDA4AF" : "#BE123C")
                    : low
                        ? (dark ? "#FBBF24" : "#B45309")
                        : (dark ? "#A6BFE0" : "#3A5373");

                items.Add(new DriveHealthItem
                {
                    RootPath = d.Name,
                    LabelText = label,
                    FreeText = freeText,
                    UsedPercent = usedPct,
                    BarColorHex = barHex,
                    FreeInkHex = inkHex,
                    IsLowAlert = low,
                    ToolTipText = en
                        ? $"{d.Name} — {freeGb:F1} GB free / {totalGb:F0} GB ({usedPct:F0}% used). Click to inspect with Read-Only Treemap!"
                        : $"{d.Name} — 剩余 {freeGb:F1} GB / 共 {totalGb:F0} GB（已用 {usedPct:F0}%）。单击立即打开只读 Treemap 空间地图！"
                });
            }

            ListDrivesHealth.ItemsSource = items;
        }
        catch { }
    }

    private async void DriveHealthRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isCleaning) return;
        if (sender is FrameworkElement fe && fe.Tag is string driveRoot && Directory.Exists(driveRoot))
        {
            string letter = driveRoot.TrimEnd('\\', ':');
            string title = Loc.IsEnglish ? $"Drive {letter}: Full Space Map" : $"{letter} 盘全盘空间雷达";
            if (GlassDialogs.ShowSpaceMapDialog(this, driveRoot, title, startInTreemap: true))
                await ScanSingleZoneAsync(_currentZone);
        }
    }

    private async Task<Dictionary<ZoneId, ZoneProcessInfo>> RefreshAllProcessBadgesAsync(bool syncOfflineLocks = false)
    {
        long mySeq = Interlocked.Increment(ref _procRefreshSeq);
        var all = await Task.Run(SafetyGuard.GetAllZoneProcesses);
        if (mySeq != Volatile.Read(ref _procRefreshSeq))
            return _procCache.Count > 0 ? _procCache : all;

        _procCache = all;
        foreach (var (zone, info) in all)
            UpdateSingleSideProc(zone, info);

        if (syncOfflineLocks)
        {
            string? unlockedNotice = null;
            bool currentChanged = false;
            foreach (var (zone, newProc) in all)
            {
                if (!_reports.TryGetValue(zone, out var rep)) continue;
                bool wasRunning = rep.ProcessInfo.IsRunning;
                rep.ProcessInfo = newProc;
                if (wasRunning != newProc.IsRunning || zone == ZoneId.AiIdes)
                {
                    foreach (var c in rep.Candidates.Where(x => x.Tier == CleanTier.OfflineCache))
                    {
                        bool itemRunning = !string.IsNullOrEmpty(c.ProcessOwnerTag)
                            ? newProc.RunningProcesses.Any(p => p.Equals(c.ProcessOwnerTag, StringComparison.OrdinalIgnoreCase))
                            : newProc.IsRunning;
                        c.ApplyProcessLockState(itemRunning);
                    }

                    UpdateSidebarZoneSummary(rep);
                    if (!newProc.IsRunning)
                        unlockedNotice = $"检测到 {GetZoneName(zone)} 应用已退出，蓝区离线缓存已自动解锁！";
                    if (zone == _currentZone)
                        currentChanged = true;
                }
            }
            if (currentChanged)
            {
                ApplyCurrentReportToView();
                UpdateInspector(GridCandidates.SelectedItem as CleanCandidate);
            }
            if (unlockedNotice != null) TxtStatusLine.Text = unlockedNotice;
        }

        ApplyHeaderProcessBadge();
        return all;
    }

    private void UpdateZoneChrome()
    {
        var def = ZoneCatalog.Get(_currentZone);
        foreach (var it in _sidebarByZone.Values)
            it.IsSelected = it.Zone == _currentZone;

        if (_inactiveSidebarZones.Any(x => x.Zone == _currentZone))
            ExpUninstalledZones.IsExpanded = true;

        BringSelectedZoneCardIntoView(_currentZone);

        BarGptSchedule.Visibility = def.HasScheduledTaskStrip ? Visibility.Visible : Visibility.Collapsed;
        TxtZoneTitle.Text = def.LocalizedDisplayName;
        TxtZoneSubtitle.Text = def.LocalizedSubtitle;
        ApplyCurrentReportToView();
    }

    private void BringSelectedZoneCardIntoView(ZoneId zone)
    {
        if (!_sidebarByZone.TryGetValue(zone, out var item)) return;
        var host = _activeSidebarZones.Contains(item) ? ListActiveZones : ListInactiveZones;
        if (host.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container)
            container.BringIntoView();
    }

    private void SwitchToZoneInstant(ZoneId target)
    {
        if (_isCleaning) return; // Only block during active destructive cleaning, NEVER during scans!
        if (_currentZone == target && GridCandidates.ItemsSource != null) return;
        _currentZone = target;
        if (RbFilterAll.IsChecked != true)
        {
            // Suppress redundant intermediate ApplyFilter; UpdateZoneChrome() applies the final view ONCE!
            _suppressFilterEvents = true;
            try { RbFilterAll.IsChecked = true; }
            finally { _suppressFilterEvents = false; }
        }
        UpdateZoneChrome();
        if (_scanningZones.Contains(target))
        {
            UpdateBusyIndicators(Loc.IsEnglish
                ? $"Scanning {GetZoneName(target)} in background; view will refresh automatically..."
                : $"正在后台扫描 {GetZoneName(target)}，完成后自动刷新...");
        }
        else if (_reports.TryGetValue(target, out var ready))
        {
            var def = ZoneCatalog.Get(target);
            bool en = Loc.IsEnglish;
            string msg = def.IsReadOnlyZone
                ? (en
                    ? $"{def.LocalizedDisplayName} ready (Strict Read-Only: {CleanCandidate.FormatBytes(ready.DiagnosticBytes)}, 0 deletable, {ready.ElapsedMs} ms)."
                    : $"{def.DisplayName} 已就绪（严格只读诊断：共盘点 {CleanCandidate.FormatBytes(ready.DiagnosticBytes)}，0 删除候选，耗时 {ready.ElapsedMs} ms）。")
                : (en
                    ? $"{def.LocalizedDisplayName} ready (Green {CleanCandidate.FormatBytes(ready.SafeOnlineBytes)}, Yellow {CleanCandidate.FormatBytes(ready.RecycleCandidateBytes)}, Blue {CleanCandidate.FormatBytes(ready.OfflineCacheBytes)}, {ready.ElapsedMs} ms)."
                    : $"{def.DisplayName} 已就绪（绿区 {CleanCandidate.FormatBytes(ready.SafeOnlineBytes)}，黄区 {CleanCandidate.FormatBytes(ready.RecycleCandidateBytes)}，蓝区 {CleanCandidate.FormatBytes(ready.OfflineCacheBytes)}，耗时 {ready.ElapsedMs} ms）。");
            if (ready.Status == ScanStatus.Error)
                msg = en
                    ? $"{def.LocalizedDisplayName} scan error: {ready.ErrorMessage ?? "unknown error"}"
                    : $"{def.DisplayName} 扫描失败：{ready.ErrorMessage ?? "未知错误"}";
            else if (ready.Status == ScanStatus.Partial)
                msg += en
                    ? $" [Partial: access denied {ready.AccessDeniedCount}, I/O errors {ready.IoErrorCount}]"
                    : $" [部分受限：权限受限 {ready.AccessDeniedCount} / 读取错误 {ready.IoErrorCount}]";
            UpdateBusyIndicators(msg);
        }
        else
        {
            UpdateBusyIndicators(null);
        }
    }

    private void RecordUserSelectionEdit(ZoneId zone, string stableKey, bool isSelected)
    {
        if (_scanningZones.Contains(zone) && _scanSelectionEdits.TryGetValue(zone, out var edits))
            edits[stableKey] = isSelected;
    }

    private string BuildAllZonesSummaryStatus(string lastZoneLabel, ZoneScanReport lastReport)
    {
        bool en = Loc.IsEnglish;
        int errZones = _reports.Values.Count(r => r.Status == ScanStatus.Error);
        int partialZones = _reports.Values.Count(r => r.Status == ScanStatus.Partial);
        int totalDenied = _reports.Values.Sum(r => r.AccessDeniedCount);
        int totalIoErr = _reports.Values.Sum(r => r.IoErrorCount);

        if (SettingsStore.IsSettingsCorrupted)
        {
            return en
                ? $"Config Error: settings.json is unreadable ({SettingsStore.SettingsLoadError}); cleanup is locked."
                : $"配置损坏保护：settings.json 无法读取（{SettingsStore.SettingsLoadError}），清理执行已锁定。";
        }
        if (errZones > 0)
        {
            return en
                ? $"Scan finished with {errZones} zone error(s) and {partialZones} partial zone(s) (latest: {lastZoneLabel}, {lastReport.ElapsedMs} ms)."
                : $"扫描完成，但存在 {errZones} 个专区扫描出错、{partialZones} 个专区部分受限（最近：{lastZoneLabel}，耗时 {lastReport.ElapsedMs} ms）。";
        }
        if (partialZones > 0)
        {
            return en
                ? $"All zones scanned with partial limits ({partialZones} zone(s): access denied {totalDenied}, I/O errors {totalIoErr})."
                : $"全区扫描结束，存在 {partialZones} 个专区部分受限（权限受限 {totalDenied} / 读取错误 {totalIoErr}）。";
        }
        return en
            ? $"All {ZoneCatalog.All.Count} zones ready ({lastZoneLabel}: {lastReport.ElapsedMs} ms)."
            : $"全部专区已就绪（{lastZoneLabel}：耗时 {lastReport.ElapsedMs} ms）。";
    }

    private async Task ScanSingleZoneAsync(ZoneId zone, bool silent = false, ZoneProcessInfo? preloadedProc = null)
    {
        // Cancel any previous in-flight scan without disposing its CTS (the previous owner disposes its own CTS in finally!)
        if (_zoneScanCts.TryGetValue(zone, out var prevCts))
        {
            try { prevCts.Cancel(); } catch { }
        }
        var cts = new CancellationTokenSource();
        _zoneScanCts[zone] = cts;
        var ct = cts.Token;

        bool IsCurrentOwner() => _zoneScanCts.TryGetValue(zone, out var cur) && ReferenceEquals(cur, cts);

        _scanningZones.Add(zone);
        var sessionEdits = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        _scanSelectionEdits[zone] = sessionEdits;
        string zoneLabel = GetZoneName(zone);
        if (!silent || _currentZone == zone)
            UpdateBusyIndicators(Loc.IsEnglish ? $"Scanning {zoneLabel} (read-only audit)..." : $"正在扫描 {zoneLabel}（只读体检，不阻塞切换）...");
        else
            UpdateBusyIndicators();

        HashSet<string>? prevSelectedKeys = null;
        if (_reports.TryGetValue(zone, out var oldRep))
        {
            var keys = oldRep.Candidates.Where(c => c.IsSelected && c.CanSelect).Select(c => c.StableKey).ToList();
            if (keys.Count > 0) prevSelectedKeys = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        }

        string? finalStatusMsg = null;
        try
        {
            long seqAtStart = Volatile.Read(ref _procRefreshSeq);
            var report = await Task.Run(() => ZoneScanner.ScanZone(zone, preloadedProc, ct), ct);
            if (!IsCurrentOwner() || ct.IsCancellationRequested || report.Status == ScanStatus.Cancelled)
                return;

            // Reconcile commit order: NEVER let stale scan status overwrite fresher live process locks!
            if (Volatile.Read(ref _procRefreshSeq) > seqAtStart && _procCache.TryGetValue(zone, out var latestProc))
            {
                report.ProcessInfo = latestProc;
                foreach (var c in report.Candidates.Where(x => x.Tier == CleanTier.OfflineCache))
                {
                    bool itemRunning = !string.IsNullOrEmpty(c.ProcessOwnerTag)
                        ? latestProc.RunningProcesses.Any(p => p.Equals(c.ProcessOwnerTag, StringComparison.OrdinalIgnoreCase))
                        : latestProc.IsRunning;
                    c.ApplyProcessLockState(itemRunning);
                }
            }
            else
            {
                _procCache[zone] = report.ProcessInfo;
            }

            // Merge selections: user live toggles made DURING this background scan ALWAYS override the pre-scan snapshot!
            foreach (var c in report.Candidates)
            {
                if (!c.CanSelect) continue;
                if (sessionEdits.TryGetValue(c.StableKey, out bool liveUserChoice))
                    c.IsSelected = liveUserChoice;
                else if (prevSelectedKeys != null && prevSelectedKeys.Contains(c.StableKey))
                    c.IsSelected = true;
            }

            _reports[zone] = report;
            UpdateSidebarZoneSummary(report);
            UpdateSingleSideProc(zone, report.ProcessInfo);
            RefreshDiskSpace();

            if (_currentZone == zone)
                ApplyCurrentReportToView();

            finalStatusMsg = _scanningZones.Count <= 1
                ? BuildAllZonesSummaryStatus(zoneLabel, report)
                : (Loc.IsEnglish
                    ? $"{zoneLabel} scan finished; remaining zones scanning in background..."
                    : $"{zoneLabel} 扫描完成，其余专区仍在后台扫描中...");
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer scan or window closing; finally cleans up if still current owner
        }
        catch (Exception ex)
        {
            if (IsCurrentOwner())
                finalStatusMsg = Loc.IsEnglish ? $"{zoneLabel} scan error: {ex.Message}" : $"{zoneLabel} 扫描出错：{ex.Message}";
        }
        finally
        {
            if (IsCurrentOwner())
            {
                _zoneScanCts.Remove(zone);
                _scanSelectionEdits.Remove(zone);
                _scanningZones.Remove(zone);
                UpdateBusyIndicators(finalStatusMsg);
            }
            try { cts.Dispose(); } catch { }
        }
    }

    private void UpdateSingleSideProc(ZoneId zone, ZoneProcessInfo info)
    {
        if (!_sidebarByZone.TryGetValue(zone, out var item)) return;
        item.IsRunning = info.IsRunning;
        bool en = Loc.IsEnglish;
        if (zone == ZoneId.SystemDrives)
        {
            item.ProcText = en ? "Smart Classifier · Safe + Alerts" : "智能分级 · 可清理 + 警戒";
            return;
        }
        if (item.IsReadOnlyZone)
        {
            item.ProcText = info.IsRunning
                ? (en ? $"Running ({info.RunningPids.Count}) · Read-Only" : $"运行中 ({info.RunningPids.Count} 进程) · 只读诊断")
                : (en ? "Stopped · Read-Only Radar" : "已退出 · 只读安全诊断");
        }
        else if (info.IsRunning)
        {
            item.ProcText = en
                ? $"Running ({info.RunningPids.Count}) · Offline Locked"
                : $"运行中 ({info.RunningPids.Count} 进程) · 离线项已锁";
        }
        else
        {
            item.ProcText = en ? "Stopped · Offline Ready" : "已退出 · 可清离线缓存";
        }
    }

    private void UpdateSidebarZoneSummary(ZoneScanReport report)
    {
        if (!_sidebarByZone.TryGetValue(report.Zone, out var item)) return;
        item.IsDetected = report.IsDetected;
        bool en = Loc.IsEnglish;
        if (report.Status == ScanStatus.Error)
        {
            item.SummaryText = en ? "Scan Restricted" : "扫描受限";
            return;
        }
        if (report.Zone == ZoneId.SystemDrives)
        {
            long sysClean = report.SafeOnlineBytes + report.RecycleCandidateBytes;
            long alerts = report.CautionAlertCount;
            item.SummaryText = en
                ? $"Clean {CleanCandidate.FormatBytes(sysClean)} · {alerts} Alerts"
                : $"可清 {CleanCandidate.FormatBytes(sysClean)} · {alerts} 项警戒";
            return;
        }
        if (item.IsReadOnlyZone)
        {
            item.SummaryText = report.DiagnosticBytes > 0
                ? (en ? $"Read-Only · {CleanCandidate.FormatBytes(report.DiagnosticBytes)}" : $"只读诊断 · 占用 {CleanCandidate.FormatBytes(report.DiagnosticBytes)}")
                : (report.IsDetected ? (en ? "Read-Only · 0 large dirs" : "只读诊断 · 0 项大目录") : (en ? "Not detected" : "未检测到安装目录"));
            return;
        }
        // Uses CleanableOfflineCacheBytes so per-IDE locking in AiIdes counts exited IDEs accurately!
        long totalCleanable = report.SafeOnlineBytes + report.RecycleCandidateBytes + report.CleanableOfflineCacheBytes;
        if (totalCleanable > 0)
            item.SummaryText = en
                ? $"Reclaim {CleanCandidate.FormatBytes(totalCleanable)}"
                : $"可清理 {CleanCandidate.FormatBytes(totalCleanable)}（含回收站项）";
        else if (report.DiagnosticBytes > 0)
            item.SummaryText = en
                ? $"Radar {CleanCandidate.FormatBytes(report.DiagnosticBytes)} · 0 B clean"
                : $"只读雷达 {CleanCandidate.FormatBytes(report.DiagnosticBytes)} · 可清 0 B";
        else
            item.SummaryText = report.IsDetected
                ? (en ? "Clean (0 B reclaimable)" : "已洁净（可清理 0 B）")
                : (en ? "Not detected" : "未检测到安装目录");
    }

    private void ApplyHeaderProcessBadge()
    {
        var def = ZoneCatalog.Get(_currentZone);
        bool en = Loc.IsEnglish;
        ZoneProcessInfo? proc = null;
        if (_reports.TryGetValue(_currentZone, out var rep))
            proc = rep.ProcessInfo;
        else if (_procCache.TryGetValue(_currentZone, out var cached))
            proc = cached;

        bool dark = ThemeManager.IsDark;
        if (def.Id == ZoneId.SystemDrives)
        {
            BadgeProcStatus.Background = dark ? BrRunBgDark : BrRunBg;
            BadgeProcStatus.BorderBrush = dark ? BrRunBorderDark : BrRunBorder;
            TxtProcBadge.Foreground = dark ? BrRunInkDark : BrRunInk;
            TxtProcBadge.Text = en ? "Multi-Drive Smart Audit · Safe + Caution Guard" : "全盘智能分级 · 安全清理 + 系统警戒守护";
            return;
        }

        if (def.IsReadOnlyZone)
        {
            BadgeProcStatus.Background = dark ? BrReadOnlyBgDark : BrReadOnlyBg;
            BadgeProcStatus.BorderBrush = dark ? BrReadOnlyBorderDark : BrReadOnlyBorder;
            TxtProcBadge.Foreground = dark ? BrReadOnlyInkDark : BrReadOnlyInk;
            TxtProcBadge.Text = proc is { IsRunning: true }
                ? (en ? $"Running ({proc.RunningPids.Count}) · Read-Only (0 Deletes)" : $"运行中 ({proc.RunningPids.Count} 进程) · 只读诊断模式（0 删除）")
                : (en ? "Read-Only Mode (Zero Deletions)" : "只读诊断模式（绝不执行删除）");
            return;
        }

        if (proc == null)
        {
            BadgeProcStatus.Background = dark ? BrDetectBgDark : BrDetectBg;
            BadgeProcStatus.BorderBrush = dark ? BrDetectBorderDark : BrDetectBorder;
            TxtProcBadge.Foreground = dark ? BrDetectInkDark : BrDetectInk;
            TxtProcBadge.Text = en ? "Checking processes..." : "检测进程中...";
            return;
        }

        if (proc.IsRunning)
        {
            BadgeProcStatus.Background = dark ? BrRunBgDark : BrRunBg;
            BadgeProcStatus.BorderBrush = dark ? BrRunBorderDark : BrRunBorder;
            TxtProcBadge.Foreground = dark ? BrRunInkDark : BrRunInk;
            string procHint = _currentZone == ZoneId.AiIdes && proc.RunningProcesses.Count > 0
                ? $" [{string.Join("/", proc.RunningProcesses)}]"
                : "";
            TxtProcBadge.Text = en
                ? $"Running ({proc.RunningPids.Count}){procHint} · Safe Online Mode"
                : $"运行中 ({proc.RunningPids.Count} 进程){procHint} · 在线安全模式";
        }
        else
        {
            BadgeProcStatus.Background = dark ? BrOffBgDark : BrOffBg;
            BadgeProcStatus.BorderBrush = dark ? BrOffBorderDark : BrOffBorder;
            TxtProcBadge.Foreground = dark ? BrOffInkDark : BrOffInk;
            TxtProcBadge.Text = en ? "Stopped · Online & Offline Ready" : "已退出 · 在线/离线均可清理";
        }
    }

    private void ApplyCurrentReportToView()
    {
        ApplyHeaderProcessBadge();

        if (!_reports.TryGetValue(_currentZone, out var rep))
        {
            bool scanning = _scanningZones.Contains(_currentZone);
            TxtKpiSafe.Text = scanning ? "扫描中..." : "未扫描";
            TxtKpiSafeSub.Text = scanning ? "后台高速体检中，可自由切换" : "点击右上角「重新扫描本区」";
            TxtKpiRecycle.Text = scanning ? "扫描中..." : "未扫描";
            TxtKpiRecycleSub.Text = "默认不自动勾选";
            TxtKpiOffline.Text = scanning ? "扫描中..." : "未扫描";
            TxtKpiOfflineSub.Text = "读取缓存状态...";
            GridCandidates.ItemsSource = null;
            UpdateBreakdownBar(null);
            UpdateInspector(null);
            UpdateCleanButtonState();
            return;
        }

        var def = ZoneCatalog.Get(_currentZone);
        int safeCnt = rep.Candidates.Count(c => c.Tier == CleanTier.SafeOnline && c.CanSelect && !c.IsReadOnlyDiagnostic);
        int recCnt = rep.Candidates.Count(c => c.Tier == CleanTier.RecycleCandidate && c.CanSelect && !c.IsReadOnlyDiagnostic);
        int offCnt = rep.Candidates.Count(c => c.Tier == CleanTier.OfflineCache && !c.IsReadOnlyDiagnostic);
        int cautionCnt = rep.Candidates.Count(c => c.IsCautionAlert);
        int diagCnt = rep.Candidates.Count(c => c.IsReadOnlyDiagnostic && !c.IsCautionAlert);
        int recoCnt = rep.Candidates.Count(c => c.IsRecommended && c.CanSelect && !c.IsReadOnlyDiagnostic);

        TxtKpiSafe.Text = CleanCandidate.FormatBytes(rep.SafeOnlineBytes);
        TxtKpiSafeSub.Text = def.IsReadOnlyZone
            ? (Loc.IsEnglish ? "Read-only zone · 0 deletable" : "只读诊断专区 · 0 删除候选")
            : (Loc.IsEnglish ? $"{safeCnt} items · Clean while running" : $"{safeCnt} 项 · 应用开着即可清");

        TxtKpiRecycle.Text = CleanCandidate.FormatBytes(rep.RecycleCandidateBytes);
        TxtKpiRecycleSub.Text = def.IsReadOnlyZone
            ? (Loc.IsEnglish ? "Protected · Never auto-recycled" : "受保护 · 绝不自动回收")
            : (Loc.IsEnglish ? $"{recCnt} items · Send to Recycle Bin" : $"{recCnt} 项 · 移入回收站（人工勾选）");

        if (def.Id == ZoneId.SystemDrives)
        {
            TxtKpiOfflineLabel.Text = Loc.IsEnglish ? "Caution Alerts (Never Auto-Delete)" : "系统警戒雷达（严禁自动删）";
            TxtKpiOffline.Text = Loc.IsEnglish ? $"{cautionCnt} Alerts" : $"{cautionCnt} 项警戒";
            TxtKpiOfflineSub.Text = Loc.IsEnglish
                ? $"{diagCnt} drive radar entries · Official CLI guides"
                : $"另含 {diagCnt} 项多盘透视入口 · 附官方安全命令";
        }
        else if (def.IsReadOnlyZone || (offCnt == 0 && diagCnt > 0))
        {
            TxtKpiOfflineLabel.Text = Loc.T("KpiDiagTitle");
            TxtKpiOffline.Text = CleanCandidate.FormatBytes(rep.DiagnosticBytes);
            TxtKpiOfflineSub.Text = Loc.IsEnglish
                ? $"{diagCnt} items · Click Space Radar to inspect"
                : $"{diagCnt} 项 · 右键/点「空间雷达」下钻查看";
        }
        else
        {
            TxtKpiOfflineLabel.Text = Loc.T("KpiOfflineTitle");
            TxtKpiOffline.Text = CleanCandidate.FormatBytes(rep.OfflineCacheBytes);
            TxtKpiOfflineSub.Text = rep.ProcessInfo.IsRunning
                ? (Loc.IsEnglish ? $"{offCnt} items · Locked while app runs" : $"{offCnt} 项 · 应用运行中已自动加锁")
                : (Loc.IsEnglish ? $"{offCnt} items · App stopped, ready to clean" : $"{offCnt} 项 · 应用已退出，可勾选清理");
        }

        BtnSelectRecommended.Content = recoCnt > 0
            ? (Loc.IsEnglish ? $"Select Recommended ({recoCnt})" : $"勾选高置信推荐 ({recoCnt})")
            : Loc.T("BtnSelectReco");

        int unlockedOffCnt = rep.Candidates.Count(c => c.Tier == CleanTier.OfflineCache && c.CanSelect && !c.IsReadOnlyDiagnostic);
        BtnSelectUnlockedOffline.Visibility = unlockedOffCnt > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (unlockedOffCnt > 0)
        {
            BtnSelectUnlockedOffline.Content = Loc.IsEnglish
                ? $"Select Offline ({unlockedOffCnt})"
                : $"勾选已解锁离线 ({unlockedOffCnt})";
        }

        UpdateBreakdownBar(rep);
        UpdateGlobalSafeCleanButton();
        ApplyFilter();
    }

    private void UpdateBreakdownBar(ZoneScanReport? rep)
    {
        bool en = Loc.IsEnglish;
        if (rep == null)
        {
            ColBarSafe.Width = new GridLength(1, GridUnitType.Star);
            ColBarRecycle.Width = new GridLength(1, GridUnitType.Star);
            ColBarOffline.Width = new GridLength(1, GridUnitType.Star);
            TxtBreakdownSummary.Text = en ? "Calculating space breakdown..." : "正在统计空间分布...";
            return;
        }

        long s = Math.Max(0, rep.SafeOnlineBytes);
        long r = Math.Max(0, rep.RecycleCandidateBytes);
        long o = Math.Max(0, rep.OfflineCacheBytes);
        long total = s + r + o;

        if (total <= 0)
        {
            ColBarSafe.Width = new GridLength(rep.DiagnosticBytes > 0 ? 0 : 1, GridUnitType.Star);
            ColBarRecycle.Width = new GridLength(0, GridUnitType.Star);
            ColBarOffline.Width = new GridLength(rep.DiagnosticBytes > 0 ? 1 : 0, GridUnitType.Star);
            TxtBreakdownSummary.Text = rep.DiagnosticBytes > 0
                ? (en ? $"Read-only radar total {CleanCandidate.FormatBytes(rep.DiagnosticBytes)} (never auto-deleted)"
                      : $"只读雷达总计 {CleanCandidate.FormatBytes(rep.DiagnosticBytes)}（严禁自动删除，不计入可释放量）")
                : (en ? "This zone is clean (0 B reclaimable)" : "当前专区已非常洁净（0 B 待清理）");
            return;
        }

        ColBarSafe.Width = new GridLength(s > 0 ? Math.Max(0.03, (double)s / total) : 0, GridUnitType.Star);
        ColBarRecycle.Width = new GridLength(r > 0 ? Math.Max(0.03, (double)r / total) : 0, GridUnitType.Star);
        ColBarOffline.Width = new GridLength(o > 0 ? Math.Max(0.03, (double)o / total) : 0, GridUnitType.Star);

        // Uses CleanableOfflineCacheBytes for accurate per-IDE unlocked accounting!
        long nowCleanable = s + r + Math.Max(0, rep.CleanableOfflineCacheBytes);
        string diagNote = rep.DiagnosticBytes > 0
            ? (en ? $" · Radar {CleanCandidate.FormatBytes(rep.DiagnosticBytes)}" : $" · 只读雷达 {CleanCandidate.FormatBytes(rep.DiagnosticBytes)}")
            : "";
        TxtBreakdownSummary.Text = en
            ? $"Reclaim now {CleanCandidate.FormatBytes(nowCleanable)} / Total {CleanCandidate.FormatBytes(total)} (G {CleanCandidate.FormatBytes(s)} · Y {CleanCandidate.FormatBytes(r)} · B {CleanCandidate.FormatBytes(o)}{diagNote})"
            : $"可立即释放 {CleanCandidate.FormatBytes(nowCleanable)} / 总发现 {CleanCandidate.FormatBytes(total)}（绿 {CleanCandidate.FormatBytes(s)} · 黄 {CleanCandidate.FormatBytes(r)} · 蓝 {CleanCandidate.FormatBytes(o)}{diagNote}）";
    }

    private void UpdateInspector(CleanCandidate? item)
    {
        bool dark = ThemeManager.IsDark;
        if (item == null)
        {
            BadgeInspectorTier.Background = dark ? BrInspDefaultBgDark : BrInspDefaultBg;
            BadgeInspectorTier.BorderBrush = dark ? BrInspDefaultBorderDark : BrInspDefaultBorder;
            TxtInspectorTier.Foreground = dark ? BrInspDefaultInkDark : BrInspDefaultInk;
            TxtInspectorTier.Text = Loc.T("InspectorDefaultTitle");
            TxtInspectorPath.Text = Loc.T("InspectorDefaultPath");
            TxtInspectorVerdict.Text = Loc.T("InspectorDefaultVerdict");
            BtnInspectorCopy.IsEnabled = false;
            BtnInspectorCopyCmd.Visibility = Visibility.Collapsed;
            MenuCtxCopyCmd.Visibility = Visibility.Collapsed;
            return;
        }

        BadgeInspectorTier.Background = GetFrozenHexBrush(item.TierColorHex, dark ? BrInspDefaultBgDark : BrInspDefaultBg);
        BadgeInspectorTier.BorderBrush = GetFrozenHexBrush(item.TierBorderHex, dark ? BrInspDefaultBorderDark : BrInspDefaultBorder);
        TxtInspectorTier.Foreground = GetFrozenHexBrush(item.TierInkHex, dark ? BrInspDefaultInkDark : BrInspDefaultInk);

        TxtInspectorTier.Text = item.TierBadge;
        TxtInspectorPath.Text = item.Path;
        string statsSuffix = item.JunctionCount > 0 || item.RecentSkippedCount > 0
            ? (Loc.IsEnglish ? $" (Protected skips: recent {item.RecentSkippedCount} / junctions {item.JunctionCount})" : $"（自动保护跳过：近期 {item.RecentSkippedCount} / 联接 {item.JunctionCount}）")
            : "";
        TxtInspectorVerdict.Text = item.VerdictImpactText + statsSuffix;
        BtnInspectorCopy.IsEnabled = !string.IsNullOrWhiteSpace(item.Path);

        if (item.HasOfficialCommand)
        {
            BtnInspectorCopyCmd.Visibility = Visibility.Visible;
            BtnInspectorCopyCmd.ToolTip = Loc.IsEnglish
                ? $"Copy official CLI command: {item.OfficialCommand}"
                : $"点击复制官方安全维护命令：{item.OfficialCommand}";
            MenuCtxCopyCmd.Visibility = Visibility.Visible;
            MenuCtxCopyCmd.Header = Loc.IsEnglish
                ? $"Copy Official CLI ({item.OfficialCommand})"
                : $"复制官方命令 ({item.OfficialCommand})";
        }
        else
        {
            BtnInspectorCopyCmd.Visibility = Visibility.Collapsed;
            MenuCtxCopyCmd.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyFilter()
    {
        if (!_reports.TryGetValue(_currentZone, out var rep))
        {
            GridCandidates.ItemsSource = null;
            UpdateCleanButtonState();
            return;
        }

        IEnumerable<CleanCandidate> filtered = rep.Candidates;
        if (RbFilterSafe.IsChecked == true)
            filtered = filtered.Where(c => c.Tier == CleanTier.SafeOnline);
        else if (RbFilterRecycle.IsChecked == true)
            filtered = filtered.Where(c => c.Tier == CleanTier.RecycleCandidate);
        else if (RbFilterOffline.IsChecked == true)
            filtered = filtered.Where(c => c.Tier == CleanTier.OfflineCache);
        else if (RbFilterProtected.IsChecked == true)
            filtered = filtered.Where(c => c.Tier == CleanTier.ProtectedSkipped);

        string kw = (TxtSearch.Text ?? "").Trim();
        if (!string.IsNullOrEmpty(kw))
        {
            filtered = filtered.Where(c =>
                c.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                c.Path.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                c.Reason.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                c.Category.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        filtered = CmbSort.SelectedIndex switch
        {
            1 => filtered.OrderByDescending(c => c.SizeBytes),
            2 => filtered.OrderBy(c => c.NewestWriteLocal),
            3 => filtered.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase),
            _ => filtered.OrderBy(c => c.Tier).ThenByDescending(c => c.IsRecommended).ThenByDescending(c => c.SizeBytes)
        };

        GridCandidates.ItemsSource = filtered.ToList();
        UpdateInspector(GridCandidates.SelectedItem as CleanCandidate);
        UpdateCleanButtonState();
    }

    private void UpdateCleanButtonState()
    {
        if (SettingsStore.IsSettingsCorrupted)
        {
            BtnCleanSelected.IsEnabled = false;
            BtnCleanSelected.Content = Loc.IsEnglish ? "Config Locked" : "配置损坏已锁定";
            return;
        }
        if (_isCleaning || _scanningZones.Contains(_currentZone) || !_reports.TryGetValue(_currentZone, out var rep))
        {
            BtnCleanSelected.IsEnabled = false;
            BtnCleanSelected.Content = Loc.T("BtnCleanZero");
            return;
        }
        var selected = rep.Candidates.Where(c => c.IsSelected && c.CanSelect).ToList();
        long bytes = selected.Sum(c => c.SizeBytes);
        BtnCleanSelected.IsEnabled = selected.Count > 0;
        BtnCleanSelected.Content = selected.Count > 0
            ? (Loc.IsEnglish ? $"Clean Selected ({selected.Count} · {CleanCandidate.FormatBytes(bytes)})" : $"执行已勾选清理 ({selected.Count} 项 · {CleanCandidate.FormatBytes(bytes)})")
            : Loc.T("BtnCleanZero");
    }

    private async Task RefreshScheduleStatusAsync()
    {
        var (installed, summary) = await Task.Run(TaskSchedulerHelper.GetStatus);
        _scheduleInstalled = installed;
        _scheduleLoaded = true;
        TxtScheduleStatus.Text = summary;
        BtnToggleSchedule.Content = installed
            ? (Loc.IsEnglish ? "Disable Weekly Task" : "停用定时任务")
            : (Loc.IsEnglish ? "Enable Weekly Task" : "启用每周定时任务");
    }

    // === Instant Non-Blocking Dynamic Zone Switching ===
    private void ZoneCard_Dynamic_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ZoneId target) return;
        SwitchToZoneInstant(target);
        if (ZoneCatalog.Get(target).HasScheduledTaskStrip && !_scheduleLoaded)
            _ = RefreshScheduleStatusAsync();
        if (!_reports.ContainsKey(target) && !_scanningZones.Contains(target))
            _ = ScanSingleZoneAsync(target);
    }

    private async void BtnRescanZone_Click(object sender, RoutedEventArgs e)
    {
        if (ZoneCatalog.Get(_currentZone).HasScheduledTaskStrip)
            _ = RefreshScheduleStatusAsync();
        await ScanSingleZoneAsync(_currentZone);
    }

    private async void BtnScanAllZones_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning || _scanningZones.Count > 0) return;
        var procs = await RefreshAllProcessBadgesAsync(syncOfflineLocks: false);
        await Task.WhenAll(ZoneCatalog.All.Select(def =>
            ScanSingleZoneAsync(def.Id, silent: true, preloadedProc: procs[def.Id])));
        ApplyCurrentReportToView();
        if (_reports.TryGetValue(_currentZone, out var curRep))
            UpdateBusyIndicators(BuildAllZonesSummaryStatus(GetZoneName(_currentZone), curRep));
        else
            UpdateBusyIndicators(Loc.IsEnglish ? $"Finished scanning all {ZoneCatalog.All.Count} zones." : $"全部 {ZoneCatalog.All.Count} 个专区并行扫描完成。");
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_suppressFilterEvents) ApplyFilter();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) ApplyFilter();
    }

    private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
    }

    private void KpiSafe_Click(object sender, MouseButtonEventArgs e) => RbFilterSafe.IsChecked = true;
    private void KpiRecycle_Click(object sender, MouseButtonEventArgs e) => RbFilterRecycle.IsChecked = true;
    private void KpiOffline_Click(object sender, MouseButtonEventArgs e)
    {
        var def = ZoneCatalog.Get(_currentZone);
        bool diagMode = def.IsReadOnlyZone || def.Id == ZoneId.SystemDrives;
        if (!diagMode && _reports.TryGetValue(_currentZone, out var rep))
        {
            int offCnt = rep.Candidates.Count(c => c.Tier == CleanTier.OfflineCache && !c.IsReadOnlyDiagnostic);
            int diagCnt = rep.Candidates.Count(c => c.IsReadOnlyDiagnostic);
            diagMode = offCnt == 0 && diagCnt > 0;
        }
        if (diagMode) RbFilterProtected.IsChecked = true;
        else RbFilterOffline.IsChecked = true;
    }

    private void ItemCheckbox_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb && cb.DataContext is CleanCandidate cand)
            RecordUserSelectionEdit(_currentZone, cand.StableKey, cand.IsSelected);
        UpdateCleanButtonState();
    }

    private void BtnSelectSafe_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.ItemsSource is not IEnumerable<CleanCandidate> visible) return;
        int cnt = 0;
        foreach (var c in visible)
        {
            if (c.Tier == CleanTier.SafeOnline && c.CanSelect)
            {
                c.IsSelected = true;
                RecordUserSelectionEdit(_currentZone, c.StableKey, true);
                cnt++;
            }
        }
        UpdateCleanButtonState();
        TxtStatusLine.Text = cnt > 0
            ? (Loc.IsEnglish ? $"Selected {cnt} Green Safe Online item(s) in current view." : $"已勾选当前视图中 {cnt} 项绿区在线安全缓存（不含被筛选隐藏的项目）。")
            : (Loc.IsEnglish ? "No selectable Green Safe Online items in current view." : "当前视图中暂无可勾选的绿区在线安全项。");
    }

    private void BtnSelectRecommended_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.ItemsSource is not IEnumerable<CleanCandidate> visible) return;
        int cnt = 0;
        foreach (var c in visible)
        {
            if (c.IsRecommended && c.CanSelect)
            {
                c.IsSelected = true;
                RecordUserSelectionEdit(_currentZone, c.StableKey, true);
                cnt++;
            }
        }
        UpdateCleanButtonState();
        TxtStatusLine.Text = cnt > 0
            ? (Loc.IsEnglish ? $"Selected {cnt} recommended item(s). Review each action before confirming." : $"已勾选当前视图中 {cnt} 项推荐清理项，请在确认前核对每项的处理方式。")
            : (Loc.IsEnglish ? "No additional high-confidence items in current view." : "当前视图中暂无额外高置信推荐项。");
    }

    private void BtnClearSelection_Click(object sender, RoutedEventArgs e)
    {
        if (!_reports.TryGetValue(_currentZone, out var rep)) return;
        foreach (var c in rep.Candidates)
        {
            c.IsSelected = false;
            RecordUserSelectionEdit(_currentZone, c.StableKey, false);
        }
        UpdateCleanButtonState();
    }

    private void BtnLocateSelected_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.SelectedItem is not CleanCandidate item)
        {
            MessageBox.Show(this, "请先在列表中单击选中一行，或直接双击该行打开所在目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenInExplorer(item.Path);
    }

    private async void BtnWhitelistSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning) return;
        if (GridCandidates.SelectedItem is not CleanCandidate item)
        {
            MessageBox.Show(this, "请先在列表中选中要永久保留的项目，再点击「加入白名单」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await AddCandidateToWhitelistAsync(item);
    }

    private void GridCandidates_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateInspector(GridCandidates.SelectedItem as CleanCandidate);
    }

    private void GridCandidates_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not DataGridRow)
            dep = VisualTreeHelper.GetParent(dep);
        if (dep is DataGridRow row && row.Item is CleanCandidate item)
            OpenInExplorer(item.Path);
    }

    private async void BtnSpaceMap_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning) return;
        string targetPath;
        string title;
        if (GridCandidates.SelectedItem is CleanCandidate item && (Directory.Exists(item.Path) || File.Exists(item.Path)))
        {
            targetPath = item.Path;
            title = item.Title;
        }
        else
        {
            var def = ZoneCatalog.Get(_currentZone);
            targetPath = def.ResolveDefaultRadarPath(SettingsStore.Load());
            title = def.DisplayName;
        }

        if (!Directory.Exists(targetPath) && !File.Exists(targetPath))
        {
            MessageBox.Show(this,
                Loc.IsEnglish ? $"Target path does not exist: {targetPath}" : $"目标路径不存在：{targetPath}",
                Loc.IsEnglish ? "Space Radar" : "空间雷达", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Block opening Space Radar on NTFS junctions/symlinks (e.g. "junction skipped" candidate rows) so we never follow reparse targets!
        if (targetPath.TrimEnd('\\', '/').Length > 3 && SafetyGuard.HasReparsePointInChain(targetPath))
        {
            MessageBox.Show(this,
                Loc.IsEnglish
                    ? $"Target path or its ancestor is an NTFS junction/symlink and will not be traversed:\n{targetPath}"
                    : $"目标目录或其祖先链包含 NTFS 目录联接/符号链接，按只读安全红线禁止穿越枚举：\n{targetPath}",
                Loc.IsEnglish ? "Junction Protection" : "联接安全保护", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (GlassDialogs.ShowSpaceMapDialog(this, targetPath, title))
        {
            await ScanSingleZoneAsync(_currentZone);
        }
    }

    private bool ConfirmLargeCleanup(IEnumerable<CleanCandidate> candidates)
    {
        if (!SafetyGuard.RequiresLargeCleanupConfirmation(candidates)) return true;
        bool en = Loc.IsEnglish;
        return MessageBox.Show(this,
            en ? "This operation permanently deletes more than 2 GiB or 20,000 files. Continue?"
               : "本次直接删除总量超过 2 GiB 或 20,000 个文件。确认继续永久删除？",
            en ? "Large permanent cleanup" : "大批量永久删除确认",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async void BtnQuickCleanAllSafe_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning || _scanningZones.Count > 0) return;
        bool en = Loc.IsEnglish;
        SettingsStore.ReloadFromDisk();
        if (SettingsStore.IsSettingsCorrupted)
        {
            MessageBox.Show(this,
                en ? $"settings.json is corrupted ({SettingsStore.SettingsLoadError}); cleanup is locked." : $"配置文件 settings.json 已损坏（{SettingsStore.SettingsLoadError}），清理操作已锁定。",
                en ? "Protection Lock" : "配置保护锁定", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var allSafe = new List<(ZoneId Zone, CleanCandidate Item)>();
        foreach (var def in ZoneCatalog.All.Where(d => !d.IsReadOnlyZone))
        {
            if (!_reports.TryGetValue(def.Id, out var rep)) continue;
            foreach (var c in rep.Candidates.Where(x => x.Tier == CleanTier.SafeOnline && x.CanSelect && !x.IsReadOnlyDiagnostic && !x.IsCautionAlert))
                allSafe.Add((def.Id, c));
        }

        if (allSafe.Count == 0)
        {
            MessageBox.Show(this,
                en ? "All writable zones have 0 Green Safe Online cache items to clean." : "当前所有专区的绿区在线安全缓存均为 0，无需清理。",
                en ? "Clean All Green" : "一键清理全区绿区", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long totalBytes = allSafe.Sum(x => x.Item.SizeBytes);
        var confirmRows = allSafe.Select(x => (GetZoneName(x.Zone), x.Item, false)).ToList();
        bool okConfirm = GlassDialogs.ShowCleanConfirmDialog(
            this,
            en ? "Confirm Clean All Green Safe Caches" : "确认一键清理全区绿区",
            en
                ? $"Review all {allSafe.Count} Green Safe Online item(s) across writable zones (estimated {CleanCandidate.FormatBytes(totalBytes)}):"
                : $"即将一键清理全部可写专区的【绿区 · 在线安全】项目（共 {allSafe.Count} 项，预计处理 {CleanCandidate.FormatBytes(totalBytes)}），请核对完整清单：",
            en
                ? "Check the action for each green item. Direct cleanup permanently deletes the listed cache files. Recycle actions send files individually to the Windows Recycle Bin and keep directory structures. Files added since the scan stay in place."
                : "请核对各绿区项目的处理方式。直接清理会永久删除清单中的缓存文件。标为回收的文件逐个移入 Windows 回收站，目录结构保留。扫描后新增的文件留在原处。",
            confirmRows,
            hiddenCount: 0);
        if (!okConfirm || !ConfirmLargeCleanup(allSafe.Select(x => x.Item))) return;

        _isCleaning = true;
        UpdateBusyIndicators(en ? $"Cleaning Green safe caches ({allSafe.Count} items)..." : $"正在跨区执行绿区安全清理（共 {allSafe.Count} 项）...");
        try
        {
            long grandFreed = 0;
            long grandRecycled = 0;
            int grandOk = 0;
            int grandBlocked = 0;
            var touchedZones = allSafe.Select(x => x.Zone).Distinct().ToList();

            await Task.Run(() =>
            {
                foreach (var z in touchedZones)
                {
                    var items = allSafe.Where(x => x.Zone == z).Select(x => x.Item).ToList();
                    var audit = new CleanRunAudit { Zone = z.ToString(), SelectedCount = items.Count };
                    foreach (var it in items)
                    {
                        var outcome = SafetyGuard.ExecuteCandidate(it);
                        audit.Outcomes.Add(outcome);
                        audit.TotalFreedBytes += outcome.FreedBytes;
                        audit.TotalRecycledBytes += outcome.RecycledBytes;
                        grandFreed += outcome.FreedBytes;
                        grandRecycled += outcome.RecycledBytes;
                        if (outcome.Succeeded) grandOk++;
                        if (outcome.Blocked) grandBlocked++;
                        Dispatcher.Invoke(() =>
                        {
                            it.StatusText = outcome.Message;
                            it.IsSelected = false;
                        });
                    }
                    SafetyGuard.WriteAuditLog(audit);
                }
            });

            SettingsStore.RecordCumulativeTotals(grandFreed, grandRecycled);
            RefreshCumulativeFreed();
            RefreshDiskSpace();
            _ = RefreshRecycleBinAsync();
            _isCleaning = false;
            UpdateBusyIndicators(en
                ? $"Green cleanup complete: {grandOk} OK, {grandBlocked} blocked/skipped, freed {CleanCandidate.FormatBytes(grandFreed)}, recycled {CleanCandidate.FormatBytes(grandRecycled)}."
                : $"全区绿区清理完成：成功 {grandOk} 项，拦截/跳过 {grandBlocked} 项，直接释放 {CleanCandidate.FormatBytes(grandFreed)}，移入回收站 {CleanCandidate.FormatBytes(grandRecycled)}。");

            await Task.WhenAll(touchedZones.Select(z => ScanSingleZoneAsync(z, silent: true)));
            ApplyCurrentReportToView();

            MessageBox.Show(this,
                en
                    ? $"All-zone Green cleanup completed!\n\n• Zones touched: {touchedZones.Count}\n• Succeeded: {grandOk}\n• Blocked / Skipped: {grandBlocked}\n• Permanently freed now: {CleanCandidate.FormatBytes(grandFreed)}\n• Sent to Recycle Bin (freed when emptied): {CleanCandidate.FormatBytes(grandRecycled)}"
                    : $"全区绿区一键清理已完成！\n\n• 涉及专区：{touchedZones.Count} 个\n• 成功：{grandOk} 项\n• 拦截/跳过：{grandBlocked} 项\n• 已立即释放磁盘空间：{CleanCandidate.FormatBytes(grandFreed)}\n• 已移入回收站（清空回收站后释放）：{CleanCandidate.FormatBytes(grandRecycled)}",
                en ? "Green Cleanup Complete" : "全区绿区清理完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _isCleaning = false;
            UpdateBusyIndicators(en ? $"Cleanup error: {ex.Message}" : $"跨区清理异常：{ex.Message}");
            MessageBox.Show(this, ex.Message, en ? "Cleanup Error" : "清理出错", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MenuOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.SelectedItem is CleanCandidate item) OpenInExplorer(item.Path);
    }

    private void MenuCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.SelectedItem is CleanCandidate item)
        {
            try { Clipboard.SetText(item.Path); TxtStatusLine.Text = $"已复制路径：{item.Path}"; } catch { }
        }
    }

    private async void MenuAddWhitelist_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning) return;
        if (GridCandidates.SelectedItem is CleanCandidate item)
            await AddCandidateToWhitelistAsync(item);
    }

    private async void MenuRemoveWhitelist_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning) return;
        if (GridCandidates.SelectedItem is not CleanCandidate item) return;
        if (SettingsStore.RemoveWhitelist(item.Path))
        {
            TxtStatusLine.Text = $"已移出白名单：{item.Title}，正在刷新...";
            await ScanSingleZoneAsync(_currentZone);
        }
        else
        {
            TxtStatusLine.Text = "该项目不在用户白名单中（红区系统保护不可移出）。";
        }
    }

    private async Task AddCandidateToWhitelistAsync(CleanCandidate item)
    {
        if (item.ActionType == CleanActionType.RecycleBatchDirectories)
        {
            MessageBox.Show(this, "该项为多个临时缓存目录汇总，无需加入白名单。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SettingsStore.AddWhitelist(item.Path))
        {
            TxtStatusLine.Text = $"已将「{item.Title}」加入永久保留白名单，正在刷新...";
            await ScanSingleZoneAsync(_currentZone);
        }
        else
        {
            TxtStatusLine.Text = $"「{item.Title}」已在白名单中。";
        }
    }

    private static void OpenInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private async void BtnCleanSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning || _scanningZones.Contains(_currentZone) || !_reports.TryGetValue(_currentZone, out var rep)) return;
        bool en = Loc.IsEnglish;
        SettingsStore.ReloadFromDisk();
        if (SettingsStore.IsSettingsCorrupted)
        {
            MessageBox.Show(this,
                en ? $"settings.json is corrupted ({SettingsStore.SettingsLoadError}); cleanup is locked." : $"配置文件 settings.json 已损坏（{SettingsStore.SettingsLoadError}），清理操作已锁定。",
                en ? "Protection Lock" : "配置保护锁定", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selected = rep.Candidates.Where(c => c.IsSelected && c.CanSelect && !c.IsReadOnlyDiagnostic && !c.IsCautionAlert).ToList();
        if (selected.Count == 0) return;

        var visibleSet = (GridCandidates.ItemsSource as IEnumerable<CleanCandidate>)?.ToHashSet() ?? new HashSet<CleanCandidate>();
        int hiddenSelected = selected.Count(c => !visibleSet.Contains(c));
        long totalBytes = selected.Sum(c => c.SizeBytes);
        string zName = GetZoneName(_currentZone);

        var confirmRows = selected.Select(s => (zName, s, !visibleSet.Contains(s))).ToList();
        bool confirmed = GlassDialogs.ShowCleanConfirmDialog(
            this,
            en ? "Confirm Safe Cleanup" : "确认执行安全清理",
            en
                ? $"About to clean {selected.Count} selected item(s) in [{zName}] (estimated {CleanCandidate.FormatBytes(totalBytes)}). Review the complete list below:"
                : $"即将清理【{zName}】已勾选的 {selected.Count} 项（预计处理 {CleanCandidate.FormatBytes(totalBytes)}），请核对下方完整清单：",
            en
                ? "Direct cleanup permanently deletes the listed cache files. Recycle actions keep the directory structure and process files individually. You can restore a file while it remains in the Recycle Bin. If Windows cannot confirm recycling, check the audit log and the Recycle Bin before retrying."
                : "直接清理会永久删除清单中的缓存文件。回收操作保留目录结构，逐个处理文件。文件仍在回收站时可以还原。若 Windows 未能确认回收，请先核对日志和回收站再重试。",
            confirmRows,
            hiddenSelected);
        if (!confirmed || !ConfirmLargeCleanup(selected)) return;

        _isCleaning = true;
        UpdateBusyIndicators(en ? $"Cleaning {selected.Count} selected item(s)..." : $"正在执行清理（共 {selected.Count} 项）...");
        try
        {
            var audit = new CleanRunAudit
            {
                Zone = _currentZone.ToString(),
                SelectedCount = selected.Count
            };

            await Task.Run(() =>
            {
                foreach (var item in selected)
                {
                    var outcome = SafetyGuard.ExecuteCandidate(item);
                    audit.Outcomes.Add(outcome);
                    audit.TotalFreedBytes += outcome.FreedBytes;
                    audit.TotalRecycledBytes += outcome.RecycledBytes;
                    Dispatcher.Invoke(() =>
                    {
                        item.StatusText = outcome.Message;
                        item.IsSelected = false;
                    });
                }
            });

            string logPath = SafetyGuard.WriteAuditLog(audit);
            SettingsStore.RecordCumulativeTotals(audit.TotalFreedBytes, audit.TotalRecycledBytes);
            RefreshCumulativeFreed();
            _ = RefreshRecycleBinAsync();
            TxtLastAuditHint.Text = en ? $"Latest log: {Path.GetFileName(logPath)}" : $"最新日志：{Path.GetFileName(logPath)}";
            int okCnt = audit.Outcomes.Count(o => o.Succeeded);
            int blockedCnt = audit.Outcomes.Count(o => o.Blocked);

            _isCleaning = false;
            UpdateBusyIndicators(en
                ? $"Cleanup done: {okCnt} OK, {blockedCnt} blocked/skipped, freed {CleanCandidate.FormatBytes(audit.TotalFreedBytes)}, recycled {CleanCandidate.FormatBytes(audit.TotalRecycledBytes)}."
                : $"清理完成：成功 {okCnt} 项，拦截/跳过 {blockedCnt} 项，直接释放 {CleanCandidate.FormatBytes(audit.TotalFreedBytes)}，移入回收站 {CleanCandidate.FormatBytes(audit.TotalRecycledBytes)}。");

            await ScanSingleZoneAsync(_currentZone);
            MessageBox.Show(this,
                en
                    ? $"Cleanup completed!\n\n• Succeeded: {okCnt}\n• Blocked / Skipped: {blockedCnt}\n• Permanently freed now: {CleanCandidate.FormatBytes(audit.TotalFreedBytes)}\n• Sent to Recycle Bin (freed when emptied): {CleanCandidate.FormatBytes(audit.TotalRecycledBytes)}\n• Audit log: {logPath}"
                    : $"本次清理已完成！\n\n• 成功：{okCnt} 项\n• 拦截/跳过：{blockedCnt} 项\n• 已立即释放磁盘空间：{CleanCandidate.FormatBytes(audit.TotalFreedBytes)}\n• 已移入回收站（清空回收站后释放）：{CleanCandidate.FormatBytes(audit.TotalRecycledBytes)}\n• 审计日志：{logPath}",
                en ? "Cleanup Complete" : "清理完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _isCleaning = false;
            UpdateBusyIndicators(en ? $"Execution error: {ex.Message}" : $"执行异常：{ex.Message}");
            MessageBox.Show(this, ex.Message, en ? "Cleanup Error" : "清理出错", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnExportReport_Click(object sender, RoutedEventArgs e)
    {
        if (!_reports.TryGetValue(_currentZone, out var rep))
        {
            MessageBox.Show(this, "请先等待当前专区扫描完成后再导出体检报告。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Directory.CreateDirectory(SafetyGuard.ReportsDir);
            string fileName = $"audit-{_currentZone.ToString().ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}.md";
            string fullPath = Path.Combine(SafetyGuard.ReportsDir, fileName);

            var md = new StringBuilder();
            md.AppendLine($"# {GetZoneName(_currentZone)} 清理体检报告");
            md.AppendLine($"- 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            md.AppendLine($"- 扫描状态：{rep.Status}（耗时 {rep.ElapsedMs} ms，权限受限 {rep.AccessDeniedCount} 处）");
            md.AppendLine($"- 应用状态：{(rep.ProcessInfo.IsRunning ? $"运行中 ({rep.ProcessInfo.RunningPids.Count} 进程)" : "已退出")}");
            md.AppendLine($"- 在线安全可清：{CleanCandidate.FormatBytes(rep.SafeOnlineBytes)} | 回收站候选：{CleanCandidate.FormatBytes(rep.RecycleCandidateBytes)} | 离线缓存：{CleanCandidate.FormatBytes(rep.OfflineCacheBytes)} | 只读雷达诊断：{CleanCandidate.FormatBytes(rep.DiagnosticBytes)}");
            md.AppendLine();
            md.AppendLine("| 分级 | 体积 | 文件数 | 最新修改 | 项目 | 路径 | 说明 |");
            md.AppendLine("|---|---:|---:|---|---|---|---|");
            foreach (var c in rep.Candidates)
                md.AppendLine($"| {c.TierBadge} | {c.SizeText} | {c.FileCount} | {c.LastWriteText} | {c.Title} | `{c.Path}` | {c.Reason} |");

            File.WriteAllText(fullPath, md.ToString(), new UTF8Encoding(false));
            TxtLastAuditHint.Text = $"报告：{fileName}";
            TxtStatusLine.Text = $"已导出体检报告：{fullPath}";
            OpenInExplorer(fullPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导出失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnToggleSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning) return;
        BtnToggleSchedule.IsEnabled = false;
        bool wantEnable = !_scheduleInstalled;
        var (ok, msg) = await Task.Run(() => TaskSchedulerHelper.SetEnabled(wantEnable));
        await RefreshScheduleStatusAsync();
        BtnToggleSchedule.IsEnabled = !_isCleaning;
        TxtStatusLine.Text = msg;
        if (!ok) MessageBox.Show(this, msg, "计划任务操作提示", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BtnOverviewDashboard_Click(object sender, RoutedEventArgs e)
    {
        GlassDialogs.ShowCrossZoneOverviewDialog(
            this,
            _reports,
            targetZone => SwitchToZoneInstant(targetZone),
            async changedZone => await ScanSingleZoneAsync(changedZone, silent: true));
    }

    private void SyncThemeButtonAndVisuals()
    {
        bool dark = ThemeManager.IsDark;
        TxtThemeToggle.Text = dark ? Loc.T("BtnThemeToLight") : Loc.T("BtnThemeToDark");
        try { IconThemeGlyph.Data = Geometry.Parse(dark ? SunGlyphData : MoonGlyphData); } catch { }

        foreach (var item in _sidebarByZone.Values) item.NotifyThemeChanged();
        foreach (var rep in _reports.Values)
            foreach (var c in rep.Candidates) c.NotifyThemeChanged();

        ApplyHeaderProcessBadge();
        RefreshDiskSpace();
        _ = RefreshRecycleBinAsync();
        UpdateInspector(GridCandidates.SelectedItem as CleanCandidate);
        GridCandidates.Items.Refresh();
    }

    private void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        string nextTheme = ThemeManager.IsDark ? "light" : "dark";
        ThemeManager.ApplyTheme(nextTheme);
        SettingsStore.TryUpdateAndSave(s => s.UiTheme = nextTheme, out _);
        SyncThemeButtonAndVisuals();
        TxtStatusLine.Text = Loc.IsEnglish
            ? $"Switched theme to {(ThemeManager.IsDark ? "Midnight Aurora Dark" : "Glacier Light")}."
            : $"已切换至{(ThemeManager.IsDark ? "午夜极光深色" : "冰蓝液态浅色")}玻璃主题。";
    }

    private void BtnCommandPalette_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void OpenCommandPalette()
    {
        bool en = Loc.IsEnglish;
        var cmds = new List<PaletteCommandItem>();

        // 1. Direct jump to all 7 AI zones
        foreach (var def in ZoneCatalog.All)
        {
            var target = def.Id;
            cmds.Add(new PaletteCommandItem
            {
                Id = "zone:" + def.Slug,
                Category = en ? "Zone" : "专区",
                Title = def.LocalizedDisplayName,
                Subtitle = def.LocalizedSubtitle,
                SearchKeywords = $"{def.Slug} {def.DisplayName} {def.DisplayNameEn}",
                CanExecute = () => !_isCleaning,
                Execute = () =>
                {
                    SwitchToZoneInstant(target);
                    if (def.HasScheduledTaskStrip && !_scheduleLoaded) _ = RefreshScheduleStatusAsync();
                    if (!_reports.ContainsKey(target) && !_scanningZones.Contains(target)) _ = ScanSingleZoneAsync(target);
                }
            });
        }

        // 2. High-frequency actions (all sharing _isCleaning guard)
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:overview",
            Category = en ? "View" : "视图",
            Title = en ? "Open Cross-Zone Overview & Top 10" : "打开跨区总览与 Top 10 空间大户",
            Subtitle = en ? $"Compare all {ZoneCatalog.All.Count} zones side-by-side" : $"一览 {ZoneCatalog.All.Count} 大专区总占用与前 10 大空间大户",
            Shortcut = "Ctrl+D",
            SearchKeywords = "dashboard overview top10 总览 大户",
            CanExecute = () => !_isCleaning,
            Execute = () => BtnOverviewDashboard_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:radar",
            Category = en ? "Radar" : "雷达",
            Title = en ? "Open Space Radar · Treemap (Current Selection / Zone)" : "打开空间雷达 · Treemap 方块地图",
            Subtitle = en ? "Interactive read-only squarified treemap with breadcrumb drill-down" : "交互式只读空间地图与面包屑下钻（不删除任何文件）",
            SearchKeywords = "treemap space map radar 空间雷达 地图 透视",
            CanExecute = () => !_isCleaning,
            Execute = () => BtnSpaceMap_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:scan-current",
            Category = en ? "Scan" : "扫描",
            Title = en ? "Rescan Current Zone" : "重新扫描当前专区",
            Subtitle = en ? "Refresh the currently open zone immediately" : "立即重新扫描当前打开的专区",
            Shortcut = "F5",
            SearchKeywords = "rescan current zone refresh 重扫 刷新 当前",
            CanExecute = () => !_isCleaning && !_scanningZones.Contains(_currentZone),
            Execute = () => BtnRescanZone_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:scan-all",
            Category = en ? "Scan" : "扫描",
            Title = en ? $"Rescan All {ZoneCatalog.All.Count} Zones in Parallel" : $"一键并行重新扫描全部 {ZoneCatalog.All.Count} 个专区",
            Subtitle = en ? "Read-only parallel audit across every zone" : "全区只读高速并行体检",
            Shortcut = "Ctrl+Shift+R",
            SearchKeywords = "rescan scan all 扫描 刷新 全区",
            CanExecute = () => !_isCleaning && _scanningZones.Count == 0,
            Execute = () => BtnScanAllZones_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:clean-green",
            Category = en ? "Clean" : "清理",
            Title = en ? "One-Click Clean All Green Safe Caches" : "一键清理全区绿区在线安全缓存",
            Subtitle = en ? "Safely cleans only Green expired unlocked caches across writable zones" : "仅清理全部可写专区的绿区安全项，执行前弹窗确认",
            SearchKeywords = "clean green safe 绿区 一键清理",
            CanExecute = () => !_isCleaning && _scanningZones.Count == 0 && BtnQuickCleanAllSafe.IsEnabled,
            Execute = () => BtnQuickCleanAllSafe_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:theme",
            Category = en ? "Appearance" : "外观",
            Title = ThemeManager.IsDark
                ? (en ? "Switch to Glacier Light Glass Theme" : "切换为冰蓝液态浅色主题")
                : (en ? "Switch to Midnight Aurora Dark Glass Theme" : "切换为午夜极光深色主题"),
            Subtitle = en ? "Instant zero-restart dual-theme switch with Windows 11 DWM chrome" : "零重启无缝切换双主题与 Windows 11 原生标题栏材质",
            Shortcut = "Ctrl+T",
            SearchKeywords = "theme dark light 主题 深色 浅色 夜间",
            Execute = () => BtnThemeToggle_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:lang",
            Category = en ? "Appearance" : "外观",
            Title = en ? "Switch UI Language to Simplified Chinese (中文)" : "切换界面语言为英文 (English)",
            Subtitle = en ? "Instant bilingual UI switch persisted in settings.json" : "零重启切换全界面中英文",
            SearchKeywords = "language english chinese i18n 语言 英文 中文",
            Execute = () => BtnLangToggle_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:history",
            Category = en ? "Audit" : "审计",
            Title = en ? "Open Cleanup History & Space Trend Chart" : "查看清理历史与空间释放趋势图",
            Subtitle = en ? "Inspect past JSON audit logs and cumulative space reclaimed" : "查看最近 12 次释放柱状趋势与完整 JSON 审计日志",
            SearchKeywords = "history logs trend chart 历史 趋势 日志",
            Execute = () => BtnShowHistory_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:settings",
            Category = en ? "Settings" : "设置",
            Title = en ? "Rules, Whitelist, Custom Workspaces & Backup Import/Export" : "规则阈值、白名单、自定义工作区与配置导入/导出",
            Subtitle = en ? "Configure thresholds, tray alerts, custom roots, and JSON backups" : "管理保留天数、托盘低空间预警、工作区与配置备份",
            SearchKeywords = "settings whitelist rules import export backup 设置 规则 白名单 导出 导入",
            CanExecute = () => !_isCleaning,
            Execute = () => BtnShowSettings_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:export-md",
            Category = en ? "Audit" : "审计",
            Title = en ? "Export Current Zone Audit Report (Markdown)" : "导出当前专区 Markdown 体检报告",
            Subtitle = en ? "Save full read-only audit table to reports directory" : "保存当前专区的分级明细与路径表",
            SearchKeywords = "export report markdown 导出 报告",
            CanExecute = () => !_isCleaning && !_scanningZones.Contains(_currentZone),
            Execute = () => BtnExportReport_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:recycle",
            Category = en ? "System" : "系统",
            Title = en ? "Open Windows Recycle Bin" : "打开 Windows 回收站",
            Subtitle = en ? "Review or restore files still in the Windows Recycle Bin" : "查看或还原仍在 Windows 回收站中的文件",
            SearchKeywords = "recycle bin trash 回收站",
            Execute = () => BtnOpenRecycleBin_Click(this, new RoutedEventArgs())
        });
        cmds.Add(new PaletteCommandItem
        {
            Id = "act:update",
            Category = en ? "System" : "系统",
            Title = en ? "Check for Latest GitHub Release (Manual Only)" : "手动检查 GitHub 最新版本",
            Subtitle = en ? "Zero background telemetry — checks official repository only when clicked" : "零后台联网；仅在主动点击时核验官方仓库最新 Release",
            SearchKeywords = "update release github version 检查更新 版本",
            CanExecute = () => !_checkingUpdate,
            Execute = () => _ = CheckForUpdatesAsync()
        });

        CommandPaletteDialog.Show(this, cmds);
    }

    private void BtnSelectUnlockedOffline_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.ItemsSource is not IEnumerable<CleanCandidate> visible) return;
        int cnt = 0;
        foreach (var c in visible)
        {
            if (c.Tier == CleanTier.OfflineCache && c.CanSelect && !c.IsReadOnlyDiagnostic)
            {
                c.IsSelected = true;
                RecordUserSelectionEdit(_currentZone, c.StableKey, true);
                cnt++;
            }
        }
        UpdateCleanButtonState();
        TxtStatusLine.Text = Loc.IsEnglish
            ? (cnt > 0 ? $"Selected {cnt} unlocked offline cache item(s) in current view." : "No unlocked offline caches visible.")
            : (cnt > 0 ? $"已勾选当前视图中 {cnt} 项已解锁的离线缓存（保留登录态与目录骨架）。" : "当前视图中暂无已解锁的离线缓存。");
    }

    private void BtnCopyOfficialCmd_Click(object sender, RoutedEventArgs e)
    {
        if (GridCandidates.SelectedItem is not CleanCandidate item || !item.HasOfficialCommand) return;
        try
        {
            Clipboard.SetText(item.OfficialCommand);
            TxtStatusLine.Text = Loc.IsEnglish
                ? $"Copied official CLI command: {item.OfficialCommand}"
                : $"已复制官方安全维护命令：{item.OfficialCommand}（可在终端中手动执行）";
        }
        catch { }
    }

    private void BadgeVersion_Click(object sender, MouseButtonEventArgs e) => _ = CheckForUpdatesAsync();

    private async Task CheckForUpdatesAsync()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        TxtStatusLine.Text = Loc.IsEnglish
            ? "Checking official GitHub Releases for updates..."
            : "正在核验 GitHub 官方仓库最新版本...";
        try
        {
            var res = await UpdateCheckService.CheckLatestAsync();
            TxtStatusLine.Text = res.Message;
            if (res.Succeeded && res.HasUpdate)
            {
                var ans = MessageBox.Show(this, res.Message, Loc.T("BtnCheckUpdate"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (ans == MessageBoxResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo(res.ReleaseUrl) { UseShellExecute = true }); } catch { }
                }
            }
            else
            {
                MessageBox.Show(this, res.Message, Loc.T("BtnCheckUpdate"), MessageBoxButton.OK,
                    res.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!_isCleaning && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            DropOverlay.Visibility = Visibility.Collapsed;
        }
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (_isCleaning || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return;

        string raw = dropped[0];
        if (!SafetyGuard.TryValidateLocalDroppedFolder(raw, out var validDir, out var err))
        {
            TxtStatusLine.Text = err;
            MessageBox.Show(this, err, Loc.IsEnglish ? "Space Radar Guard" : "空间雷达安全拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string title = Path.GetFileName(validDir.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : validDir;
        if (GlassDialogs.ShowSpaceMapDialog(this, validDir, title, startInTreemap: true))
            await ScanSingleZoneAsync(_currentZone);
    }

    private void BtnLangToggle_Click(object sender, RoutedEventArgs e)
    {
        string nextLang = Loc.IsEnglish ? "zh-CN" : "en-US";
        Loc.SetLanguage(nextLang);
        SettingsStore.TryUpdateAndSave(s => s.UiLanguage = nextLang, out _);
        ApplyLocalization();
    }

    private void BtnShowHistory_Click(object sender, RoutedEventArgs e) =>
        GlassDialogs.ShowHistoryDialog(this);

    private async void BtnShowSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_isCleaning) return;
        if (GlassDialogs.ShowSettingsAndWhitelistDialog(this))
        {
            var latest = SettingsStore.Load();
            Loc.SetLanguage(latest.UiLanguage);
            ThemeManager.ApplyTheme(latest.UiTheme);
            ApplyLocalization();
            SyncThemeButtonAndVisuals();
            RefreshPolicyButtonLabel();
            RefreshSidebarDetectionGroups();
            _trayService?.SyncWithSettings(latest, suppressForQa: !string.IsNullOrWhiteSpace(_qaCaptureDir));
            var procs = await RefreshAllProcessBadgesAsync(syncOfflineLocks: false);
            await Task.WhenAll(ZoneCatalog.All.Select(def =>
                ScanSingleZoneAsync(def.Id, silent: true, preloadedProc: procs[def.Id])));
            ApplyCurrentReportToView();
        }
    }

    private void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SafetyGuard.LogsDir);
        OpenInExplorer(SafetyGuard.LogsDir);
    }

    private void BtnOpenRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); } catch { }
    }

    private void BtnShowRedlines_Click(object sender, RoutedEventArgs e)
    {
        string msg = Loc.IsEnglish
            ? "[8-Zone Engine-Authorized Hard Redlines & Dual-Layer Guard]\n\n" +
              "1. Antigravity: Never touches conversations DB, .gemini/antigravity/scratch (default user project & Git workspace), .gemini/config, .env, auth storage (Network/LocalStorage/IndexedDB/Service Worker Database), or active <72h sessions.\n\n" +
              "2. GPT / Codex: Never touches %USERPROFILE%\\.codex & SQLite DBs (O(1) telemetry only), MSIX package, runtimes, or .codex junction targets.\n\n" +
              "3. DeepSeek Harness: Never touches .dsh/profiles, dsh-runtimes, skills junctions, sessions, .credentials.yaml, or auth storage.\n\n" +
              "4. Claude Code (Strict Read-Only): 0 deletable candidates; protects file-history rollback copies, shell-snapshots, projects & credentials.\n\n" +
              "5. AI toolchains. Eligible caches include expired uv, pip, npm and NuGet HTTP downloads and Go build caches. The pnpm store, browser installations and model libraries are read-only.\n\n" +
              "6. AI IDEs (Cursor / Windsurf / Trae): Only top-level offline Electron caches with per-IDE process locking; hard-protects User, state.vscdb, workspaceStorage, extensions & CachedExtensionVSIXs.\n\n" +
              "7. Local AI / VHDX (Strict Read-Only): WSL2/Docker ext4.vhdx, Cline/Roo Code/Continue, ComfyUI, and controlled read-only community packs (0 deletions).\n\n" +
              "8. System C: & All Drives: Only hardcoded trusted user caches (LocalAppData\\Temp, CrashDumps, WER, D3DSCache, GPU shader caches — NEVER arbitrary %TEMP% redirects), shallow Downloads installers/flagged executables, and authorized marker-gated build outputs (excluding bin); WinSxS, Windows\\Installer, Package Cache, hiberfil.sys, pagefile.sys & unconfigured drives stay strictly Caution/Read-Only.\n\n" +
              "9. Every cleanup uses a scanned file list valid for 15 minutes. Direct deletion checks the file handle and is permanent. Recycle actions require confirmation from Windows for each file and preserve directory structures."
            : "【八专区引擎级硬红线保护（双层实时校验 + 执行器授权闸门）】\n\n" +
              "1. Antigravity 专区\n" +
              "   • 永不触碰：conversations 主对话库、.gemini/antigravity/scratch（默认项目源码与 Git 仓库目录）、.gemini/config、.env、登录态 Network/LocalStorage/IndexedDB/Service Worker Database、最近 72 小时会话产物。\n\n" +
              "2. GPT / Codex 专区（ChatGPT 桌面端）\n" +
              "   • 永不触碰：%USERPROFILE%\\.codex 全目录与全部 SQLite 数据库（仅 O(1) 只读诊断）、MSIX 包目录、runtimes、.codex 全部联接目标及含联接目录。\n\n" +
              "3. DeepSeek Harness 专区\n" +
              "   • 永不触碰：.dsh/profiles（含插件联接）、dsh-runtimes、skills 联接、sessions、.credentials.yaml 与登录态。\n\n" +
              "4. Claude Code / Desktop 专区（严格只读诊断模式）\n" +
              "   • 永不触碰：.claude 全目录与 Claude Desktop vm_bundles/缓存，删除候选恒为 0。\n\n" +
              "5. AI 工具链与模型雷达\n" +
              "   • 仅 uv / pip / npm / NuGet HTTP / go-build 超期纯下载与编译缓存开放绿区清理；pnpm / Bun 硬链接库、Cargo / Gradle / NuGet 包库、Playwright 与模型权重均严格只读。\n\n" +
              "6. AI IDE 专区（Cursor / Windsurf / Trae）\n" +
              "   • 仅顶层离线 Electron 缓存按各 IDE 进程独立加锁开放清理；硬保护 User/globalStorage/state.vscdb、workspaceStorage、扩展目录与 CachedExtensionVSIXs。\n\n" +
              "7. 本地 AI 生态与虚拟盘雷达（严格只读）\n" +
              "   • WSL2/Docker ext4.vhdx、Cline/Roo Code/Continue、ComfyUI 与受控只读社区规则包均强制只读（0 删除候选）。\n\n" +
              "8. C 盘与全盘智能体检（安全清理 + 系统高危警戒）\n" +
              "   • 绿区仅硬编码授权可信用户态缓存（绝不信任任意 %TEMP% 重定向）；黄区仅限下载目录单文件与授权工作区 Marker-Gated 产物（剔除 bin）；WinSxS / Installer / Package Cache / hiberfil.sys / pagefile.sys 及未授权数据盘均永久锁定为警戒/只读。\n\n" +
              "9. 通用铁律\n" +
              "   • 每次清理使用有效期为 15 分钟的扫描清单。直接删除逐个核对文件句柄，删除后无法通过回收站还原。回收操作保留目录结构，逐个向 Windows 请求回收确认。";
        MessageBox.Show(this, msg, Loc.T("BtnRedlines"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string GetZoneName(ZoneId z) => ZoneCatalog.Get(z).LocalizedDisplayName;
}
