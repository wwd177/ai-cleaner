using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AICleaner;

public sealed class PaletteCommandItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Category { get; init; }
    public string Shortcut { get; init; } = "";
    public string SearchKeywords { get; init; } = "";
    public Func<bool>? CanExecute { get; init; }
    public required Action Execute { get; init; }

    public bool IsAvailable => CanExecute == null || CanExecute();
    public double RowOpacity => IsAvailable ? 1.0 : 0.45;
}

/// <summary>
/// Raycast / VS Code inspired Ctrl+K Frosted Glass Command Palette.
/// Shares cleaning-in-progress guards and single-invocation protection to prevent double-execution on rapid Enter.
/// </summary>
public static class CommandPaletteDialog
{
    public static void Show(Window owner, IReadOnlyList<PaletteCommandItem> commands)
    {
        bool en = Loc.IsEnglish;
        var pal = ThemeManager.CurrentPalette;
        bool executedOnce = false;

        var win = new Window
        {
            Title = en ? "Command Palette (Ctrl+K)" : "快捷命令面板 (Ctrl+K)",
            Owner = owner,
            Width = 620,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = pal.CreateDialogBackground(),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Foreground = pal.Frozen(pal.InkPrimary),
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        ThemeManager.AttachWindowChrome(win);

        var root = new DockPanel { Margin = new Thickness(16) };

        // Top search bar
        var searchBorder = new Border
        {
            Background = pal.Frozen(pal.CardBgStrong),
            BorderBrush = pal.Frozen(pal.BorderStrong),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var txtSearch = new TextBox
        {
            FontSize = 14,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = pal.Frozen(pal.InkPrimary),
            CaretBrush = pal.Frozen(pal.AccentBlue),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var txtPlaceholder = new TextBlock
        {
            Text = en
                ? "Type a zone, action, theme, radar, or update check..."
                : "输入专区名、清理动作、切换深浅主题、空间雷达或检查更新...",
            FontSize = 13.5,
            Foreground = pal.Frozen(pal.InkMuted),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Margin = new Thickness(2, 0, 0, 0)
        };
        var kbdHint = new Border
        {
            Background = pal.Frozen(pal.ControlBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "ESC",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = pal.Frozen(pal.InkMuted)
            }
        };
        Grid.SetColumn(kbdHint, 1);
        searchGrid.Children.Add(txtSearch);
        searchGrid.Children.Add(txtPlaceholder);
        searchGrid.Children.Add(kbdHint);
        searchBorder.Child = searchGrid;
        DockPanel.SetDock(searchBorder, Dock.Top);
        root.Children.Add(searchBorder);

        // Footer hint bar
        var footer = new TextBlock
        {
            Text = en
                ? "↑/↓ Navigate  ·  Enter Run  ·  Esc Close"
                : "↑/↓ 方向键选择  ·  Enter 立即执行  ·  Esc 关闭",
            FontSize = 11.5,
            Foreground = pal.Frozen(pal.InkMuted),
            Margin = new Thickness(4, 9, 4, 0)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // Command list
        var listBox = new ListBox
        {
            Background = pal.Frozen(pal.CardBg),
            BorderBrush = pal.Frozen(pal.CardBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);

        // Custom item template for crisp title + subtitle + category + shortcut badge
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        itemStyle.Setters.Add(new Setter(Control.MarginProperty, new Thickness(2, 2, 2, 2)));
        itemStyle.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        var tpl = new ControlTemplate(typeof(ListBoxItem));
        var bdFactory = new FrameworkElementFactory(typeof(Border));
        bdFactory.Name = "ItemBd";
        bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bdFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        bdFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        bdFactory.AppendChild(cpFactory);
        tpl.VisualTree = bdFactory;
        var selTrig = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selTrig.Setters.Add(new Setter(Border.BackgroundProperty, pal.Frozen(pal.GridSelectedBg), "ItemBd"));
        tpl.Triggers.Add(selTrig);
        var hovTrig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hovTrig.Setters.Add(new Setter(Border.BackgroundProperty, pal.Frozen(pal.ControlBg), "ItemBd"));
        tpl.Triggers.Add(hovTrig);
        itemStyle.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        listBox.ItemContainerStyle = itemStyle;

        void RefreshList(string query)
        {
            string kw = (query ?? "").Trim();
            var tokens = kw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var filtered = commands.Where(c =>
            {
                if (tokens.Length == 0) return true;
                string hay = $"{c.Title} {c.Subtitle} {c.Category} {c.Shortcut} {c.SearchKeywords}";
                return tokens.All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase));
            }).ToList();

            listBox.Items.Clear();
            foreach (var cmd in filtered)
            {
                var row = new Grid { Opacity = cmd.RowOpacity };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel();
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
                titleRow.Children.Add(new Border
                {
                    Background = pal.Frozen(pal.ControlBg),
                    BorderBrush = pal.Frozen(pal.CardBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = cmd.Category,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = pal.Frozen(pal.AccentBlue)
                    }
                });
                titleRow.Children.Add(new TextBlock
                {
                    Text = cmd.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = pal.Frozen(pal.InkPrimary),
                    VerticalAlignment = VerticalAlignment.Center
                });
                left.Children.Add(titleRow);
                left.Children.Add(new TextBlock
                {
                    Text = cmd.Subtitle,
                    FontSize = 11.2,
                    Foreground = pal.Frozen(pal.InkSecondary),
                    Margin = new Thickness(0, 2.5, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                row.Children.Add(left);

                if (!string.IsNullOrWhiteSpace(cmd.Shortcut))
                {
                    var badge = new Border
                    {
                        Background = pal.Frozen(pal.ControlBg),
                        BorderBrush = pal.Frozen(pal.CardBorder),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(7, 2, 7, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 0, 0),
                        Child = new TextBlock
                        {
                            Text = cmd.Shortcut,
                            FontSize = 11,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = pal.Frozen(pal.InkMuted)
                        }
                    };
                    Grid.SetColumn(badge, 1);
                    row.Children.Add(badge);
                }

                row.Tag = cmd;
                listBox.Items.Add(row);
            }

            if (listBox.Items.Count > 0)
                listBox.SelectedIndex = 0;
        }

        void ExecuteSelected()
        {
            if (executedOnce) return;
            if (listBox.SelectedItem is not FrameworkElement fe || fe.Tag is not PaletteCommandItem cmd) return;
            if (!cmd.IsAvailable) return;
            executedOnce = true;
            win.Close();
            cmd.Execute();
        }

        txtSearch.TextChanged += (_, _) =>
        {
            txtPlaceholder.Visibility = string.IsNullOrEmpty(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            RefreshList(txtSearch.Text);
        };

        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                win.Close();
            }
            else if (e.Key == Key.Down && listBox.Items.Count > 0)
            {
                e.Handled = true;
                listBox.SelectedIndex = Math.Min(listBox.Items.Count - 1, listBox.SelectedIndex + 1);
                listBox.ScrollIntoView(listBox.SelectedItem);
            }
            else if (e.Key == Key.Up && listBox.Items.Count > 0)
            {
                e.Handled = true;
                listBox.SelectedIndex = Math.Max(0, listBox.SelectedIndex - 1);
                listBox.ScrollIntoView(listBox.SelectedItem);
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ExecuteSelected();
            }
        };

        listBox.MouseDoubleClick += (_, e) =>
        {
            if (IsClickInsideListBoxItem(e.OriginalSource as DependencyObject))
                ExecuteSelected();
        };
        listBox.MouseLeftButtonUp += (_, e) =>
        {
            if (IsClickInsideListBoxItem(e.OriginalSource as DependencyObject))
                ExecuteSelected();
        };

        root.Children.Add(listBox);
        win.Content = root;
        win.Loaded += (_, _) =>
        {
            RefreshList("");
            txtSearch.Focus();
        };
        win.ShowDialog();
    }

    private static bool IsClickInsideListBoxItem(DependencyObject? source)
    {
        var cur = source;
        while (cur != null)
        {
            if (cur is ListBoxItem) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }
}
