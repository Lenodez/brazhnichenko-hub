using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LocalAIHub.Services;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace LocalAIHub;

/// <summary>
/// Live WPF theme switcher: atomically swaps the merged ThemeBrushes ResourceDictionary
/// with frozen SolidColorBrush instances so every {DynamicResource ...Brush} control,
/// style, trigger, and template across all open windows repaints in a single pass.
/// </summary>
public static class ThemeManager
{
    private static ResourceDictionary? _activeThemeDict;

    public static UiThemePreset Current { get; private set; } = ThemeCatalog.Find(ThemeCatalog.DefaultThemeId);

    public static event Action<UiThemePreset>? ThemeChanged;

    public static UiThemePreset ApplyTheme(string? themeId, bool saveConfig = true)
    {
        var preset = ThemeCatalog.Find(themeId);
        Current = preset;

        if (System.Windows.Application.Current?.Resources is ResourceDictionary appRes)
        {
            var nextDict = BuildBrushDictionary(preset);
            var merged = appRes.MergedDictionaries;

            int replaceIdx = -1;
            if (_activeThemeDict is not null)
                replaceIdx = merged.IndexOf(_activeThemeDict);

            if (replaceIdx < 0)
            {
                for (int i = 0; i < merged.Count; i++)
                {
                    var src = merged[i].Source?.OriginalString ?? "";
                    if (src.Contains("ThemeBrushes.xaml", StringComparison.OrdinalIgnoreCase)
                        || merged[i].Contains("BgCanvasBrush"))
                    {
                        replaceIdx = i;
                        break;
                    }
                }
            }

            if (replaceIdx >= 0)
                merged[replaceIdx] = nextDict;
            else
                merged.Add(nextDict);

            _activeThemeDict = nextDict;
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

    public static ResourceDictionary BuildBrushDictionary(UiThemePreset preset)
    {
        var dict = new ResourceDictionary();
        AddFrozen(dict, "BgBrush", preset.BgCanvas);
        AddFrozen(dict, "BgCanvasBrush", preset.BgCanvas);
        AddFrozen(dict, "WellBrush", preset.Well);
        AddFrozen(dict, "HeaderBgBrush", preset.HeaderBg);
        AddFrozen(dict, "TelemetryBgBrush", preset.TelemetryBg);
        AddFrozen(dict, "SurfaceBrush", preset.Surface1);
        AddFrozen(dict, "Surface1Brush", preset.Surface1);
        AddFrozen(dict, "Surface2Brush", preset.Surface2);
        AddFrozen(dict, "Surface3Brush", preset.Surface3);
        AddFrozen(dict, "SurfaceSelectedBrush", preset.SurfaceSelected);
        AddFrozen(dict, "BorderSubtleBrush", preset.BorderSubtle);
        AddFrozen(dict, "BorderBrushDark", preset.BorderDefault);
        AddFrozen(dict, "BorderDefaultBrush", preset.BorderDefault);
        AddFrozen(dict, "BorderHoverBrush", preset.BorderHover);
        AddFrozen(dict, "BorderFocusBrush", preset.Accent);
        AddFrozen(dict, "TextBrush", preset.TextPrimary);
        AddFrozen(dict, "TextPrimaryBrush", preset.TextPrimary);
        AddFrozen(dict, "TextSecondaryBrush", preset.TextSecondary);
        AddFrozen(dict, "MutedBrush", preset.TextMuted);
        AddFrozen(dict, "TextMutedBrush", preset.TextMuted);
        AddFrozen(dict, "TextDisabledBrush", preset.TextDisabled);
        AddFrozen(dict, "AccentBrush", preset.Accent);
        AddFrozen(dict, "AccentHoverBrush", preset.AccentHover);
        AddFrozen(dict, "AccentPressedBrush", preset.AccentPressed);
        AddFrozen(dict, "AccentTintBrush", preset.AccentTint);
        AddFrozen(dict, "AccentFgBrush", preset.AccentFg);
        AddFrozen(dict, "PrimaryBtnBgBrush", preset.PrimaryBtnBg);
        AddFrozen(dict, "PrimaryBtnHoverBrush", preset.PrimaryBtnHover);
        AddFrozen(dict, "PrimaryBtnPressedBrush", preset.PrimaryBtnPressed);
        AddFrozen(dict, "PrimaryBtnFgBrush", preset.PrimaryBtnFg);
        AddFrozen(dict, "DarkBtnBgBrush", preset.DarkBtnBg);
        AddFrozen(dict, "DarkBtnHoverBrush", preset.DarkBtnHover);
        AddFrozen(dict, "DarkBtnPressedBrush", preset.DarkBtnPressed);
        AddFrozen(dict, "DangerBtnBgBrush", preset.DangerBtnBg);
        AddFrozen(dict, "DangerBtnHoverBrush", preset.DangerBtnHover);
        AddFrozen(dict, "DangerBtnBorderBrush", preset.DangerBtnBorder);
        AddFrozen(dict, "DangerBtnFgBrush", preset.DangerBtnFg);
        AddFrozen(dict, "GhostDangerBgBrush", preset.GhostDangerBg);
        AddFrozen(dict, "GhostDangerHoverBrush", preset.GhostDangerHover);
        AddFrozen(dict, "PopupBgBrush", preset.PopupBg);
        AddFrozen(dict, "TrackBgBrush", preset.TrackBg);
        AddFrozen(dict, "ThumbBgBrush", preset.ThumbBg);
        AddFrozen(dict, "ThumbHoverBrush", preset.ThumbHover);
        AddFrozen(dict, "GreenBrush", preset.Success);
        AddFrozen(dict, "SuccessBrush", preset.Success);
        AddFrozen(dict, "SuccessTintBrush", preset.SuccessTint);
        AddFrozen(dict, "YellowBrush", preset.Warning);
        AddFrozen(dict, "WarningBrush", preset.Warning);
        AddFrozen(dict, "WarningTintBrush", preset.WarningTint);
        AddFrozen(dict, "RedBrush", preset.Danger);
        AddFrozen(dict, "DangerBrush", preset.Danger);
        AddFrozen(dict, "DangerTintBrush", preset.DangerTint);
        AddFrozen(dict, "InfoCyanBrush", preset.InfoCyan);
        AddFrozen(dict, "CodeBgBrush", preset.CodeBg);
        AddFrozen(dict, "CodeBorderBrush", preset.CodeBorder);
        AddFrozen(dict, "CodeFgBrush", preset.CodeFg);
        return dict;
    }

    public static MediaBrush GetBrush(string key)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is MediaBrush found)
            return found;

        var fallback = new SolidColorBrush(ParseColor(Current.TextPrimary));
        fallback.Freeze();
        return fallback;
    }

    /// <summary>
    /// Maps legacy Industrial Mono hex literals used in code-behind builders to the active theme palette
    /// so every dynamic card, badge, and status pill adapts cleanly across all 4 themes (including light).
    /// </summary>
    public static string ResolveLegacyHex(string hex)
    {
        var p = Current;
        if (string.IsNullOrWhiteSpace(hex) || p.Id.Equals(ThemeCatalog.DefaultThemeId, StringComparison.OrdinalIgnoreCase))
            return hex;

        return hex.Trim().ToUpperInvariant() switch
        {
            // Deep wells & backgrounds
            "#070708" or "#080809" or "#09090B" or "#0A0A0C" or "#0B0B0C" or "#0C0C0E" or "#0E0E11" or "#0E0E12" or "#0F0F12" => p.Well,
            // Surface 1
            "#111114" or "#121214" or "#121215" or "#131317" or "#141417" or "#141418" or "#151519" => p.Surface1,
            // Surface 2
            "#16161B" or "#18181C" or "#18181D" or "#19191E" or "#19191F" or "#1A1A1E" or "#1A1A20" => p.Surface2,
            // Surface 3
            "#222228" or "#232328" => p.Surface3,
            // Borders
            "#1E1E23" or "#1E1E24" or "#202026" or "#24242A" or "#26262E" => p.BorderSubtle,
            "#28282E" or "#282830" or "#2A2A32" or "#2C2C34" or "#2E2E38" or "#30303A" => p.BorderDefault,
            "#383842" or "#3F3F48" => p.BorderHover,
            // Text primary / secondary / muted
            "#FFFFFF" or "#F4F4F6" or "#F2F2F5" or "#EDF2FA" or "#E4E4E8" or "#ECFDF5" or "#FEF3C7" => p.TextPrimary,
            "#D4D4D8" or "#D4D4DC" or "#B4B4BC" or "#A1A1AA" => p.TextSecondary,
            "#94A0B8" or "#90909B" or "#8E8E98" or "#7E7E87" or "#71717A" => p.TextMuted,
            "#52525B" or "#52525C" or "#4A4A52" => p.TextDisabled,
            // Accent & accent tints
            "#FF521B" or "#FF6635" or "#FF7849" => p.Accent,
            "#2A150D" or "#29140E" or "#221511" => p.AccentTint,
            // Success & tints
            "#34D399" or "#6AE89E" or "#265944" or "#214737" => p.Success,
            "#0F241B" or "#0F1311" or "#112119" or "#11241C" or "#121B17" => p.SuccessTint,
            // Warning & tints
            "#F59E0B" or "#FCD34D" or "#9A6718" or "#6B5218" => p.Warning,
            "#291E0B" or "#241D0E" or "#24190B" or "#1F1910" or "#1C1710" => p.WarningTint,
            // Danger & tints
            "#EF4444" or "#F87171" or "#FECACA" or "#FCA5A5" or "#69282E" or "#7A242B" => p.Danger,
            "#281114" or "#261215" or "#241214" => p.DangerTint,
            // Links / info
            "#93C5FD" or "#60A5FA" => p.Accent,
            _ => hex
        };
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

    private static void AddFrozen(ResourceDictionary dict, string key, string hex)
    {
        var brush = new SolidColorBrush(ParseColor(hex));
        brush.Freeze();
        dict[key] = brush;
    }

    private static MediaColor ParseColor(string hex) =>
        (MediaColor)MediaColorConverter.ConvertFromString(hex)!;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
