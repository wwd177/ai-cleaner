using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AICleaner;

public sealed class TreemapTile
{
    public required SpaceMapEntry Entry { get; init; }
    public Rect Bounds { get; init; }
    public bool IsSyntheticOther { get; init; }
}

/// <summary>
/// Zero-dependency, single-pass DrawingContext Squarified Treemap control (Bruls-Huizing-van Wijk algorithm).
/// Shares exact DIP layout rectangles across rendering, hover hit-testing, click selection, and double-click drill-down.
/// </summary>
public sealed class TreemapControl : FrameworkElement
{
    private IReadOnlyList<SpaceMapEntry> _entries = Array.Empty<SpaceMapEntry>();
    private long _totalBytes;
    private List<TreemapTile> _tiles = new();
    private TreemapTile? _hovered;
    private TreemapTile? _selected;

    public event Action<SpaceMapEntry?>? HoveredChanged;
    public event Action<SpaceMapEntry?>? SelectedChanged;
    public event Action<SpaceMapEntry>? DrillDownRequested;

    public SpaceMapEntry? SelectedEntry => _selected?.IsSyntheticOther == false ? _selected.Entry : null;

    public TreemapControl()
    {
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        Focusable = true;
        SnapsToDevicePixels = true;
    }

    public void SetData(IReadOnlyList<SpaceMapEntry> entries, long totalBytes)
    {
        _entries = entries ?? Array.Empty<SpaceMapEntry>();
        _totalBytes = Math.Max(0, totalBytes);
        _hovered = null;
        _selected = null;
        RebuildLayout();
        InvalidateVisual();
    }

    public void SelectByPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            _selected = null;
        }
        else
        {
            _selected = _tiles.FirstOrDefault(t =>
                !t.IsSyntheticOther && t.Entry.FullPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
        }
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RebuildLayout();
        InvalidateVisual();
    }

    private void RebuildLayout()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4 || _entries.Count == 0)
        {
            _tiles = new List<TreemapTile>();
            return;
        }

        var items = _entries.Where(e => e.SizeBytes > 0).OrderByDescending(e => e.SizeBytes).ToList();
        if (items.Count == 0)
        {
            _tiles = new List<TreemapTile>();
            return;
        }

        long shownSum = items.Sum(x => x.SizeBytes);
        long remainder = Math.Max(0, _totalBytes - shownSum);
        var syntheticItems = new List<(SpaceMapEntry Entry, bool IsOther)>(items.Count + 1);
        foreach (var it in items) syntheticItems.Add((it, false));

        // Aggregate truncated tail entries into a single "Other" block so areas faithfully represent directory total
        if (remainder > 0 && _totalBytes > 0 && (double)remainder / _totalBytes >= 0.005)
        {
            syntheticItems.Add((new SpaceMapEntry
            {
                Name = Loc.IsEnglish ? "Other smaller items" : "其他较小项目",
                FullPath = "",
                IsDirectory = false,
                SizeBytes = remainder,
                FileCount = 0,
                ShareRatio = (double)remainder / _totalBytes
            }, true));
        }

        var rects = ComputeSquarifiedRects(
            syntheticItems.Select(x => (double)x.Entry.SizeBytes).ToArray(),
            new Rect(0, 0, w, h));

        var tiles = new List<TreemapTile>(rects.Length);
        for (int i = 0; i < rects.Length && i < syntheticItems.Count; i++)
        {
            if (rects[i].Width <= 0.5 || rects[i].Height <= 0.5) continue;
            tiles.Add(new TreemapTile
            {
                Entry = syntheticItems[i].Entry,
                Bounds = rects[i],
                IsSyntheticOther = syntheticItems[i].IsOther
            });
        }
        _tiles = tiles;
    }

    /// <summary>
    /// Pure deterministic Squarified Treemap layout in WPF DIP space (area-preserving, zero division guarded, testable).
    /// Expects positive or non-negative weights; non-positive items receive Rect.Empty.
    /// </summary>
    public static Rect[] ComputeSquarifiedRects(double[] weights, Rect container)
    {
        int n = weights.Length;
        var result = new Rect[n];
        Array.Fill(result, Rect.Empty);
        if (n == 0 || container.Width <= 0 || container.Height <= 0)
            return result;

        var valid = new List<(int Index, double Weight)>(n);
        double totalWeight = 0;
        for (int i = 0; i < n; i++)
        {
            double w = weights[i];
            if (double.IsFinite(w) && w > 0)
            {
                valid.Add((i, w));
                totalWeight += w;
            }
        }
        if (valid.Count == 0 || totalWeight <= 0)
            return result;

        // Sort descending by weight while preserving original indices
        valid.Sort((a, b) => b.Weight.CompareTo(a.Weight));

        double totalArea = container.Width * container.Height;
        double scale = totalArea / totalWeight;
        var scaled = valid.Select(v => (v.Index, Area: v.Weight * scale)).ToList();

        Rect rem = container;
        int cursor = 0;
        while (cursor < scaled.Count && rem.Width > 0.01 && rem.Height > 0.01)
        {
            bool horizontalStrip = rem.Height <= rem.Width; // strip spans shorter edge vertically when width >= height
            double shortSide = Math.Min(rem.Width, rem.Height);
            if (shortSide <= 0.01) break;

            var row = new List<(int Index, double Area)> { scaled[cursor] };
            double rowArea = scaled[cursor].Area;
            double bestWorst = WorstRatio(row, rowArea, shortSide);
            cursor++;

            while (cursor < scaled.Count)
            {
                var next = scaled[cursor];
                double candidateArea = rowArea + next.Area;
                row.Add(next);
                double candidateWorst = WorstRatio(row, candidateArea, shortSide);
                if (candidateWorst <= bestWorst)
                {
                    rowArea = candidateArea;
                    bestWorst = candidateWorst;
                    cursor++;
                }
                else
                {
                    row.RemoveAt(row.Count - 1);
                    break;
                }
            }

            double stripThickness = rowArea / shortSide;
            if (horizontalStrip)
            {
                // Place a vertical column of width = stripThickness along left edge of rem
                double colW = Math.Min(stripThickness, rem.Width);
                double y = rem.Y;
                for (int i = 0; i < row.Count; i++)
                {
                    double h = (i == row.Count - 1)
                        ? Math.Max(0, rem.Bottom - y)
                        : (colW > 0 ? Math.Min(row[i].Area / colW, Math.Max(0, rem.Bottom - y)) : 0);
                    result[row[i].Index] = new Rect(rem.X, y, colW, h);
                    y += h;
                }
                rem = new Rect(rem.X + colW, rem.Y, Math.Max(0, rem.Width - colW), rem.Height);
            }
            else
            {
                // Place a horizontal row of height = stripThickness along top edge of rem
                double rowH = Math.Min(stripThickness, rem.Height);
                double x = rem.X;
                for (int i = 0; i < row.Count; i++)
                {
                    double w = (i == row.Count - 1)
                        ? Math.Max(0, rem.Right - x)
                        : (rowH > 0 ? Math.Min(row[i].Area / rowH, Math.Max(0, rem.Right - x)) : 0);
                    result[row[i].Index] = new Rect(x, rem.Y, w, rowH);
                    x += w;
                }
                rem = new Rect(rem.X, rem.Y + rowH, rem.Width, Math.Max(0, rem.Height - rowH));
            }
        }

        return result;
    }

    private static double WorstRatio(List<(int Index, double Area)> row, double rowArea, double shortSide)
    {
        if (row.Count == 0 || rowArea <= 0 || shortSide <= 0) return double.MaxValue;
        double s2 = shortSide * shortSide;
        double sum2 = rowArea * rowArea;
        double maxA = row[0].Area;
        double minA = row[^1].Area;
        if (minA <= 0) return double.MaxValue;
        return Math.Max((s2 * maxA) / sum2, sum2 / (s2 * minA));
    }

    private TreemapTile? HitTestTile(Point pt)
    {
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (_tiles[i].Bounds.Contains(pt))
                return _tiles[i];
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTestTile(e.GetPosition(this));
        if (!ReferenceEquals(hit, _hovered))
        {
            _hovered = hit;
            InvalidateVisual();
            HoveredChanged?.Invoke(hit?.Entry);
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered != null)
        {
            _hovered = null;
            InvalidateVisual();
            HoveredChanged?.Invoke(null);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var hit = HitTestTile(e.GetPosition(this));
        if (hit == null) return;

        if (e.ClickCount == 2)
        {
            if (!hit.IsSyntheticOther && hit.Entry.IsDirectory && !hit.Entry.IsReparsePoint)
            {
                e.Handled = true;
                DrillDownRequested?.Invoke(hit.Entry);
            }
            return;
        }

        _selected = hit;
        InvalidateVisual();
        SelectedChanged?.Invoke(hit.IsSyntheticOther ? null : hit.Entry);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        bool dark = ThemeManager.IsDark;
        var pal = ThemeManager.CurrentPalette;
        var outerRect = new Rect(0, 0, ActualWidth, ActualHeight);

        dc.DrawRoundedRectangle(pal.Frozen(pal.CardBg), new Pen(pal.Frozen(pal.CardBorder), 1), outerRect, 10, 10);

        if (_tiles.Count == 0)
        {
            var emptyText = new FormattedText(
                Loc.IsEnglish ? "No visible space data in this folder." : "当前目录暂无可展示的体积数据。",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
                13,
                pal.Frozen(pal.InkMuted),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(emptyText, new Point(
                Math.Max(12, (ActualWidth - emptyText.Width) / 2),
                Math.Max(12, (ActualHeight - emptyText.Height) / 2)));
            return;
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var titleFace = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var subFace = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        var dirPaletteLight = new[]
        {
            (Color.FromRgb(219, 238, 255), Color.FromRgb(186, 220, 255), Color.FromRgb(116, 173, 245), Color.FromRgb(13, 47, 99)),
            (Color.FromRgb(218, 244, 244), Color.FromRgb(182, 232, 232), Color.FromRgb(94, 194, 194), Color.FromRgb(15, 76, 82)),
            (Color.FromRgb(233, 232, 255), Color.FromRgb(208, 206, 255), Color.FromRgb(145, 140, 242), Color.FromRgb(52, 42, 130)),
            (Color.FromRgb(220, 247, 232), Color.FromRgb(185, 236, 210), Color.FromRgb(93, 196, 146), Color.FromRgb(12, 87, 57))
        };
        var dirPaletteDark = new[]
        {
            (Color.FromRgb(29, 64, 118), Color.FromRgb(21, 46, 89), Color.FromRgb(74, 134, 224), Color.FromRgb(232, 244, 255)),
            (Color.FromRgb(19, 77, 88), Color.FromRgb(14, 57, 67), Color.FromRgb(56, 178, 196), Color.FromRgb(224, 250, 252)),
            (Color.FromRgb(53, 46, 112), Color.FromRgb(38, 33, 84), Color.FromRgb(129, 140, 248), Color.FromRgb(238, 240, 255)),
            (Color.FromRgb(19, 78, 60), Color.FromRgb(14, 58, 45), Color.FromRgb(52, 199, 144), Color.FromRgb(224, 252, 240))
        };

        for (int i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            var r = tile.Bounds;
            double pad = r.Width > 8 && r.Height > 8 ? 2.0 : 0.6;
            var drawRect = new Rect(r.X + pad, r.Y + pad, Math.Max(0.5, r.Width - pad * 2), Math.Max(0.5, r.Height - pad * 2));
            if (drawRect.Width <= 0.5 || drawRect.Height <= 0.5) continue;

            (Color Top, Color Bottom, Color Border, Color Ink) colors;
            if (tile.IsSyntheticOther)
            {
                colors = dark
                    ? (Color.FromRgb(42, 54, 78), Color.FromRgb(31, 41, 61), Color.FromRgb(85, 105, 138), Color.FromRgb(203, 216, 236))
                    : (Color.FromRgb(235, 241, 249), Color.FromRgb(218, 229, 242), Color.FromRgb(166, 186, 212), Color.FromRgb(64, 84, 112));
            }
            else if (tile.Entry.IsProtected)
            {
                colors = dark
                    ? (Color.FromRgb(94, 34, 52), Color.FromRgb(68, 23, 37), Color.FromRgb(225, 86, 116), Color.FromRgb(255, 228, 235))
                    : (Color.FromRgb(255, 230, 235), Color.FromRgb(252, 206, 216), Color.FromRgb(232, 130, 152), Color.FromRgb(148, 24, 50));
            }
            else if (tile.Entry.IsReparsePoint)
            {
                colors = dark
                    ? (Color.FromRgb(96, 68, 24), Color.FromRgb(71, 49, 17), Color.FromRgb(234, 179, 8), Color.FromRgb(254, 243, 199))
                    : (Color.FromRgb(255, 243, 212), Color.FromRgb(250, 227, 172), Color.FromRgb(224, 168, 56), Color.FromRgb(133, 77, 14));
            }
            else if (!tile.Entry.IsDirectory)
            {
                colors = dark
                    ? (Color.FromRgb(30, 56, 86), Color.FromRgb(22, 42, 68), Color.FromRgb(70, 128, 188), Color.FromRgb(219, 236, 255))
                    : (Color.FromRgb(237, 245, 255), Color.FromRgb(219, 234, 252), Color.FromRgb(152, 188, 232), Color.FromRgb(30, 58, 95));
            }
            else
            {
                var arr = dark ? dirPaletteDark : dirPaletteLight;
                colors = arr[i % arr.Length];
            }

            bool isHov = ReferenceEquals(tile, _hovered);
            bool isSel = ReferenceEquals(tile, _selected);

            var fill = new LinearGradientBrush(colors.Top, colors.Bottom, 90);
            fill.Freeze();

            double radius = Math.Min(7, Math.Min(drawRect.Width, drawRect.Height) / 4);
            var borderBrush = isSel
                ? new SolidColorBrush(dark ? Color.FromRgb(96, 165, 250) : Color.FromRgb(29, 78, 216))
                : isHov
                    ? new SolidColorBrush(dark ? Color.FromRgb(186, 230, 253) : Color.FromRgb(37, 99, 235))
                    : new SolidColorBrush(colors.Border);
            borderBrush.Freeze();
            double strokeThick = isSel ? 2.2 : isHov ? 1.6 : 1.0;

            dc.DrawRoundedRectangle(fill, new Pen(borderBrush, strokeThick), drawRect, radius, radius);

            // Subtle glass specular top highlight line for larger tiles
            if (drawRect.Width > 36 && drawRect.Height > 22)
            {
                var hiBrush = new SolidColorBrush(dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255));
                hiBrush.Freeze();
                dc.DrawLine(new Pen(hiBrush, 1), new Point(drawRect.X + radius + 2, drawRect.Y + 1.2), new Point(drawRect.Right - radius - 2, drawRect.Y + 1.2));
            }

            // Hide text on narrow slivers to keep the visual map razor-clean (full info remains in list view + hover bar)
            if (drawRect.Width >= 68 && drawRect.Height >= 30)
            {
                var ink = new SolidColorBrush(colors.Ink);
                ink.Freeze();
                double maxTextW = drawRect.Width - 14;
                string prefix = tile.IsSyntheticOther ? "" : (tile.Entry.IsDirectory ? "▸ " : "");
                var ftTitle = new FormattedText(
                    prefix + tile.Entry.Name,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    titleFace,
                    drawRect.Width >= 130 ? 12.2 : 11.0,
                    ink,
                    dpi)
                {
                    MaxTextWidth = maxTextW,
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                dc.DrawText(ftTitle, new Point(drawRect.X + 7, drawRect.Y + 6));

                if (drawRect.Height >= 46)
                {
                    var subInk = new SolidColorBrush(Color.FromArgb(205, colors.Ink.R, colors.Ink.G, colors.Ink.B));
                    subInk.Freeze();
                    string subLine = $"{tile.Entry.SizeText} · {tile.Entry.ShareText}";
                    var ftSub = new FormattedText(
                        subLine,
                        CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,
                        subFace,
                        10.5,
                        subInk,
                        dpi)
                    {
                        MaxTextWidth = maxTextW,
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(ftSub, new Point(drawRect.X + 7, drawRect.Y + 24));
                }
            }
        }
    }
}
