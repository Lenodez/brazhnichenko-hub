using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public class AppleSiliconAdvisorTests
{
    [Theory]
    [InlineData("M1")]
    [InlineData("M2")]
    [InlineData("M3")]
    [InlineData("M4")]
    [InlineData("M5")]
    [InlineData("M6")]
    public void AppleSiliconWiki_CoversAllGenerations_M1ThroughM6(string generation)
    {
        var chips = HardwareAdvisor.AppleSiliconWiki.Where(c => c.Generation == generation).ToList();
        Assert.NotEmpty(chips);
        Assert.Contains(chips, c => c.Tier == "Base");
        Assert.Contains(chips, c => c.Tier == "Pro");
        Assert.Contains(chips, c => c.Tier == "Max");
    }

    [Theory]
    [InlineData("Apple M1", "Apple M1")]
    [InlineData("Apple M2 Pro", "Apple M2 Pro")]
    [InlineData("Apple M3 Max", "Apple M3 Max")]
    [InlineData("Apple M3 Ultra", "Apple M3 Ultra")]
    [InlineData("Apple M4 Pro", "Apple M4 Pro")]
    [InlineData("Apple M5 Max", "Apple M5 Max")]
    [InlineData("Apple M6 Pro", "Apple M6 Pro")]
    [InlineData("Apple M6 Max", "Apple M6 Max")]
    public void MatchAppleSilicon_RecognizesExactChipTier(string rawName, string expectedChip)
    {
        var matched = HardwareAdvisor.MatchAppleSilicon(rawName);
        Assert.NotNull(matched);
        Assert.Equal(expectedChip, matched!.ChipName);
    }

    [Theory]
    [InlineData(8, 5.0, 6.0)]
    [InlineData(16, 11.0, 12.5)]
    [InlineData(24, 17.5, 18.5)]
    [InlineData(36, 26.5, 28.0)]
    [InlineData(64, 47.0, 49.0)]
    [InlineData(128, 100.0, 105.0)]
    public void EstimateAppleMetalVramGB_ReturnsRealisticUnifiedMemoryBudget(double ramGB, double minExpected, double maxExpected)
    {
        double metal = HardwareAdvisor.EstimateAppleMetalVramGB(ramGB);
        Assert.InRange(metal, minExpected, maxExpected);
    }

    [Fact]
    public void BuildProfile_AutoDetectsAppleSilicon_FromChipName()
    {
        var hw = HardwareAdvisor.BuildProfile("Apple M4 Pro", 0, 48, 400);
        Assert.True(hw.IsAppleSilicon);
        Assert.NotNull(hw.MatchedAppleChip);
        Assert.Equal("Apple M4 Pro", hw.MatchedAppleChip!.ChipName);
        Assert.True(hw.DetectedVramGB >= 34);
        Assert.Contains("Metal", hw.OverallTierSummaryRu);
    }

    [Fact]
    public void EvaluateModel_AppleSilicon_ScalesRecommendationsByUnifiedRam()
    {
        var m1_8gb = HardwareAdvisor.BuildSimulatedAppleProfile(HardwareAdvisor.MatchAppleSilicon("Apple M1")!, 8);
        var m4pro_48gb = HardwareAdvisor.BuildSimulatedAppleProfile(HardwareAdvisor.MatchAppleSilicon("Apple M4 Pro")!, 48);

        var small4b = ModelCatalog.AssistantSpec;
        var big35b = ModelCatalog.All.Where(m => m.Category == "text").OrderByDescending(m => m.TotalSizeGB).First(m => m.TotalSizeGB < 30);
        var huge80b = ModelCatalog.All.Where(m => m.Category == "text").OrderByDescending(m => m.TotalSizeGB).First();

        // On M1 8GB: 4B fits, 35B & 80B do not fit
        var fit4bOn8 = HardwareAdvisor.EvaluateModel(small4b, m1_8gb);
        var fit35bOn8 = HardwareAdvisor.EvaluateModel(big35b, m1_8gb);
        Assert.NotEqual(ModelFitLevel.Unsupported, fit4bOn8.Level);
        Assert.Equal(ModelFitLevel.Unsupported, fit35bOn8.Level);

        // On M4 Pro 48GB (~36 GB Metal): 35B MoE is Ideal and fast, 80B tight/unsupported
        var fit35bOn48 = HardwareAdvisor.EvaluateModel(big35b, m4pro_48gb);
        Assert.Equal(ModelFitLevel.Ideal, fit35bOn48.Level);
        Assert.Equal(ModelPlacementGroup.FullVram, fit35bOn48.Placement);
        Assert.Contains("tok/s", fit35bOn48.EstimatedSpeedHint);

        // On M6 Max 128GB (~102 GB Metal): even 80B MoE is Ideal in Metal!
        var m6max_128 = HardwareAdvisor.BuildSimulatedAppleProfile(HardwareAdvisor.MatchAppleSilicon("Apple M6 Max")!, 128);
        var fit80bOn128 = HardwareAdvisor.EvaluateModel(huge80b, m6max_128);
        Assert.Equal(ModelFitLevel.Ideal, fit80bOn128.Level);
    }

    [Fact]
    public void HubKnowledgeBase_IndexesAppleSiliconWiki_AndRetrievesForMacQueries()
    {
        var hw = HardwareAdvisor.BuildSimulatedAppleProfile(HardwareAdvisor.MatchAppleSilicon("Apple M4 Pro")!, 48);
        var corpus = HubKnowledgeBase.BuildLiveKnowledgeBase(hw, hfConnected: false, hfUser: null);

        Assert.Contains(corpus, c => c.Id == "wiki-apple-m1");
        Assert.Contains(corpus, c => c.Id == "wiki-apple-m4");
        Assert.Contains(corpus, c => c.Id == "wiki-apple-m6");

        var live = corpus.First(c => c.Id == "live-pc-state");
        Assert.Contains("Apple M4 Pro", live.Content);
        Assert.Contains("Unified Memory", live.Content);

        var hits = HubKnowledgeBase.Retrieve("какие модели потянет macbook m4 pro 48 гб", corpus, topK: 4);
        Assert.Contains(hits, h => h.Chunk.Id == "wiki-apple-m4");
    }
}
