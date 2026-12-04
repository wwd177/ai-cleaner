using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AICleaner;

public sealed class ThemePalette
{
    public required bool IsDark { get; init; }
    public required Color WindowBgStart { get; init; }
    public required Color WindowBgEnd { get; init; }
    public required Color CardBg { get; init; }
    public required Color CardBgStrong { get; init; }
    public required Color ControlBg { get; init; }
    public required Color CardBorder { get; init; }
    public required Color BorderStrong { get; init; }
    public required Color InkPrimary { get; init; }
    public required Color InkSecondary { get; init; }
    public required Color InkMuted { get; init; }
    public required Color GridRowBg { get; init; }
    public required Color GridAltRowBg { get; init; }
    public required Color GridHeaderBg { get; init; }
    public required Color GridLine { get; init; }
    public required Color GridSelectedBg { get; init; }
    public required Color TrackBg { get; init; }
    public required Color AccentBlue { get; init; }
    public required Color AccentCyan { get; init; }
    public required Color TopHighlight { get; init; }
    public required Color DwmCaptionRgb { get; init; }
    public required Color DwmTextRgb { get; init; }
    public required Color DwmBorderRgb { get; init; }

    public Brush CreateDialogBackground()
    {
        var b = new LinearGradientBrush(WindowBgStart, WindowBgEnd, 45);
        b.Freeze();
        return b;
    }

    public SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// Dual-theme Liquid Glass design system (Glacier Light & Midnight Aurora Dark) with zero-restart
/// DynamicResource hot-swapping and Windows 11 DWM native frame/caption/corner synchronization.
/// </summary>
public static class ThemeManager
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    private static volatile string _currentTheme = "light";

    public static string CurrentTheme => _currentTheme;
    public static bool IsDark => _currentTheme.Equals("dark", StringComparison.OrdinalIgnoreCase);

    public static string NormalizeTheme(string? raw) =>
        string.Equals(raw?.Trim(), "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";

    public static readonly ThemePalette LightPalette = new()
    {
        IsDark = false,
        WindowBgStart = Color.FromRgb(245, 250, 255),
        WindowBgEnd = Color.FromRgb(227, 240, 255),
        CardBg = Color.FromArgb(232, 255, 255, 255),
        CardBgStrong = Color.FromArgb(245, 255, 255, 255),
        ControlBg = Color.FromArgb(238, 246, 250, 255),
        CardBorder = Color.FromRgb(198, 222, 248),
        BorderStrong = Color.FromRgb(146, 191, 244),
        InkPrimary = Color.FromRgb(10, 28, 54),
        InkSecondary = Color.FromRgb(58, 83, 115),
        InkMuted = Color.FromRgb(95, 121, 154),
        GridRowBg = Color.FromArgb(236, 255, 255, 255),
        GridAltRowBg = Color.FromArgb(88, 232, 243, 255),
        GridHeaderBg = Color.FromArgb(246, 243, 249, 255),
        GridLine = Color.FromRgb(222, 236, 252),
        GridSelectedBg = Color.FromArgb(245, 230, 241, 255),
        TrackBg = Color.FromRgb(216, 232, 250),
        AccentBlue = Color.FromRgb(37, 99, 235),
        AccentCyan = Color.FromRgb(2, 132, 199),
        TopHighlight = Color.FromArgb(220, 255, 255, 255),
        DwmCaptionRgb = Color.FromRgb(238, 246, 255),
        DwmTextRgb = Color.FromRgb(10, 28, 54),
        DwmBorderRgb = Color.FromRgb(200, 223, 248)
    };

    public static readonly ThemePalette DarkPalette = new()
    {
        IsDark = true,
        WindowBgStart = Color.FromRgb(11, 18, 34),
        WindowBgEnd = Color.FromRgb(16, 27, 49),
        CardBg = Color.FromArgb(218, 19, 31, 56),
        CardBgStrong = Color.FromArgb(238, 23, 38, 68),
        ControlBg = Color.FromArgb(228, 26, 43, 76),
        CardBorder = Color.FromArgb(255, 42, 68, 108),
        BorderStrong = Color.FromArgb(255, 76, 127, 198),
        InkPrimary = Color.FromRgb(236, 244, 255),
        InkSecondary = Color.FromRgb(166, 191, 224),
        InkMuted = Color.FromRgb(122, 149, 184),
        GridRowBg = Color.FromArgb(216, 17, 28, 50),
        GridAltRowBg = Color.FromArgb(216, 21, 35, 62),
        GridHeaderBg = Color.FromArgb(242, 14, 24, 44),
        GridLine = Color.FromRgb(33, 52, 84),
        GridSelectedBg = Color.FromArgb(235, 31, 61, 109),
        TrackBg = Color.FromRgb(31, 49, 80),
        AccentBlue = Color.FromRgb(96, 165, 250),
        AccentCyan = Color.FromRgb(56, 189, 248),
        TopHighlight = Color.FromArgb(52, 186, 230, 253),
        DwmCaptionRgb = Color.FromRgb(13, 21, 39),
        DwmTextRgb = Color.FromRgb(236, 244, 255),
        DwmBorderRgb = Color.FromRgb(42, 68, 108)
    };

    public static ThemePalette CurrentPalette => IsDark ? DarkPalette : LightPalette;

    private static SolidColorBrush FreezeSolid(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static SolidColorBrush FreezeSolid(string hex)
    {
        var col = (Color)ColorConverter.ConvertFromString(hex);
        var br = new SolidColorBrush(col);
        br.Freeze();
        return br;
    }

    private static LinearGradientBrush FreezeLinear(string c1, string c2, double x2 = 0, double y2 = 1)
    {
        var br = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(c1),
            (Color)ColorConverter.ConvertFromString(c2),
            new Point(0, 0), new Point(x2, y2));
        br.Freeze();
        return br;
    }

    private static LinearGradientBrush FreezeLinear3(string c1, string c2, string c3)
    {
        var br = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        br.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c1), 0));
        br.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c2), 0.48));
        br.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c3), 1));
        br.Freeze();
        return br;
    }

    private static RadialGradientBrush FreezeRadial(string c0, string c1, string c2)
    {
        var br = new RadialGradientBrush();
        br.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c0), 0));
        br.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c1), 0.55));
        br.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(c2), 1));
        br.Freeze();
        return br;
    }

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    public static void ApplyTheme(string? themeName)
    {
        _currentTheme = NormalizeTheme(themeName);
        bool dark = IsDark;

        var app = Application.Current;
        if (app == null) return;

        var res = app.Resources;
        if (!dark)
        {
            res["BgCanvas"] = FreezeSolid("#EAF3FF");
            res["WindowCanvasBrush"] = FreezeLinear3("#F4F9FF", "#DFEEFF", "#EBF4FF");
            res["AmbientOrb1"] = FreezeRadial("#5238BDF8", "#1C60A5FA", "#0038BDF8");
            res["AmbientOrb2"] = FreezeRadial("#443B82F6", "#186366F1", "#003B82F6");
            res["AmbientOrb3"] = FreezeRadial("#487DD3FC", "#1638BDF8", "#007DD3FC");

            res["GlassSidebar"] = FreezeSolid("#D6FFFFFF");
            res["SidebarBorder"] = FreezeSolid("#CFE2F8");
            res["GlassCard"] = FreezeSolid("#E6FFFFFF");
            res["GlassCardStrong"] = FreezeSolid("#F2FFFFFF");
            res["GlassControl"] = FreezeSolid("#EBFFFFFF");
            res["GlassControlHover"] = FreezeSolid("#FFFFFFFF");
            res["GlassControlPressed"] = FreezeSolid("#E6F2FF");
            res["GlassInputBg"] = FreezeSolid("#F2FFFFFF");
            res["GlassPopupBg"] = FreezeSolid("#FCFFFFFF");
            res["GlassStripBg"] = FreezeSolid("#D8FFFFFF");
            res["GlassScheduleBg"] = FreezeSolid("#EBEEFAFF");
            res["GlassScheduleBorder"] = FreezeSolid("#AED3FA");
            res["GlassTrackBg"] = FreezeSolid("#D8E8FA");
            res["GlassBadgeBg"] = FreezeSolid("#E2F0FF");
            res["GlassBadgeBorder"] = FreezeSolid("#B4D5FA");

            res["BorderGlass"] = FreezeSolid("#C8DFF8");
            res["BorderGlassStrong"] = FreezeSolid("#9AC2F4");
            res["BorderHighlight"] = FreezeSolid("#D8FFFFFF");

            res["InkPrimary"] = FreezeSolid("#0A1C36");
            res["InkSecondary"] = FreezeSolid("#3A5373");
            res["InkMuted"] = FreezeSolid("#5F799A");

            res["AccentBlue"] = FreezeSolid("#2563EB");
            res["AccentCyan"] = FreezeSolid("#0284C7");
            res["AccentIndigo"] = FreezeSolid("#4F46E5");
            res["AccentGreen"] = FreezeSolid("#0A7A4E");
            res["AccentAmber"] = FreezeSolid("#A65E04");

            res["KpiSafeBorder"] = FreezeSolid("#C2E5D7");
            res["KpiSafeIconBg"] = FreezeSolid("#E0F7EC");
            res["KpiSafeLabelInk"] = FreezeSolid("#0A7A4E");
            res["KpiRecycleBorder"] = FreezeSolid("#F0DBAE");
            res["KpiRecycleIconBg"] = FreezeSolid("#FFF4DA");
            res["KpiRecycleLabelInk"] = FreezeSolid("#A65E04");
            res["KpiOfflineBorder"] = FreezeSolid("#C4D1F9");
            res["KpiOfflineIconBg"] = FreezeSolid("#E9ECFF");
            res["KpiOfflineLabelInk"] = FreezeSolid("#4338CA");

            res["GlassCardBrush"] = FreezeLinear("#FAFFFFFF", "#DEF0F7FF");
            res["ActiveZoneBrush"] = FreezeLinear("#FCFFFFFF", "#F0E2F0FF", 1, 1);
            res["PrimaryOceanBrush"] = FreezeLinear("#1D4ED8", "#0284C7", 1, 0);
            res["PrimaryOceanHoverBrush"] = FreezeLinear("#2563EB", "#0EA5E9", 1, 0);
            res["PrimaryDisabledBg"] = FreezeSolid("#D6E4F6");
            res["PrimaryDisabledFg"] = FreezeSolid("#758FAE");

            res["GlassLiftShadow"] = FreezeSolid("#161E5BB8");
            res["GlassLiftShadowActive"] = FreezeSolid("#262563EB");
            res["FilterPillBg"] = FreezeSolid("#D2FFFFFF");
            res["FilterPillHoverBg"] = FreezeSolid("#FFFFFFFF");

            res["CheckBoxBg"] = FreezeSolid("#F7FBFF");
            res["CheckBoxBorder"] = FreezeSolid("#7FB0EB");
            res["CheckBoxDisabledBg"] = FreezeSolid("#EDF3FA");
            res["CheckBoxDisabledBorder"] = FreezeSolid("#D2E0F1");

            res["ScrollTrackBg"] = FreezeSolid("#38D6E8FF");
            res["ScrollThumbBg"] = FreezeSolid("#8FB8EC");

            res["GridHeaderBg"] = FreezeSolid("#F5F3F9FF");
            res["GridHeaderBorder"] = FreezeSolid("#D2E4FA");
            res["GridRowBg"] = FreezeSolid("#EAFFFFFF");
            res["GridRowBorder"] = FreezeSolid("#E3EFFC");
            res["GridRowHoverBg"] = FreezeSolid("#FAF5FAFF");
            res["GridRowSelectedBg"] = FreezeSolid("#F5E6F1FF");
            res["DropOverlayBg"] = FreezeSolid("#CCF0F7FF");
            res["DropCardBg"] = FreezeSolid("#F5FFFFFF");
        }
        else
        {
            // Midnight Aurora Dark — Refined Deep Obsidian-Sapphire Liquid Glass
            res["BgCanvas"] = FreezeSolid("#0B1222");
            res["WindowCanvasBrush"] = FreezeLinear3("#0A1120", "#101B33", "#0D162B");
            res["AmbientOrb1"] = FreezeRadial("#340EA5E9", "#142563EB", "#000EA5E9");
            res["AmbientOrb2"] = FreezeRadial("#366366F1", "#144F46E5", "#006366F1");
            res["AmbientOrb3"] = FreezeRadial("#2A14B8A6", "#100284C7", "#0014B8A6");

            res["GlassSidebar"] = FreezeSolid("#C40E182D");
            res["SidebarBorder"] = FreezeSolid("#233759");
            res["GlassCard"] = FreezeSolid("#CC13203A");
            res["GlassCardStrong"] = FreezeSolid("#E2162544");
            res["GlassControl"] = FreezeSolid("#D41A2C4E");
            res["GlassControlHover"] = FreezeSolid("#E8233963");
            res["GlassControlPressed"] = FreezeSolid("#E8172848");
            res["GlassInputBg"] = FreezeSolid("#DC121F38");
            res["GlassPopupBg"] = FreezeSolid("#F5152340");
            res["GlassStripBg"] = FreezeSolid("#C812203A");
            res["GlassScheduleBg"] = FreezeSolid("#CC132744");
            res["GlassScheduleBorder"] = FreezeSolid("#285586");
            res["GlassTrackBg"] = FreezeSolid("#1E3152");
            res["GlassBadgeBg"] = FreezeSolid("#1B3157");
            res["GlassBadgeBorder"] = FreezeSolid("#365E99");

            res["BorderGlass"] = FreezeSolid("#283E66");
            res["BorderGlassStrong"] = FreezeSolid("#4673B4");
            res["BorderHighlight"] = FreezeSolid("#2AA5D8FF");

            res["InkPrimary"] = FreezeSolid("#EDF4FF");
            res["InkSecondary"] = FreezeSolid("#A6BFE0");
            res["InkMuted"] = FreezeSolid("#7B95B8");

            res["AccentBlue"] = FreezeSolid("#60A5FA");
            res["AccentCyan"] = FreezeSolid("#38BDF8");
            res["AccentIndigo"] = FreezeSolid("#818CF8");
            res["AccentGreen"] = FreezeSolid("#34D399");
            res["AccentAmber"] = FreezeSolid("#FBBF24");

            res["KpiSafeBorder"] = FreezeSolid("#1D5C4B");
            res["KpiSafeIconBg"] = FreezeSolid("#123930");
            res["KpiSafeLabelInk"] = FreezeSolid("#34D399");
            res["KpiRecycleBorder"] = FreezeSolid("#6B4E1A");
            res["KpiRecycleIconBg"] = FreezeSolid("#3B2B11");
            res["KpiRecycleLabelInk"] = FreezeSolid("#FBBF24");
            res["KpiOfflineBorder"] = FreezeSolid("#36428A");
            res["KpiOfflineIconBg"] = FreezeSolid("#1E2452");
            res["KpiOfflineLabelInk"] = FreezeSolid("#A5B4FC");

            res["GlassCardBrush"] = FreezeLinear("#DB182847", "#C6111D35");
            res["ActiveZoneBrush"] = FreezeLinear("#EB1E3661", "#D816294B", 1, 1);
            res["PrimaryOceanBrush"] = FreezeLinear("#2563EB", "#0284C7", 1, 0);
            res["PrimaryOceanHoverBrush"] = FreezeLinear("#3B82F6", "#0EA5E9", 1, 0);
            res["PrimaryDisabledBg"] = FreezeSolid("#1E2E4D");
            res["PrimaryDisabledFg"] = FreezeSolid("#647D9E");

            res["GlassLiftShadow"] = FreezeSolid("#48030814");
            res["GlassLiftShadowActive"] = FreezeSolid("#661D4ED8");
            res["FilterPillBg"] = FreezeSolid("#C4172745");
            res["FilterPillHoverBg"] = FreezeSolid("#E020365E");

            res["CheckBoxBg"] = FreezeSolid("#152440");
            res["CheckBoxBorder"] = FreezeSolid("#4A75B5");
            res["CheckBoxDisabledBg"] = FreezeSolid("#142038");
            res["CheckBoxDisabledBorder"] = FreezeSolid("#25395B");

            res["ScrollTrackBg"] = FreezeSolid("#3815233E");
            res["ScrollThumbBg"] = FreezeSolid("#3D5C8C");

            res["GridHeaderBg"] = FreezeSolid("#F0101B32");
            res["GridHeaderBorder"] = FreezeSolid("#253B61");
            res["GridRowBg"] = FreezeSolid("#CC121F38");
            res["GridRowBorder"] = FreezeSolid("#1D3050");
            res["GridRowHoverBg"] = FreezeSolid("#DF1B2E52");
            res["GridRowSelectedBg"] = FreezeSolid("#E61F3D6D");
            res["DropOverlayBg"] = FreezeSolid("#D60A1326");
            res["DropCardBg"] = FreezeSolid("#F0152440");
        }

        // Synchronize Windows 11 DWM frame/titlebar for every live window
        foreach (Window win in app.Windows)
            ApplyWindowDwmAttributes(win);
    }

    public static void AttachWindowChrome(Window win)
    {
        TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(win, TextRenderingMode.ClearType);
        TextOptions.SetTextHintingMode(win, TextHintingMode.Fixed);
        RenderOptions.SetClearTypeHint(win, ClearTypeHint.Enabled);
        win.UseLayoutRounding = true;
        win.SnapsToDevicePixels = true;

        win.SourceInitialized += (_, _) => ApplyWindowDwmAttributes(win);
        if (win.IsLoaded)
            ApplyWindowDwmAttributes(win);
    }

    public static void ApplyWindowDwmAttributes(Window win)
    {
        try
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return;

            var pal = CurrentPalette;
            int dark = pal.IsDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int captionColor = ToColorRef(pal.DwmCaptionRgb);
            _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));

            int textColor = ToColorRef(pal.DwmTextRgb);
            _ = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));

            int borderColor = ToColorRef(pal.DwmBorderRgb);
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

            int cornerPref = 2; // DWMWCP_ROUND (Windows 11 rounded corners; safely ignored on Win10)
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch
        {
            // Graceful fallback on older Windows 10 builds
        }
    }
}
