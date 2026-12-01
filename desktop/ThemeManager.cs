using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LocalAIHub.Services;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace LocalAIHub;

/// <summary>
/// Live WPF theme switcher: mutates shared SolidColorBrush instances in Application.Current.Resources
/// in-place so every {StaticResource ...} control across all open windows repaints instantaneously.
/// </summary>
public static class ThemeManager
{
    public static UiThemePreset Current { get; private set; } = ThemeCatalog.Find(ThemeCatalog.DefaultThemeId);

    public static event Action<UiThemePreset>? ThemeChanged;

    public static UiThemePreset ApplyTheme(string? themeId, bool saveConfig = true)
    {
        var preset = ThemeCatalog.Find(themeId);
        Current = preset;

        if (System.Windows.Application.Current?.Resources is ResourceDictionary res)
        {
            SetBrush(res, "BgBrush", preset.BgCanvas);
            SetBrush(res, "BgCanvasBrush", preset.BgCanvas);
            SetBrush(res, "WellBrush", preset.Well);
            SetBrush(res, "HeaderBgBrush", preset.HeaderBg);
            SetBrush(res, "TelemetryBgBrush", preset.TelemetryBg);
            SetBrush(res, "SurfaceBrush", preset.Surface1);
            SetBrush(res, "Surface1Brush", preset.Surface1);
            SetBrush(res, "Surface2Brush", preset.Surface2);
            SetBrush(res, "Surface3Brush", preset.Surface3);
            SetBrush(res, "SurfaceSelectedBrush", preset.SurfaceSelected);
            SetBrush(res, "BorderSubtleBrush", preset.BorderSubtle);
            SetBrush(res, "BorderBrushDark", preset.BorderDefault);
            SetBrush(res, "BorderDefaultBrush", preset.BorderDefault);
            SetBrush(res, "BorderHoverBrush", preset.BorderHover);
            SetBrush(res, "BorderFocusBrush", preset.Accent);
            SetBrush(res, "TextBrush", preset.TextPrimary);
            SetBrush(res, "TextPrimaryBrush", preset.TextPrimary);
            SetBrush(res, "TextSecondaryBrush", preset.TextSecondary);
            SetBrush(res, "MutedBrush", preset.TextMuted);
            SetBrush(res, "TextMutedBrush", preset.TextMuted);
            SetBrush(res, "TextDisabledBrush", preset.TextDisabled);
            SetBrush(res, "AccentBrush", preset.Accent);
            SetBrush(res, "AccentHoverBrush", preset.AccentHover);
            SetBrush(res, "AccentPressedBrush", preset.AccentPressed);
            SetBrush(res, "AccentTintBrush", preset.AccentTint);
            SetBrush(res, "AccentFgBrush", preset.AccentFg);
            SetBrush(res, "PrimaryBtnBgBrush", preset.PrimaryBtnBg);
            SetBrush(res, "PrimaryBtnHoverBrush", preset.PrimaryBtnHover);
            SetBrush(res, "PrimaryBtnPressedBrush", preset.PrimaryBtnPressed);
            SetBrush(res, "PrimaryBtnFgBrush", preset.PrimaryBtnFg);
            SetBrush(res, "DarkBtnBgBrush", preset.DarkBtnBg);
            SetBrush(res, "DarkBtnHoverBrush", preset.DarkBtnHover);
            SetBrush(res, "DarkBtnPressedBrush", preset.DarkBtnPressed);
            SetBrush(res, "DangerBtnBgBrush", preset.DangerBtnBg);
            SetBrush(res, "DangerBtnHoverBrush", preset.DangerBtnHover);
            SetBrush(res, "DangerBtnBorderBrush", preset.DangerBtnBorder);
            SetBrush(res, "DangerBtnFgBrush", preset.DangerBtnFg);
            SetBrush(res, "GhostDangerBgBrush", preset.GhostDangerBg);
            SetBrush(res, "GhostDangerHoverBrush", preset.GhostDangerHover);
            SetBrush(res, "PopupBgBrush", preset.PopupBg);
            SetBrush(res, "TrackBgBrush", preset.TrackBg);
            SetBrush(res, "ThumbBgBrush", preset.ThumbBg);
            SetBrush(res, "ThumbHoverBrush", preset.ThumbHover);
            SetBrush(res, "GreenBrush", preset.Success);
            SetBrush(res, "SuccessBrush", preset.Success);
            SetBrush(res, "SuccessTintBrush", preset.SuccessTint);
            SetBrush(res, "YellowBrush", preset.Warning);
            SetBrush(res, "WarningBrush", preset.Warning);
            SetBrush(res, "WarningTintBrush", preset.WarningTint);
            SetBrush(res, "RedBrush", preset.Danger);
            SetBrush(res, "DangerBrush", preset.Danger);
            SetBrush(res, "DangerTintBrush", preset.DangerTint);
            SetBrush(res, "InfoCyanBrush", preset.InfoCyan);
            SetBrush(res, "CodeBgBrush", preset.CodeBg);
            SetBrush(res, "CodeBorderBrush", preset.CodeBorder);
            SetBrush(res, "CodeFgBrush", preset.CodeFg);
        }

        MarkdownUiRenderer.ApplyTheme(preset);

        if (System.Windows.Application.Current is not null)
        {
            foreach (Window w in System.Windows.Application.Current.Windows)
            {
                ApplyWindowTitleBarMode(w, !preset.IsLight);
            }
        }

        if (saveConfig)
        {
            try
            {
                HubConfig.Current.UiTheme = preset.Id;
                HubConfig.Save();
            }
            catch { }
        }

        ThemeChanged?.Invoke(preset);
        return preset;
    }

    public static UiThemePreset CycleNextTheme() =>
        ApplyTheme(ThemeCatalog.GetNext(Current.Id).Id, saveConfig: true);

    public static void ApplyWindowTitleBarMode(Window window, bool dark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Win10 20H1+/Win11, 19 fallback)
            if (DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
        }
        catch { }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = ParseColor(hex);
        if (res.Contains(key) && res[key] is SolidColorBrush existing && !existing.IsFrozen)
        {
            existing.Color = color;
        }
        else
        {
            res[key] = new SolidColorBrush(color);
        }
    }

    private static MediaColor ParseColor(string hex) =>
        (MediaColor)MediaColorConverter.ConvertFromString(hex)!;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
