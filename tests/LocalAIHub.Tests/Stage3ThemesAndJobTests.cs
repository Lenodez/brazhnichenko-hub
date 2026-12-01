using System.Text.RegularExpressions;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class Stage3ThemesAndJobTests
{
    private static readonly Regex HexColorRegex = new(@"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    [Fact]
    public void ThemeCatalog_ContainsFourCuratedThemesWithValidHexTokensAndCycling()
    {
        Assert.Equal(4, ThemeCatalog.All.Count);
        Assert.Contains(ThemeCatalog.All, t => t.Id == "industrial" && !t.IsLight);
        Assert.Contains(ThemeCatalog.All, t => t.Id == "warm_craft" && !t.IsLight);
        Assert.Contains(ThemeCatalog.All, t => t.Id == "daylight_paper" && t.IsLight);
        Assert.Contains(ThemeCatalog.All, t => t.Id == "cinema_studio" && !t.IsLight);

        foreach (var t in ThemeCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(t.ShortLabel));
            Assert.False(string.IsNullOrWhiteSpace(t.SubtitleRu));
            Assert.Matches(HexColorRegex, t.BgCanvas);
            Assert.Matches(HexColorRegex, t.Surface1);
            Assert.Matches(HexColorRegex, t.TextPrimary);
            Assert.Matches(HexColorRegex, t.Accent);
            Assert.Matches(HexColorRegex, t.PrimaryBtnBg);
            Assert.Matches(HexColorRegex, t.PrimaryBtnFg);
            Assert.Matches(HexColorRegex, t.CodeBg);
        }

        // Fallback on unknown id
        Assert.Equal("industrial", ThemeCatalog.Find("nonexistent").Id);
        Assert.Equal("industrial", ThemeCatalog.Find(null).Id);

        // 1-click cycle wraps through all 4 themes
        var t1 = ThemeCatalog.GetNext("industrial");
        var t2 = ThemeCatalog.GetNext(t1.Id);
        var t3 = ThemeCatalog.GetNext(t2.Id);
        var t4 = ThemeCatalog.GetNext(t3.Id);
        Assert.Equal("warm_craft", t1.Id);
        Assert.Equal("daylight_paper", t2.Id);
        Assert.Equal("cinema_studio", t3.Id);
        Assert.Equal("industrial", t4.Id);
    }

    [Fact]
    public void HubConfig_PersistsSelectedUiThemeAcrossReload()
    {
        string prev = HubConfig.Current.UiTheme;
        try
        {
            HubConfig.Current.UiTheme = "daylight_paper";
            HubConfig.Save();
            HubConfig.Reload();
            Assert.Equal("daylight_paper", HubConfig.Current.UiTheme);
        }
        finally
        {
            HubConfig.Current.UiTheme = prev;
            HubConfig.Save();
        }
    }

    [Fact]
    public void DesktopXaml_UsesDynamicResourceForAllThemeBrushes()
    {
        // Locate desktop folder from either workspace layout (LocalAIHub) or monorepo layout (desktop)
        string dir = AppContext.BaseDirectory;
        string? desktopDir = null;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate1 = Path.Combine(dir, "LocalAIHub");
            string candidate2 = Path.Combine(dir, "desktop");
            if (File.Exists(Path.Combine(candidate1, "App.xaml"))) { desktopDir = candidate1; break; }
            if (File.Exists(Path.Combine(candidate2, "App.xaml"))) { desktopDir = candidate2; break; }
            dir = Directory.GetParent(dir)?.FullName ?? "";
        }

        Assert.NotNull(desktopDir);
        Assert.True(File.Exists(Path.Combine(desktopDir!, "Themes", "ThemeBrushes.xaml")));

        var staticBrushRegex = new Regex(@"\{StaticResource\s+([A-Za-z0-9_]+Brush|BorderBrushDark)\}", RegexOptions.Compiled);
        var offenders = new List<string>();

        foreach (string xaml in Directory.EnumerateFiles(desktopDir!, "*.xaml", SearchOption.AllDirectories))
        {
            if (xaml.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || xaml.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || xaml.Contains($"{Path.DirectorySeparatorChar}Installer{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || xaml.Contains($"{Path.DirectorySeparatorChar}dist{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;

            string content = File.ReadAllText(xaml);
            var matches = staticBrushRegex.Matches(content);
            if (matches.Count > 0)
                offenders.Add($"{Path.GetFileName(xaml)} ({matches.Count}: {matches[0].Value})");
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void ProcessJobGuard_EnablesCleanlyOnWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(ProcessJobGuard.EnableForCurrentProcess());
            Assert.True(ProcessJobGuard.IsActive);
        }
    }

    [Fact]
    public void ThinkTagStreamSplitter_HandlesSplitTagsAcrossSseChunks()
    {
        var splitter = new ThinkTagStreamSplitter();
        var think = new System.Text.StringBuilder();
        var ans = new System.Text.StringBuilder();

        foreach (string chunk in new[] { "<thi", "nk>step 1 ", "step 2</th", "ink>Final ", "answer!" })
        {
            var (t, a) = splitter.Push(chunk);
            think.Append(t);
            ans.Append(a);
        }
        var (ft, fa) = splitter.Flush();
        think.Append(ft);
        ans.Append(fa);

        Assert.Equal("step 1 step 2", think.ToString());
        Assert.Equal("Final answer!", ans.ToString());
    }
}
