using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AICleaner;

public static class GlassDialogs
{
    public static void ApplyIceBlueTitleBar(Window win) => ThemeManager.AttachWindowChrome(win);

    private static ListBox CreateThemedListBox(ThemePalette pal) => new()
    {
        Background = pal.Frozen(pal.ControlBg),
        Foreground = pal.Frozen(pal.InkPrimary),
        BorderBrush = pal.Frozen(pal.CardBorder),
        BorderThickness = new Thickness(1),
        FontSize = 12
    };

    private static DataGrid CreateThemedDataGrid(ThemePalette pal, double rowHeight = 36) => new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        HorizontalGridLinesBrush = pal.Frozen(pal.GridLine),
        Background = pal.Frozen(pal.CardBg),
        Foreground = pal.Frozen(pal.InkPrimary),
        RowBackground = Brushes.Transparent,
        AlternatingRowBackground = pal.Frozen(pal.GridAltRowBg),
        BorderBrush = pal.Frozen(pal.CardBorder),
        BorderThickness = new Thickness(1),
        RowHeight = rowHeight,
        FontSize = 12.5
    };

    public static void ShowHistoryDialog(Window owner)
    {
        bool en = Loc.IsEnglish;
        var pal = ThemeManager.CurrentPalette;
        var audits = SafetyGuard.LoadHistoryAudits();
        long totalFreed = audits.Sum(a => a.TotalFreedBytes);

        var win = new Window
        {
            Title = en ? "Cleanup History & Space Trend" : "清理历史与累计释放趋势",
            Owner = owner,
            Width = 800,
            Height = 580,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = pal.CreateDialogBackground(),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = pal.Frozen(pal.InkPrimary),
            ResizeMode = ResizeMode.CanResizeWithGrip
        };
        ThemeManager.AttachWindowChrome(win);

        var root = new DockPanel { Margin = new Thickness(18) };

        var header = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var hGrid = new Grid();
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hLeft = new StackPanel();
        hLeft.Children.Add(new TextBlock
        {
            Text = en
                ? $"Cumulative Space Freed: {CleanCandidate.FormatBytes(totalFreed)} ({audits.Count} runs)"
                : $"累计安全释放：{CleanCandidate.FormatBytes(totalFreed)}（共 {audits.Count} 次记录）",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = pal.Frozen(pal.InkPrimary)
        });
        hLeft.Children.Add(new TextBlock
        {
            Text = en
                ? $"Audit logs saved under {SafetyGuard.LogsDir}. Recycled items remain restorable from Windows Recycle Bin."
                : $"所有审计记录均保存在 {SafetyGuard.LogsDir}，移入回收站的大目录可随时还原。",
            FontSize = 11.5,
            Foreground = pal.Frozen(pal.InkSecondary),
            Margin = new Thickness(0, 3, 0, 0)
        });
        hGrid.Children.Add(hLeft);

        var btnLogs = new Button
        {
            Content = en ? "Open Logs Folder" : "打开日志文件夹",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            VerticalAlignment = VerticalAlignment.Center
        };
        btnLogs.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(SafetyGuard.LogsDir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SafetyGuard.LogsDir}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(win,
                    en ? $"Cannot open logs folder:\n{SafetyGuard.LogsDir}\n\n{ex.Message}" : $"无法打开日志文件夹：\n{SafetyGuard.LogsDir}\n\n原因：{ex.Message}",
                    en ? "Error" : "打开日志失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        Grid.SetColumn(btnLogs, 1);
        hGrid.Children.Add(btnLogs);
        header.Child = hGrid;
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Visual Space-Freed Bar Chart Card (last 12 runs, chronological left-to-right)
        if (audits.Count > 0)
        {
            var recent = audits.Take(12).Reverse().ToList();
            long maxRun = Math.Max(1, recent.Max(a => a.TotalFreedBytes));
            var chartCard = new Border
            {
                Background = pal.Frozen(pal.CardBg),
                BorderBrush = pal.Frozen(pal.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var chartStack = new StackPanel();
            chartStack.Children.Add(new TextBlock
            {
                Text = en ? $"Recent {recent.Count} Cleanup Runs · Space Reclaimed Trend" : $"最近 {recent.Count} 次清理释放趋势",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = pal.Frozen(pal.InkSecondary),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var barGrid = new Grid { Height = 96 };
            var barFill = new LinearGradientBrush(
                pal.IsDark ? Color.FromRgb(56, 189, 248) : Color.FromRgb(59, 130, 246),
                pal.IsDark ? Color.FromRgb(37, 99, 235) : Color.FromRgb(2, 132, 199),
                90);
            barFill.Freeze();

            for (int i = 0; i < recent.Count; i++)
            {
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var item = recent[i];
                double ratio = (double)item.TotalFreedBytes / maxRun;
                double barH = item.TotalFreedBytes > 0 ? Math.Max(8.0, ratio * 58.0) : 3.0;

                var colStack = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(3, 0, 3, 0),
                    ToolTip = $"{item.DisplayTime}\n{item.ZoneLabel}\n{item.SummaryLine}"
                };
                colStack.Children.Add(new TextBlock
                {
                    Text = CleanCandidate.FormatBytes(item.TotalFreedBytes),
                    FontSize = 9.5,
                    Foreground = pal.Frozen(pal.InkMuted),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 3)
                });
                colStack.Children.Add(new Border
                {
                    Height = barH,
                    CornerRadius = new CornerRadius(4, 4, 2, 2),
                    Background = barFill,
                    MaxWidth = 34
                });
                string shortDate = item.DisplayTime.Length >= 10 ? item.DisplayTime.Substring(5, 5) : item.DisplayTime;
                colStack.Children.Add(new TextBlock
                {
                    Text = shortDate,
                    FontSize = 9.5,
                    Foreground = pal.Frozen(pal.InkMuted),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0)
                });
                Grid.SetColumn(colStack, i);
                barGrid.Children.Add(colStack);
            }
            chartStack.Children.Add(barGrid);
            chartCard.Child = chartStack;
            DockPanel.SetDock(chartCard, Dock.Top);
            root.Children.Add(chartCard);
        }

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var btnClose = new Button
        {
            Content = en ? "Close" : "关闭",
            Style = (Style)Application.Current.FindResource("PrimaryGlassBtn"),
            MinWidth = 88,
            IsCancel = true
        };
        btnClose.Click += (_, _) => win.Close();
        footer.Children.Add(btnClose);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var listBorder = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8)
        };
        if (audits.Count == 0)
        {
            listBorder.Child = new TextBlock
            {
                Text = en
                    ? "No cleanup runs recorded yet.\nOnly read-only scans have been performed; confirmed cleanup audits will appear here."
                    : "暂无清理执行记录。\n你目前只执行过只读扫描，勾选项目并确认清理后会在这里展示明细。",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Foreground = pal.Frozen(pal.InkMuted),
                FontSize = 13
            };
        }
        else
        {
            var lb = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ItemsSource = audits,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            lb.ItemTemplate = CreateHistoryTemplate(pal);
            listBorder.Child = lb;
        }
        root.Children.Add(listBorder);
        win.Content = root;
        win.ShowDialog();
    }

    private static DataTemplate CreateHistoryTemplate(ThemePalette pal)
    {
        var dt = new DataTemplate(typeof(CleanRunAudit));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, pal.Frozen(pal.ControlBg));
        bd.SetValue(Border.BorderBrushProperty, pal.Frozen(pal.CardBorder));
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(Border.PaddingProperty, new Thickness(12, 8, 12, 8));
        bd.SetValue(Border.MarginProperty, new Thickness(2, 3, 2, 3));

        var sp = new FrameworkElementFactory(typeof(StackPanel));

        var row1 = new FrameworkElementFactory(typeof(TextBlock));
        row1.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(CleanRunAudit.DisplayTime)) { StringFormat = "{0}" });
        row1.SetValue(TextBlock.FontSizeProperty, 11.5);
        row1.SetValue(TextBlock.ForegroundProperty, pal.Frozen(pal.InkMuted));
        sp.AppendChild(row1);

        var row2 = new FrameworkElementFactory(typeof(TextBlock));
        row2.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(CleanRunAudit.ZoneLabel)));
        row2.SetValue(TextBlock.FontSizeProperty, 13.5);
        row2.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        row2.SetValue(TextBlock.ForegroundProperty, pal.Frozen(pal.InkPrimary));
        row2.SetValue(TextBlock.MarginProperty, new Thickness(0, 2, 0, 2));
        sp.AppendChild(row2);

        var row3 = new FrameworkElementFactory(typeof(TextBlock));
        row3.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(CleanRunAudit.SummaryLine)));
        row3.SetValue(TextBlock.FontSizeProperty, 12.0);
        row3.SetValue(TextBlock.ForegroundProperty, pal.Frozen(pal.IsDark ? Color.FromRgb(52, 211, 153) : Color.FromRgb(11, 135, 91)));
        sp.AppendChild(row3);

        bd.AppendChild(sp);
        dt.VisualTree = bd;
        return dt;
    }

    public static bool ShowSettingsAndWhitelistDialog(Window owner)
    {
        bool en = Loc.IsEnglish;
        var pal = ThemeManager.CurrentPalette;
        var current = SettingsStore.Load();
        bool changed = false;

        var win = new Window
        {
            Title = en ? "Rules, Whitelist & Custom Workspaces" : "策略阈值、白名单与自定义工作区管理",
            Owner = owner,
            Width = 780,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = pal.CreateDialogBackground(),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = pal.Frozen(pal.InkPrimary),
            ResizeMode = ResizeMode.CanResizeWithGrip,
            MinWidth = 700,
            MinHeight = 560
        };
        ThemeManager.AttachWindowChrome(win);

        var root = new DockPanel { Margin = new Thickness(18) };

        // Footer bar: Left = Export/Import Settings Backup; Right = Cancel / Save
        var footerBar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var leftActions = new StackPanel { Orientation = Orientation.Horizontal };
        var btnExportCfg = new Button
        {
            Content = en ? "Export Backup" : "导出配置备份",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = en ? "Export rules, custom roots, and whitelist to JSON" : "将策略阈值、自定义目录与白名单导出为 JSON 备份"
        };
        var btnImportCfg = new Button
        {
            Content = en ? "Import Backup" : "导入配置",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            ToolTip = en ? "Import a JSON backup (strictly validates all paths and thresholds before applying)" : "导入配置备份（落盘前执行全量安全路径与阈值校验）"
        };
        leftActions.Children.Add(btnExportCfg);
        leftActions.Children.Add(btnImportCfg);
        if (SettingsStore.IsSettingsCorrupted)
        {
            var btnResetCorrupt = new Button
            {
                Content = en ? "Backup & Reset Corrupted Config" : "备份并重置损坏配置",
                Style = (Style)Application.Current.FindResource("GlassBtn"),
                Margin = new Thickness(8, 0, 0, 0),
                Foreground = pal.Frozen(pal.IsDark ? Color.FromRgb(253, 164, 175) : Color.FromRgb(180, 35, 60)),
                ToolTip = en
                    ? "Backs up the unreadable settings.json before resetting to clean defaults"
                    : "先备份无法解析的 settings.json，再恢复默认配置并解除保护锁定"
            };
            btnResetCorrupt.Click += (_, _) =>
            {
                var confirm = MessageBox.Show(win,
                    en
                        ? $"settings.json could not be parsed ({SettingsStore.SettingsLoadError}).\n\nBack up the original file and reset to defaults?"
                        : $"原 settings.json 无法解析（{SettingsStore.SettingsLoadError}）。\n\n是否先将其备份为 .corrupt.*.bak 再恢复默认配置？",
                    en ? "Reset Corrupted Config" : "重置损坏配置",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
                if (SettingsStore.TryBackupAndResetCorruptedSettings(out var bakPath, out var resetErr))
                {
                    changed = true;
                    MessageBox.Show(win,
                        en ? $"Corrupted file backed up to:\n{bakPath}\n\nClean defaults restored." : $"损坏文件已备份至：\n{bakPath}\n\n已恢复默认配置并解除锁定。",
                        en ? "Reset Complete" : "重置完成", MessageBoxButton.OK, MessageBoxImage.Information);
                    win.Close();
                }
                else
                {
                    MessageBox.Show(win, resetErr ?? "Unknown error", en ? "Reset Failed" : "重置失败", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            leftActions.Children.Add(btnResetCorrupt);
        }
        DockPanel.SetDock(leftActions, Dock.Left);
        footerBar.Children.Add(leftActions);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnCancel = new Button
        {
            Content = en ? "Cancel" : "取消",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Margin = new Thickness(0, 0, 8, 0),
            MinWidth = 80,
            IsCancel = true
        };
        btnCancel.Click += (_, _) => win.Close();

        var btnSave = new Button
        {
            Content = en ? "Save & Rescan" : "保存并重新扫描",
            Style = (Style)Application.Current.FindResource("PrimaryGlassBtn")
        };
        rightActions.Children.Add(btnCancel);
        rightActions.Children.Add(btnSave);
        footerBar.Children.Add(rightActions);
        DockPanel.SetDock(footerBar, Dock.Bottom);
        root.Children.Add(footerBar);

        // 2-Tab Frosted Glass Settings Container
        var tabs = new TabControl
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 12.5
        };

        // === TAB 1: Policy Thresholds & Whitelist ===
        var tab1Panel = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };

        var policyCard = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var pStack = new StackPanel();
        pStack.Children.Add(new TextBlock
        {
            Text = en ? "Scan Policy Thresholds (atomically persisted on save)" : "扫描策略阈值（修改后原子落盘并立即生效）",
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = pal.Frozen(pal.InkPrimary),
            Margin = new Thickness(0, 0, 0, 10)
        });

        var pGrid = new Grid();
        pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        pGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cmbTempDays = MakeChoiceBox(new[] { 1, 3, 7, 14 }, current.TempMinAgeDays, en ? " days" : " 天");
        var cmbWsMB = MakeChoiceBox(new[] { 50, 100, 200, 500 }, current.WorkspaceMinSizeMB, " MB");
        var cmbWsDays = MakeChoiceBox(new[] { 3, 7, 14, 30 }, current.WorkspaceMinAgeDays, en ? " days" : " 天");

        pGrid.Children.Add(MakeLabeledField(en ? "Temp Cache Retention" : "临时缓存保留天数", cmbTempDays, 0, pal));
        pGrid.Children.Add(MakeLabeledField(en ? "Workspace Heavy Size Floor" : "工作区大目录体积门槛", cmbWsMB, 2, pal));
        pGrid.Children.Add(MakeLabeledField(en ? "Workspace Idle Grace Period" : "工作区最小静置宽限期", cmbWsDays, 4, pal));
        pStack.Children.Add(pGrid);

        // Optional lightweight tray low-disk-space alert
        var trayRow = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        trayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        trayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chkTray = new CheckBox
        {
            Content = en
                ? "Enable lightweight tray low-disk alert (off by default · zero telemetry · hides to tray on close)"
                : "启用轻量系统托盘低空间预警（默认关闭 · 零网络遥测 · 关闭窗口时最小化至托盘）",
            IsChecked = current.EnableTrayLowSpaceAlert,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        var cmbTrayGb = MakeChoiceBox(new[] { 10, 20, 30, 50, 100 }, current.LowSpaceAlertThresholdGB, en ? " GB alert" : " GB 预警");
        cmbTrayGb.Width = 118;
        cmbTrayGb.Margin = new Thickness(10, 0, 0, 0);
        cmbTrayGb.IsEnabled = current.EnableTrayLowSpaceAlert;
        chkTray.Checked += (_, _) => cmbTrayGb.IsEnabled = true;
        chkTray.Unchecked += (_, _) => cmbTrayGb.IsEnabled = false;
        Grid.SetColumn(cmbTrayGb, 1);
        trayRow.Children.Add(chkTray);
        trayRow.Children.Add(cmbTrayGb);
        pStack.Children.Add(trayRow);

        policyCard.Child = pStack;
        DockPanel.SetDock(policyCard, Dock.Top);
        tab1Panel.Children.Add(policyCard);

        var wlCard = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12)
        };
        var wlDock = new DockPanel();
        var wlTop = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        wlTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        wlTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wlTop.Children.Add(new TextBlock
        {
            Text = en ? "Permanent User Whitelist (right-click any row in main table to add)" : "用户永久保留白名单（主列表右键可一键加入）",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = pal.Frozen(pal.InkPrimary),
            VerticalAlignment = VerticalAlignment.Center
        });
        var btnRemoveWl = new Button
        {
            Content = en ? "Remove Selected" : "移出选中白名单",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Padding = new Thickness(10, 4, 10, 4)
        };
        Grid.SetColumn(btnRemoveWl, 1);
        wlTop.Children.Add(btnRemoveWl);
        DockPanel.SetDock(wlTop, Dock.Top);
        wlDock.Children.Add(wlTop);

        var wlList = CreateThemedListBox(pal);
        foreach (var p in current.WhitelistedPaths) wlList.Items.Add(p);
        wlDock.Children.Add(wlList);
        wlCard.Child = wlDock;
        tab1Panel.Children.Add(wlCard);

        btnRemoveWl.Click += (_, _) =>
        {
            // Draft-only edit in memory: NEVER persist to disk until the user explicitly clicks Save!
            if (wlList.SelectedItem is string s)
                wlList.Items.Remove(s);
        };

        tabs.Items.Add(new TabItem { Header = en ? "Thresholds & Whitelist" : "策略阈值与白名单", Content = tab1Panel });

        // === TAB 2: GUI Custom Workspaces, Codex Cache Root & Extra Protected Redlines ===
        static string? PickFolder(Window ownerWin, string title)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title };
            return dlg.ShowDialog(ownerWin) == true ? dlg.FolderName : null;
        }

        var tab2Grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        tab2Grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tab2Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        tab2Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        tab2Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        tab2Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var cacheCard = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10)
        };
        var cacheStack = new StackPanel();
        cacheStack.Children.Add(new TextBlock
        {
            Text = en
                ? "Custom Codex Cache Root (optional, e.g. moved to another drive; auto-protects runtimes / plugin-staging / command-staging)"
                : "自定义 Codex 缓存根目录（可选：如已迁移至其他磁盘；自动硬保护 runtimes / plugin-staging / command-staging）",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = pal.Frozen(pal.InkPrimary),
            Margin = new Thickness(0, 0, 0, 6)
        });
        var cacheRow = new Grid();
        cacheRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cacheRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cacheRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var txtCodexCache = new TextBox
        {
            Text = current.CustomCodexCacheRoot,
            Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 8, 0),
            FontSize = 12,
            Foreground = pal.Frozen(pal.InkPrimary),
            CaretBrush = pal.Frozen(pal.AccentBlue),
            Background = pal.Frozen(pal.ControlBg),
            BorderBrush = pal.Frozen(pal.CardBorder)
        };
        var btnBrowseCache = new Button
        {
            Content = en ? "Browse..." : "选择目录",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Margin = new Thickness(8, 0, 6, 0),
            Padding = new Thickness(10, 4, 10, 4)
        };
        var btnClearCache = new Button
        {
            Content = en ? "Clear" : "清空",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Padding = new Thickness(10, 4, 10, 4)
        };
        btnBrowseCache.Click += (_, _) =>
        {
            var picked = PickFolder(win, en ? "Select Custom Codex Cache Root" : "选择自定义 Codex 缓存根目录");
            if (!string.IsNullOrWhiteSpace(picked)) txtCodexCache.Text = picked;
        };
        btnClearCache.Click += (_, _) => txtCodexCache.Text = "";
        Grid.SetColumn(btnBrowseCache, 1);
        Grid.SetColumn(btnClearCache, 2);
        cacheRow.Children.Add(txtCodexCache);
        cacheRow.Children.Add(btnBrowseCache);
        cacheRow.Children.Add(btnClearCache);
        cacheStack.Children.Add(cacheRow);
        cacheCard.Child = cacheStack;
        Grid.SetRow(cacheCard, 0);
        tab2Grid.Children.Add(cacheCard);

        var wsList = CreateThemedListBox(pal);
        foreach (var p in current.ExtraWorkspaceRoots) wsList.Items.Add(p);
        var wsCard = BuildFolderListCard(
            en
                ? "Custom AI Workspace Roots (scan scope only; large dirs go to Recycle Bin and never bypass hard redlines)"
                : "自定义 AI 工作区目录（仅授予扫描范围，大目录均走回收站，绝不扩张绕过红线的删除权限）",
            wsList,
            pal,
            () =>
            {
                var picked = PickFolder(win, en ? "Add AI Workspace Root to Audit" : "添加要纳入体检的工作区根目录");
                if (string.IsNullOrWhiteSpace(picked)) return;
                if (!SafetyGuard.ValidateCustomRootPath(picked, out var err) || !SafetyGuard.TryNormalizePath(picked, out var norm))
                {
                    MessageBox.Show(win, err, en ? "Safety Guard" : "安全拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (wsList.Items.Cast<string>().Any(x => SafetyGuard.NormalizePath(x) == norm)) return;
                wsList.Items.Add(picked);
            });
        Grid.SetRow(wsCard, 2);
        tab2Grid.Children.Add(wsCard);

        var protList = CreateThemedListBox(pal);
        foreach (var p in current.ExtraProtectedSubtrees) protList.Items.Add(p);
        var protCard = BuildFolderListCard(
            en
                ? "Extra Hard-Protected Directories (permanently blocks deleting self, children, or any ancestor)"
                : "额外硬保护目录（永久禁止删除其自身、子目录与任何祖先目录）",
            protList,
            pal,
            () =>
            {
                var picked = PickFolder(win, en ? "Add Hard-Protected Directory" : "添加额外硬保护目录");
                if (string.IsNullOrWhiteSpace(picked)) return;
                if (!SafetyGuard.TryNormalizePath(picked, out var norm)) return;
                if (protList.Items.Cast<string>().Any(x => SafetyGuard.NormalizePath(x) == norm)) return;
                protList.Items.Add(picked);
            });
        Grid.SetRow(protCard, 4);
        tab2Grid.Children.Add(protCard);

        tabs.Items.Add(new TabItem { Header = en ? "Custom Workspaces & Redlines" : "自定义工作区与红区目录", Content = tab2Grid });
        root.Children.Add(tabs);

        btnExportCfg.Click += (_, _) =>
        {
            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Title = en ? "Export AI Cleaner Settings Backup" : "导出 AI 清理助手配置备份",
                Filter = "JSON Files (*.json)|*.json",
                FileName = $"aicleaner-settings-{DateTime.Now:yyyyMMdd}.json"
            };
            if (sfd.ShowDialog(win) == true)
            {
                try
                {
                    SettingsStore.ExportToFile(sfd.FileName);
                    MessageBox.Show(win,
                        en ? $"Settings backup exported to:\n{sfd.FileName}" : $"配置备份已导出至：\n{sfd.FileName}",
                        en ? "Export Complete" : "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(win, ex.Message, en ? "Export Failed" : "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        };

        btnImportCfg.Click += (_, _) =>
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = en ? "Import AI Cleaner Settings Backup" : "导入 AI 清理助手配置备份",
                Filter = "JSON Files (*.json)|*.json"
            };
            if (ofd.ShowDialog(win) != true) return;
            if (SettingsStore.TryImportFromFile(ofd.FileName, out var msg, commit: true))
            {
                changed = true;
                MessageBox.Show(win, msg, en ? "Import Successful" : "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
                win.Close();
            }
            else
            {
                MessageBox.Show(win, msg, en ? "Import Blocked" : "导入安全拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };

        btnSave.Click += (_, _) =>
        {
            string cacheRoot = txtCodexCache.Text.Trim();
            if (!string.IsNullOrEmpty(cacheRoot) && !SafetyGuard.ValidateCustomRootPath(cacheRoot, out var cacheErr))
            {
                MessageBox.Show(win,
                    en ? $"Custom Codex cache root validation failed:\n{cacheErr}" : $"自定义 Codex 缓存根目录校验未通过：\n{cacheErr}",
                    en ? "Safety Guard" : "安全拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var validatedWs = new List<string>();
            foreach (var rawWs in wsList.Items.Cast<string>())
            {
                if (!SafetyGuard.ValidateCustomRootPath(rawWs, out var wsErr))
                {
                    MessageBox.Show(win,
                        en ? $"Workspace root \"{rawWs}\" validation failed:\n{wsErr}" : $"工作区目录「{rawWs}」校验未通过：\n{wsErr}",
                        en ? "Safety Guard" : "安全拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                validatedWs.Add(rawWs);
            }

            int nextTempDays = (cmbTempDays.SelectedItem as ComboBoxItem)?.Tag as int? ?? current.TempMinAgeDays;
            int nextWsMB = (cmbWsMB.SelectedItem as ComboBoxItem)?.Tag as int? ?? current.WorkspaceMinSizeMB;
            int nextWsDays = (cmbWsDays.SelectedItem as ComboBoxItem)?.Tag as int? ?? current.WorkspaceMinAgeDays;
            bool nextTray = chkTray.IsChecked == true;
            int nextTrayGb = (cmbTrayGb.SelectedItem as ComboBoxItem)?.Tag as int? ?? current.LowSpaceAlertThresholdGB;
            var nextProt = protList.Items.Cast<string>().ToList();
            var nextWl = wlList.Items.Cast<string>().ToList();

            bool ok = SettingsStore.TryUpdateAndSave(fresh =>
            {
                fresh.TempMinAgeDays = nextTempDays;
                fresh.WorkspaceMinSizeMB = nextWsMB;
                fresh.WorkspaceMinAgeDays = nextWsDays;
                fresh.EnableTrayLowSpaceAlert = nextTray;
                fresh.LowSpaceAlertThresholdGB = nextTrayGb;
                fresh.CustomCodexCacheRoot = cacheRoot;
                fresh.ExtraWorkspaceRoots = validatedWs;
                fresh.ExtraProtectedSubtrees = nextProt;
                fresh.WhitelistedPaths = nextWl;
            }, out var saveErr);

            if (!ok)
            {
                MessageBox.Show(win,
                    saveErr ?? (en
                        ? "Cannot save while settings.json is corrupted. Import a backup or click 'Backup & Reset Corrupted Config' first."
                        : "当前 settings.json 处于损坏保护状态，无法直接覆盖保存。请先导入备份或点击「备份并重置损坏配置」。"),
                    en ? "Save Blocked" : "保存受保护拦截", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            changed = true;
            win.Close();
        };

        win.Content = root;
        win.ShowDialog();
        return changed;
    }

    /// <summary>Cross-Zone Overview Dashboard & Top-10 Space Heavyweights leaderboard (Dual-Theme, live-refreshes after whitelist edits).</summary>
    public static void ShowCrossZoneOverviewDialog(
        Window owner,
        Dictionary<ZoneId, ZoneScanReport> reports,
        Action<ZoneId> onJumpToZone,
        Func<ZoneId, Task>? onWhitelistChangedRefreshZone = null)
    {
        bool en = Loc.IsEnglish;
        var pal = ThemeManager.CurrentPalette;
        var win = new Window
        {
            Title = Loc.T("DashboardTitle"),
            Owner = owner,
            Width = 960,
            Height = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = pal.CreateDialogBackground(),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = pal.Frozen(pal.InkPrimary),
            ResizeMode = ResizeMode.CanResizeWithGrip
        };
        ThemeManager.AttachWindowChrome(win);

        var root = new DockPanel { Margin = new Thickness(18) };

        var headerBar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var titleBlock = new StackPanel();
        titleBlock.Children.Add(new TextBlock
        {
            Text = Loc.T("DashboardTitle"),
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = pal.Frozen(pal.InkPrimary)
        });
        var txtHeaderSub = new TextBlock
        {
            FontSize = 12,
            Foreground = pal.Frozen(pal.InkSecondary),
            Margin = new Thickness(0, 3, 0, 0)
        };
        titleBlock.Children.Add(txtHeaderSub);
        headerBar.Children.Add(titleBlock);
        DockPanel.SetDock(headerBar, Dock.Top);
        root.Children.Add(headerBar);

        var kpiGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        for (int i = 0; i < 4; i++)
        {
            if (i > 0) kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        (Border Card, TextBlock ValueBlock) MakeOverviewKpi(string label, string sub, Color borderCol, Color inkCol)
        {
            var b = new Border
            {
                Background = pal.Frozen(pal.CardBg),
                BorderBrush = pal.Frozen(borderCol),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(13, 10, 13, 10)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = pal.Frozen(inkCol) });
            var valTxt = new TextBlock { Text = "0 B", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = pal.Frozen(pal.InkPrimary), Margin = new Thickness(0, 4, 0, 2) };
            sp.Children.Add(valTxt);
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = pal.Frozen(pal.InkMuted) });
            b.Child = sp;
            return (b, valTxt);
        }

        var (c1, txtValSafe) = MakeOverviewKpi(en ? "Green · Safe Online" : "全区绿区 · 在线可清", en ? "Cleanable while running" : "应用运行中可立即释放",
            pal.IsDark ? Color.FromRgb(29, 92, 75) : Color.FromRgb(178, 228, 205), pal.IsDark ? Color.FromRgb(52, 211, 153) : Color.FromRgb(10, 122, 78));
        var (c2, txtValRec) = MakeOverviewKpi(en ? "Yellow · Recycle Bin" : "全区黄区 · 回收站候选", en ? "Reversible via Recycle Bin" : "移入回收站可随时还原",
            pal.IsDark ? Color.FromRgb(107, 78, 26) : Color.FromRgb(240, 219, 174), pal.IsDark ? Color.FromRgb(251, 191, 36) : Color.FromRgb(166, 94, 4));
        var (c3, txtValOff) = MakeOverviewKpi(en ? "Blue · Offline Caches" : "全区蓝区 · 离线缓存", en ? "Cleanable after app exit" : "退出对应应用后可安全清理",
            pal.IsDark ? Color.FromRgb(54, 66, 138) : Color.FromRgb(196, 209, 249), pal.IsDark ? Color.FromRgb(165, 180, 252) : Color.FromRgb(67, 56, 202));
        var (c4, txtValDiag) = MakeOverviewKpi(en ? "Read-Only Radar" : "全区只读诊断雷达", en ? "Diagnostic only (0 auto-delete)" : "仅盘点透视，不计入可释放量",
            pal.IsDark ? Color.FromRgb(26, 98, 96) : Color.FromRgb(153, 224, 220), pal.IsDark ? Color.FromRgb(94, 234, 212) : Color.FromRgb(15, 118, 110));
        Grid.SetColumn(c1, 0); Grid.SetColumn(c2, 2); Grid.SetColumn(c3, 4); Grid.SetColumn(c4, 6);
        kpiGrid.Children.Add(c1); kpiGrid.Children.Add(c2); kpiGrid.Children.Add(c3); kpiGrid.Children.Add(c4);
        DockPanel.SetDock(kpiGrid, Dock.Top);
        root.Children.Add(kpiGrid);

        var zoneWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(zoneWrap, Dock.Top);
        root.Children.Add(zoneWrap);

        var grid = CreateThemedDataGrid(pal, 36);
        grid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new System.Windows.Data.Binding("Rank"), Width = 38 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Zone" : "所属专区", Binding = new System.Windows.Data.Binding("ZoneShortName"), Width = 132 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Tier" : "分级", Binding = new System.Windows.Data.Binding("TierBadge"), Width = 118 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Item" : "Top 10 空间大户项目", Binding = new System.Windows.Data.Binding("Title"), Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Size" : "体积", Binding = new System.Windows.Data.Binding("SizeText"), Width = 92 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Mode" : "状态", Binding = new System.Windows.Data.Binding("CleanStatusLabel"), Width = 84 });

        void RefreshOverviewData()
        {
            long sumSafe = reports.Values.Sum(r => r.SafeOnlineBytes);
            long sumRec = reports.Values.Sum(r => r.RecycleCandidateBytes);
            long sumOff = reports.Values.Sum(r => r.OfflineCacheBytes);
            long sumDiag = reports.Values.Sum(r => r.DiagnosticBytes);
            int detectedCnt = ZoneCatalog.All.Count(z => reports.TryGetValue(z.Id, out var rep) ? rep.IsDetected : z.DetectInstalled());

            txtHeaderSub.Text = en
                ? $"Audited {reports.Count}/{ZoneCatalog.All.Count} zones ({detectedCnt} installed). Click any zone tile to switch or double-click Top 10 items to open Explorer."
                : $"已汇总 {reports.Count}/{ZoneCatalog.All.Count} 个生态专区（本机检测到 {detectedCnt} 个）；单击专区卡片直达对应区，双击 Top 10 大户打开目录。";
            txtValSafe.Text = CleanCandidate.FormatBytes(sumSafe);
            txtValRec.Text = CleanCandidate.FormatBytes(sumRec);
            txtValOff.Text = CleanCandidate.FormatBytes(sumOff);
            txtValDiag.Text = CleanCandidate.FormatBytes(sumDiag);

            zoneWrap.Children.Clear();
            foreach (var def in ZoneCatalog.All)
            {
                reports.TryGetValue(def.Id, out var rep);
                long cleanable = rep == null ? 0 : (rep.SafeOnlineBytes + rep.RecycleCandidateBytes + rep.CleanableOfflineCacheBytes);
                long diag = rep?.DiagnosticBytes ?? 0;

                var tile = new Border
                {
                    Width = 216,
                    Margin = new Thickness(0, 0, 8, 8),
                    Padding = new Thickness(11, 8, 11, 8),
                    CornerRadius = new CornerRadius(10),
                    Background = pal.Frozen(pal.CardBg),
                    BorderBrush = pal.Frozen(pal.CardBorder),
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = def.LocalizedShortName,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = pal.Frozen(pal.InkPrimary),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                string statLine = def.IsReadOnlyZone
                    ? (en ? $"Read-Only: {CleanCandidate.FormatBytes(diag)}" : $"只读盘点：{CleanCandidate.FormatBytes(diag)}")
                    : (en ? $"Clean: {CleanCandidate.FormatBytes(cleanable)} · Radar: {CleanCandidate.FormatBytes(diag)}"
                          : $"可清 {CleanCandidate.FormatBytes(cleanable)} · 雷达 {CleanCandidate.FormatBytes(diag)}");
                sp.Children.Add(new TextBlock
                {
                    Text = statLine,
                    FontSize = 11,
                    Foreground = pal.Frozen(pal.InkSecondary),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                tile.Child = sp;
                var targetZone = def.Id;
                tile.MouseLeftButtonUp += (_, _) =>
                {
                    onJumpToZone(targetZone);
                    win.Close();
                };
                zoneWrap.Children.Add(tile);
            }

            var seenTopPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var topItems = reports.Values
                .SelectMany(r => r.Candidates.Where(c => c.SizeBytes > 0).Select(c => (Report: r, Cand: c)))
                .OrderByDescending(x => x.Cand.SizeBytes)
                .Where(x =>
                {
                    string key = SafetyGuard.TryNormalizePath(x.Cand.Path, out var norm) ? norm : x.Cand.StableKey;
                    return seenTopPaths.Add(key);
                })
                .Take(10)
                .Select((x, idx) => new DashboardTopItem
                {
                    Rank = idx + 1,
                    Zone = x.Cand.Zone,
                    ZoneShortName = ZoneCatalog.Get(x.Cand.Zone).LocalizedShortName,
                    Title = x.Cand.Title,
                    Path = x.Cand.Path,
                    TierBadge = x.Cand.TierBadge,
                    SizeBytes = x.Cand.SizeBytes,
                    IsReadOnlyDiagnostic = x.Cand.IsReadOnlyDiagnostic,
                    CanCleanNow = x.Cand.CanSelect && !x.Cand.IsReadOnlyDiagnostic
                })
                .ToList();
            grid.ItemsSource = topItems;
        }

        RefreshOverviewData();

        grid.MouseDoubleClick += (_, _) =>
        {
            if (grid.SelectedItem is DashboardTopItem it)
            {
                try
                {
                    if (Directory.Exists(it.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{it.Path}\"") { UseShellExecute = true });
                    else if (File.Exists(it.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{it.Path}\"") { UseShellExecute = true });
                }
                catch { }
            }
        };

        var bottomBar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var btnJump = new Button { Content = en ? "Go to Zone" : "跳转所在专区", Style = (Style)Application.Current.FindResource("GlassBtn"), Margin = new Thickness(0, 0, 8, 0) };
        var btnRadar = new Button { Content = en ? "Open Space Radar (Treemap)" : "空间雷达 / Treemap", Style = (Style)Application.Current.FindResource("GlassBtn"), Margin = new Thickness(0, 0, 8, 0) };
        var btnPacks = new Button { Content = en ? "Open Packs Folder" : "打开社区诊断包目录", Style = (Style)Application.Current.FindResource("GlassBtn") };
        btnJump.Click += (_, _) =>
        {
            if (grid.SelectedItem is DashboardTopItem it) { onJumpToZone(it.Zone); win.Close(); }
        };
        btnRadar.Click += async (_, _) =>
        {
            if (grid.SelectedItem is DashboardTopItem it && (Directory.Exists(it.Path) || File.Exists(it.Path)))
            {
                if (SafetyGuard.HasReparsePointInChain(it.Path))
                {
                    MessageBox.Show(win,
                        en ? "This item is an NTFS junction/reparse point; Space Radar will not traverse junctions." : "该项目为 NTFS 目录联接/符号链接，空间雷达按安全规则禁止穿越枚举。",
                        en ? "Safety Guard" : "联接安全保护", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (ShowSpaceMapDialog(win, it.Path, it.Title, startInTreemap: true) && onWhitelistChangedRefreshZone != null)
                {
                    txtHeaderSub.Text = en ? "Whitelist updated — refreshing zone totals..." : "白名单已更新，正在同步刷新最新可清理数据...";
                    await onWhitelistChangedRefreshZone(it.Zone);
                    RefreshOverviewData();
                }
            }
        };
        btnPacks.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(DiagnosticPackLoader.UserPacksDir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DiagnosticPackLoader.UserPacksDir}\"") { UseShellExecute = true });
            }
            catch { }
        };
        leftBtns.Children.Add(btnJump);
        leftBtns.Children.Add(btnRadar);
        leftBtns.Children.Add(btnPacks);
        DockPanel.SetDock(leftBtns, Dock.Left);
        bottomBar.Children.Add(leftBtns);

        var btnClose = new Button
        {
            Content = en ? "Close" : "关闭",
            Style = (Style)Application.Current.FindResource("PrimaryGlassBtn"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Width = 90,
            IsCancel = true
        };
        btnClose.Click += (_, _) => win.Close();
        bottomBar.Children.Add(btnClose);
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        root.Children.Add(bottomBar);
        root.Children.Add(grid);

        win.Content = root;
        win.ShowDialog();
    }

    private static Border BuildFolderListCard(string headerText, ListBox listBox, ThemePalette pal, Action onAdd)
    {
        var card = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10)
        };
        var dock = new DockPanel();
        var top = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock
        {
            Text = headerText,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = pal.Frozen(pal.InkPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        bool en = Loc.IsEnglish;
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        var btnAdd = new Button
        {
            Content = en ? "+ Add Folder" : "+ 添加目录",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Padding = new Thickness(10, 3.5, 10, 3.5),
            Margin = new Thickness(8, 0, 6, 0)
        };
        var btnRem = new Button
        {
            Content = en ? "Remove" : "移除选中",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Padding = new Thickness(10, 3.5, 10, 3.5)
        };
        btnAdd.Click += (_, _) => onAdd();
        btnRem.Click += (_, _) => { if (listBox.SelectedItem != null) listBox.Items.Remove(listBox.SelectedItem); };
        btns.Children.Add(btnAdd);
        btns.Children.Add(btnRem);
        Grid.SetColumn(btns, 1);
        top.Children.Add(btns);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        dock.Children.Add(listBox);
        card.Child = dock;
        return card;
    }

    /// <summary>
    /// Interactive Read-Only Space Radar with Dual View (Squarified Treemap + Detail List) & Clickable Breadcrumbs.
    /// Zero redundant scanning when switching views or resizing; 100% read-only and skips NTFS junctions.
    /// </summary>
    public static bool ShowSpaceMapDialog(Window owner, string initialPath, string title, bool startInTreemap = true)
    {
        bool en = Loc.IsEnglish;
        var pal = ThemeManager.CurrentPalette;
        bool whitelistChanged = false;
        string currentPath = File.Exists(initialPath) ? (Path.GetDirectoryName(initialPath) ?? initialPath) : initialPath;
        var navStack = new Stack<string>();
        bool treemapMode = startInTreemap;
        SpaceMapEntry? activeSelected = null;

        var win = new Window
        {
            Title = en ? $"Space Radar · Treemap (Read-Only) · {title}" : $"空间雷达 · Treemap (只读) · {title}",
            Owner = owner,
            Width = 940,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = pal.CreateDialogBackground(),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = pal.Frozen(pal.InkPrimary),
            ResizeMode = ResizeMode.CanResizeWithGrip
        };
        ThemeManager.AttachWindowChrome(win);

        var root = new DockPanel { Margin = new Thickness(18) };

        // Top glass header: Breadcrumbs + View Mode Switcher + Back
        var header = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var hGrid = new Grid();
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hLeft = new StackPanel();
        var breadcrumbWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        var txtSummary = new TextBlock
        {
            Text = en
                ? "Inspecting directory breakdown in parallel (100% read-only, skipping NTFS junctions)..."
                : "正在并行透视空间分布（100% 只读，不穿越 NTFS 目录联接）...",
            FontSize = 11.5,
            Foreground = pal.Frozen(pal.InkSecondary),
            Margin = new Thickness(0, 4, 0, 0)
        };
        hLeft.Children.Add(breadcrumbWrap);
        hLeft.Children.Add(txtSummary);
        hGrid.Children.Add(hLeft);

        var rightHeaderBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var btnViewTreemap = new Button
        {
            Content = en ? "Treemap" : "空间地图",
            Style = (Style)Application.Current.FindResource(treemapMode ? "PrimaryGlassBtn" : "GlassBtn"),
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 0, 6, 0)
        };
        var btnViewList = new Button
        {
            Content = en ? "List View" : "列表视图",
            Style = (Style)Application.Current.FindResource(treemapMode ? "GlassBtn" : "PrimaryGlassBtn"),
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var btnBack = new Button
        {
            Content = en ? "← Back" : "← 返回上级",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Padding = new Thickness(11, 5, 11, 5),
            IsEnabled = false
        };
        rightHeaderBtns.Children.Add(btnViewTreemap);
        rightHeaderBtns.Children.Add(btnViewList);
        rightHeaderBtns.Children.Add(btnBack);
        Grid.SetColumn(rightHeaderBtns, 1);
        hGrid.Children.Add(rightHeaderBtns);
        header.Child = hGrid;
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Hover / Selection Detail Ribbon above bottom bar
        var hoverBar = new Border
        {
            Background = pal.Frozen(pal.ControlBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 6, 11, 6),
            Margin = new Thickness(0, 10, 0, 0)
        };
        var txtHoverDetail = new TextBlock
        {
            Text = en
                ? "Hover any block for full path & exact size · Click to select · Double-click any folder to drill down"
                : "悬停色块查看完整路径与体积占比 · 单击选中 · 双击目录直接向内下钻",
            FontSize = 11.8,
            Foreground = pal.Frozen(pal.InkSecondary),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        hoverBar.Child = txtHoverDetail;
        DockPanel.SetDock(hoverBar, Dock.Bottom);

        // Bottom actions
        var bottomBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var btnOpen = new Button
        {
            Content = en ? "Open Folder" : "定位文件夹",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var btnWl = new Button
        {
            Content = en ? "Add to Whitelist" : "加入保留白名单",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        leftBtns.Children.Add(btnOpen);
        leftBtns.Children.Add(btnWl);
        DockPanel.SetDock(leftBtns, Dock.Left);
        bottomBar.Children.Add(leftBtns);

        var btnClose = new Button
        {
            Content = en ? "Close" : "关闭",
            Style = (Style)Application.Current.FindResource("PrimaryGlassBtn"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Width = 90,
            IsCancel = true
        };
        btnClose.Click += (_, _) => win.Close();
        bottomBar.Children.Add(btnClose);
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        root.Children.Add(bottomBar);
        root.Children.Add(hoverBar);

        // Dual Content Host: TreemapControl + DataGrid sharing identical snapshot
        var viewHost = new Grid();
        var treemap = new TreemapControl
        {
            Visibility = treemapMode ? Visibility.Visible : Visibility.Collapsed
        };

        var grid = CreateThemedDataGrid(pal, 36);
        grid.Visibility = treemapMode ? Visibility.Collapsed : Visibility.Visible;

        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Type" : "类型", Binding = new System.Windows.Data.Binding("TypeBadge"), Width = 56 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Name (double-click folder to drill down)" : "名称（双击子目录可下钻）", Binding = new System.Windows.Data.Binding("Name"), Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) });

        var barCol = new DataGridTemplateColumn { Header = en ? "Share" : "体积占比", Width = 178 };
        var barTpl = new DataTemplate();
        var spFactory = new FrameworkElementFactory(typeof(StackPanel));
        spFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        spFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var trackFactory = new FrameworkElementFactory(typeof(Border));
        trackFactory.SetValue(FrameworkElement.WidthProperty, 112.0);
        trackFactory.SetValue(FrameworkElement.HeightProperty, 8.0);
        trackFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        trackFactory.SetValue(Border.BackgroundProperty, pal.Frozen(pal.TrackBg));
        trackFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        trackFactory.SetValue(UIElement.ClipToBoundsProperty, true);

        var fillFactory = new FrameworkElementFactory(typeof(Border));
        fillFactory.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding("BarWidth"));
        fillFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        fillFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        fillFactory.SetValue(Border.BackgroundProperty, new LinearGradientBrush(Color.FromRgb(56, 189, 248), Color.FromRgb(37, 99, 235), 0));
        trackFactory.AppendChild(fillFactory);
        spFactory.AppendChild(trackFactory);

        var pctFactory = new FrameworkElementFactory(typeof(TextBlock));
        pctFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("ShareText"));
        pctFactory.SetValue(TextBlock.FontSizeProperty, 11.5);
        pctFactory.SetValue(TextBlock.ForegroundProperty, pal.Frozen(pal.InkSecondary));
        spFactory.AppendChild(pctFactory);

        barTpl.VisualTree = spFactory;
        barCol.CellTemplate = barTpl;
        grid.Columns.Add(barCol);

        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Size" : "大小", Binding = new System.Windows.Data.Binding("SizeText"), Width = 92 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Files" : "文件数", Binding = new System.Windows.Data.Binding("FileCount"), Width = 72 });
        grid.Columns.Add(new DataGridTextColumn { Header = en ? "Protection" : "保护状态", Binding = new System.Windows.Data.Binding("ProtectionNote"), Width = new DataGridLength(1.0, DataGridLengthUnitType.Star) });

        viewHost.Children.Add(treemap);
        viewHost.Children.Add(grid);
        root.Children.Add(viewHost);

        void ApplyViewToggle(bool showTreemap)
        {
            treemapMode = showTreemap;
            treemap.Visibility = showTreemap ? Visibility.Visible : Visibility.Collapsed;
            grid.Visibility = showTreemap ? Visibility.Collapsed : Visibility.Visible;
            btnViewTreemap.Style = (Style)Application.Current.FindResource(showTreemap ? "PrimaryGlassBtn" : "GlassBtn");
            btnViewList.Style = (Style)Application.Current.FindResource(showTreemap ? "GlassBtn" : "PrimaryGlassBtn");
        }
        btnViewTreemap.Click += (_, _) => ApplyViewToggle(true);
        btnViewList.Click += (_, _) => ApplyViewToggle(false);

        long navSeq = 0;
        CancellationTokenSource? navCts = null;
        bool isClosed = false;

        win.Closed += (_, _) =>
        {
            isClosed = true;
            try { navCts?.Cancel(); navCts?.Dispose(); } catch { }
            navCts = null;
        };

        void UpdateHoverBanner(SpaceMapEntry? entry)
        {
            if (entry == null)
            {
                if (activeSelected != null)
                {
                    txtHoverDetail.Text = $"{activeSelected.TypeBadge} · {activeSelected.SizeText} ({activeSelected.ShareText}) · {activeSelected.FullPath}";
                    return;
                }
                txtHoverDetail.Text = en
                    ? "Hover any block for full path & exact size · Click to select · Double-click any folder to drill down"
                    : "悬停色块查看完整路径与体积占比 · 单击选中 · 双击目录直接向内下钻";
                return;
            }
            string prot = string.IsNullOrEmpty(entry.ProtectionNote) ? "" : $" · [{entry.ProtectionNote}]";
            string locText = string.IsNullOrEmpty(entry.FullPath) ? entry.Name : entry.FullPath;
            txtHoverDetail.Text = $"{entry.TypeBadge} · {entry.SizeText} ({entry.ShareText} · {entry.FileCount} files) · {locText}{prot}";
        }

        async Task LoadDirectoryAsync(string path)
        {
            if (isClosed) return;
            long mySeq = ++navSeq;
            try { navCts?.Cancel(); navCts?.Dispose(); } catch { }
            navCts = new CancellationTokenSource();
            var ct = navCts.Token;

            currentPath = path;
            activeSelected = null;
            RebuildBreadcrumbs(breadcrumbWrap, path, pal, async target =>
            {
                if (!target.Equals(currentPath, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
                {
                    navStack.Push(currentPath);
                    await LoadDirectoryAsync(target);
                }
            });
            txtSummary.Text = en ? "Calculating child sizes in parallel (skipping NTFS junctions)..." : "正在并行计算子项体积（跳过 NTFS 联接）...";
            btnBack.IsEnabled = navStack.Count > 0;
            grid.ItemsSource = null;
            treemap.SetData(Array.Empty<SpaceMapEntry>(), 0);

            try
            {
                var sw = Stopwatch.StartNew();
                var res = await Task.Run(() => SafetyGuard.InspectTopEntriesDetailed(path, 50, ct), ct);
                sw.Stop();
                if (isClosed || mySeq != navSeq) return;

                grid.ItemsSource = res.Entries;
                treemap.SetData(res.Entries, res.TotalBytes);

                if (res.Inaccessible)
                {
                    txtSummary.Foreground = pal.Frozen(pal.IsDark ? Color.FromRgb(253, 164, 175) : Color.FromRgb(180, 35, 60));
                    txtSummary.Text = res.ErrorMessage ?? (en ? "Directory cannot be accessed." : "目录无法访问或权限受限。");
                    txtHoverDetail.Text = txtSummary.Text;
                }
                else
                {
                    txtSummary.Foreground = pal.Frozen(pal.InkSecondary);
                    string warn = (res.AccessDeniedCount > 0 || res.IoErrorCount > 0)
                        ? (en
                            ? $" [Restricted: {res.AccessDeniedCount}, I/O errors: {res.IoErrorCount}]"
                            : $" [部分子目录受限: {res.AccessDeniedCount} / 读取错误: {res.IoErrorCount}]")
                        : "";
                    txtSummary.Text = en
                        ? $"Visible total {CleanCandidate.FormatBytes(res.TotalBytes)} · Top {res.Entries.Count} items · {sw.ElapsedMilliseconds} ms (100% read-only){warn}"
                        : $"当前目录可见总计 {CleanCandidate.FormatBytes(res.TotalBytes)} · 展示 Top {res.Entries.Count} 项 · 耗时 {sw.ElapsedMilliseconds} ms（100% 只读）{warn}";
                    UpdateHoverBanner(null);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!isClosed && mySeq == navSeq)
                {
                    txtSummary.Foreground = pal.Frozen(pal.IsDark ? Color.FromRgb(253, 164, 175) : Color.FromRgb(180, 35, 60));
                    txtSummary.Text = en ? $"Directory access restricted: {ex.Message}" : $"目录读取受限：{ex.Message}";
                }
            }
        }

        treemap.HoveredChanged += UpdateHoverBanner;
        treemap.SelectedChanged += entry =>
        {
            activeSelected = entry;
            if (entry != null)
            {
                grid.SelectedItem = entry;
            }
            else
            {
                // Clearing grid selection guarantees clicking synthetic "Other smaller items" NEVER acts on a previously selected folder!
                grid.SelectedItem = null;
            }
            UpdateHoverBanner(entry);
        };
        treemap.DrillDownRequested += async entry =>
        {
            try
            {
                navStack.Push(currentPath);
                await LoadDirectoryAsync(entry.FullPath);
            }
            catch { }
        };

        grid.SelectionChanged += (_, _) =>
        {
            if (grid.SelectedItem is SpaceMapEntry entry)
            {
                activeSelected = entry;
                treemap.SelectByPath(entry.FullPath);
                UpdateHoverBanner(entry);
            }
        };

        grid.MouseDoubleClick += async (_, e) =>
        {
            try
            {
                DependencyObject? dep = e.OriginalSource as DependencyObject;
                while (dep != null && dep is not DataGridRow)
                    dep = VisualTreeHelper.GetParent(dep);
                if (dep is DataGridRow row && row.Item is SpaceMapEntry entry && entry.IsDirectory && !entry.IsReparsePoint)
                {
                    navStack.Push(currentPath);
                    await LoadDirectoryAsync(entry.FullPath);
                }
            }
            catch { }
        };

        btnBack.Click += async (_, _) =>
        {
            try
            {
                if (navStack.Count > 0)
                    await LoadDirectoryAsync(navStack.Pop());
            }
            catch { }
        };

        btnOpen.Click += (_, _) =>
        {
            string target = activeSelected?.FullPath ?? (grid.SelectedItem as SpaceMapEntry)?.FullPath ?? currentPath;
            try
            {
                if (Directory.Exists(target))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
                else if (File.Exists(target))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
            }
            catch { }
        };

        btnWl.Click += (_, _) =>
        {
            var entry = activeSelected ?? grid.SelectedItem as SpaceMapEntry;
            if (entry == null || string.IsNullOrWhiteSpace(entry.FullPath))
            {
                MessageBox.Show(win,
                    en ? "Select a folder or file first to add it to the whitelist." : "请先单击选中要加入白名单的目录或文件。",
                    en ? "Hint" : "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (SettingsStore.AddWhitelist(entry.FullPath))
            {
                whitelistChanged = true;
                entry.IsProtected = true;
                grid.Items.Refresh();
                treemap.InvalidateVisual();
                txtSummary.Text = en ? $"Added \"{entry.Name}\" to the permanent whitelist!" : $"已将「{entry.Name}」加入永久保留白名单！";
            }
            else
            {
                txtSummary.Text = en ? $"\"{entry.Name}\" is already whitelisted." : $"「{entry.Name}」已在白名单中。";
            }
        };

        win.Content = root;
        win.Loaded += async (_, _) => await LoadDirectoryAsync(currentPath);
        win.ShowDialog();
        return whitelistChanged;
    }

    private static void RebuildBreadcrumbs(WrapPanel host, string fullPath, ThemePalette pal, Func<string, Task> onNavigate)
    {
        host.Children.Clear();
        if (string.IsNullOrWhiteSpace(fullPath)) return;

        var segments = new List<(string Label, string TargetPath)>();
        string trimmed = fullPath.TrimEnd('\\', '/');
        var parts = trimmed.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        string accum = "";
        for (int i = 0; i < parts.Length; i++)
        {
            if (i == 0 && parts[i].EndsWith(':'))
                accum = parts[i] + "\\";
            else
                accum = Path.Combine(accum, parts[i]);
            segments.Add((parts[i], accum));
        }

        // Keep tail clean if very deep
        int startIdx = Math.Max(0, segments.Count - 6);
        if (startIdx > 0)
        {
            host.Children.Add(new TextBlock
            {
                Text = "… › ",
                FontSize = 12,
                Foreground = pal.Frozen(pal.InkMuted),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        for (int i = startIdx; i < segments.Count; i++)
        {
            var seg = segments[i];
            bool isLast = i == segments.Count - 1;
            var btn = new TextBlock
            {
                Text = seg.Label,
                FontSize = 12.5,
                FontWeight = isLast ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = pal.Frozen(isLast ? pal.InkPrimary : pal.AccentBlue),
                Cursor = isLast ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!isLast)
            {
                string target = seg.TargetPath;
                btn.MouseLeftButtonUp += async (_, _) => await onNavigate(target);
            }
            host.Children.Add(btn);
            if (!isLast)
            {
                host.Children.Add(new TextBlock
                {
                    Text = " › ",
                    FontSize = 12,
                    Foreground = pal.Frozen(pal.InkMuted),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
        }
    }

    private static ComboBox MakeChoiceBox(int[] options, int selectedValue, string suffix)
    {
        var cmb = new ComboBox { Height = 30, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center };
        var merged = options.ToList();
        if (!merged.Contains(selectedValue))
        {
            merged.Add(selectedValue);
            merged.Sort();
        }
        int selIdx = 0;
        for (int i = 0; i < merged.Count; i++)
        {
            bool isCustom = !options.Contains(merged[i]);
            cmb.Items.Add(new ComboBoxItem
            {
                Content = isCustom
                    ? (Loc.IsEnglish ? $"{merged[i]}{suffix} (Custom)" : $"{merged[i]}{suffix}（自定义）")
                    : merged[i] + suffix,
                Tag = merged[i]
            });
            if (merged[i] == selectedValue) selIdx = i;
        }
        cmb.SelectedIndex = selIdx;
        return cmb;
    }

    /// <summary>
    /// Full, scrollable, zero-truncation bilingual confirmation dialog for both single-zone and cross-zone cleanups.
    /// Explicitly highlights any checked items currently hidden by active filters/search before execution!
    /// </summary>
    public static bool ShowCleanConfirmDialog(
        Window owner,
        string dialogTitle,
        string introText,
        string safetyPromise,
        IReadOnlyList<(string ZoneName, CleanCandidate Item, bool IsHiddenByFilter)> entries,
        int hiddenCount)
    {
        bool en = Loc.IsEnglish;
        var pal = ThemeManager.CurrentPalette;
        bool confirmed = false;

        var win = new Window
        {
            Title = dialogTitle,
            Owner = owner,
            Width = 800,
            Height = 560,
            MinWidth = 640,
            MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = pal.CreateDialogBackground(),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = pal.Frozen(pal.InkPrimary),
            ResizeMode = ResizeMode.CanResizeWithGrip
        };
        ThemeManager.AttachWindowChrome(win);

        var root = new DockPanel { Margin = new Thickness(18) };

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock
        {
            Text = dialogTitle,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = pal.Frozen(pal.InkPrimary)
        });
        header.Children.Add(new TextBlock
        {
            Text = introText,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = pal.Frozen(pal.InkSecondary),
            Margin = new Thickness(0, 4, 0, 0)
        });

        if (hiddenCount > 0)
        {
            var warnBorder = new Border
            {
                Background = pal.Frozen(pal.IsDark ? Color.FromRgb(74, 34, 24) : Color.FromRgb(255, 243, 224)),
                BorderBrush = pal.Frozen(pal.IsDark ? Color.FromRgb(234, 88, 12) : Color.FromRgb(245, 158, 11)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 8, 0, 0)
            };
            warnBorder.Child = new TextBlock
            {
                Text = en
                    ? $"Warning: {hiddenCount} selected item(s) are currently hidden by your active filter/search. All {entries.Count} items are listed in full below — review carefully before confirming."
                    : $"注意：其中 {hiddenCount} 项当前处于筛选/搜索隐藏状态，下方已无截断列出全部 {entries.Count} 项清单，请逐一核对后再确认。",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = pal.Frozen(pal.IsDark ? Color.FromRgb(253, 186, 116) : Color.FromRgb(180, 83, 9))
            };
            header.Children.Add(warnBorder);
        }

        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var promiseBorder = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 10)
        };
        promiseBorder.Child = new TextBlock
        {
            Text = safetyPromise,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = pal.Frozen(pal.InkSecondary)
        };
        footer.Children.Add(promiseBorder);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnCancel = new Button
        {
            Content = en ? "Cancel" : "取消",
            Style = (Style)Application.Current.FindResource("GlassBtn"),
            MinWidth = 96,
            Margin = new Thickness(0, 0, 10, 0),
            IsCancel = true
        };
        btnCancel.Click += (_, _) => win.Close();

        var btnConfirm = new Button
        {
            Content = en ? $"Confirm Cleanup ({entries.Count})" : $"确认执行清理（共 {entries.Count} 项）",
            Style = (Style)Application.Current.FindResource("PrimaryGlassBtn"),
            MinWidth = 156
        };
        btnConfirm.Click += (_, _) =>
        {
            confirmed = true;
            win.Close();
        };
        btnRow.Children.Add(btnCancel);
        btnRow.Children.Add(btnConfirm);
        footer.Children.Add(btnRow);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // Scrollable full item list — ZERO truncation!
        var listBorder = new Border
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6)
        };
        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var itemsStack = new StackPanel();
        for (int i = 0; i < entries.Count; i++)
        {
            var (zName, it, hidden) = entries[i];
            var rowCard = new Border
            {
                Background = pal.Frozen(hidden
                    ? (pal.IsDark ? Color.FromRgb(64, 38, 22) : Color.FromRgb(255, 248, 232))
                    : (i % 2 == 0
                        ? (pal.IsDark ? Color.FromRgb(22, 34, 58) : Color.FromRgb(245, 249, 255))
                        : pal.CardBg)),
                BorderBrush = pal.Frozen(pal.CardBorder),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var sp = new StackPanel();
            var topLine = new DockPanel();
            var sizeTxt = new TextBlock
            {
                Text = it.SizeText,
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = pal.Frozen(pal.InkPrimary),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(sizeTxt, Dock.Right);
            topLine.Children.Add(sizeTxt);

            string hiddenTag = hidden ? (en ? " [Hidden by Filter]" : " [当前筛选隐藏]") : "";
            string titleLine = $"{i + 1}. [{zName}] [{it.TierBadge}] {it.Title}{hiddenTag}";
            topLine.Children.Add(new TextBlock
            {
                Text = titleLine,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = pal.Frozen(pal.InkPrimary)
            });
            sp.Children.Add(topLine);

            sp.Children.Add(new TextBlock
            {
                Text = it.Path,
                FontSize = 11,
                FontFamily = new FontFamily("Consolas"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = pal.Frozen(pal.InkMuted),
                Margin = new Thickness(0, 2, 0, 2)
            });

            string modeHint = it.ActionType is CleanActionType.RecycleDirectoryOrFile or CleanActionType.RecycleExpiredChildren or CleanActionType.RecycleBatchDirectories
                ? (en ? "Action: Move to Windows Recycle Bin (reversible; space freed after emptying Recycle Bin)" : "方式：移入 Windows 回收站（可撤销；清空回收站后释放磁盘空间）")
                : (en ? "Action: Permanently delete expired unlocked cache files (auto-rebuilt by apps)" : "方式：直接永久删除超期未占用缓存文件（应用自动重建）");
            sp.Children.Add(new TextBlock
            {
                Text = modeHint,
                FontSize = 11,
                Foreground = pal.Frozen(pal.InkSecondary)
            });

            rowCard.Child = sp;
            itemsStack.Children.Add(rowCard);
        }
        sv.Content = itemsStack;
        listBorder.Child = sv;
        root.Children.Add(listBorder);

        win.Content = root;
        win.ShowDialog();
        return confirmed;
    }

    private static StackPanel MakeLabeledField(string label, UIElement ctrl, int col, ThemePalette pal)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = pal.Frozen(pal.InkSecondary),
            Margin = new Thickness(0, 0, 0, 5)
        });
        sp.Children.Add(ctrl);
        Grid.SetColumn(sp, col);
        return sp;
    }
}
