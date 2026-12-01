using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class HardwareAdvisorTests
{
    private static CatalogModelSpec RequireModel(string id)
    {
        var model = ModelCatalog.FindById(id);
        Assert.NotNull(model);
        return model!;
    }

    // ===================== GPU Lookup =====================

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4080", 16, "RTX 4080 / 4080 Super 16GB", "Ada Lovelace", true, false)]
    [InlineData("NVIDIA GeForce RTX 4080 SUPER", 16, "RTX 4080 / 4080 Super 16GB", "Ada Lovelace", true, false)]
    [InlineData("NVIDIA GeForce RTX 5070 Ti", 16, "RTX 5070 Ti 16GB", "Blackwell", true, true)]
    [InlineData("NVIDIA GeForce RTX 5070 Ti Laptop GPU", 16, "RTX 5070 Ti 16GB", "Blackwell", true, true)]
    [InlineData("NVIDIA GeForce GTX 1060 6GB", 6, "GTX 1060 6GB", "Pascal", false, false)]
    [InlineData("GTX 1060", 6, "GTX 1060 6GB", "Pascal", false, false)]
    [InlineData("NVIDIA GeForce RTX 4060 Ti", 16, "RTX 4060 Ti 16GB", "Ada Lovelace", true, false)]
    [InlineData("NVIDIA GeForce RTX 4060 Ti", 8, "RTX 4060 Ti 8GB", "Ada Lovelace", true, false)]
    [InlineData("NVIDIA GeForce RTX 3060", 12, "RTX 3060 12GB", "Ampere", false, false)]
    [InlineData("NVIDIA GeForce RTX 3060 Ti", 8, "RTX 3060 Ti 8GB", "Ampere", false, false)]
    public void MatchGpu_RecognizesKnownCardsAndCapabilities(
        string rawName,
        double vramGB,
        string expectedModelName,
        string expectedArch,
        bool expectedFp8,
        bool expectedFp4)
    {
        var match = HardwareAdvisor.MatchGpu(rawName, vramGB);

        Assert.NotNull(match);
        Assert.Equal(expectedModelName, match!.ModelName);
        Assert.Equal(expectedArch, match.Architecture);
        Assert.Equal(expectedFp8, match.NativeFp8);
        Assert.Equal(expectedFp4, match.NativeFp4);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Intel UHD Graphics 770")]
    [InlineData("AMD Radeon RX 7900 XTX")]
    public void MatchGpu_ReturnsNullForUnknownOrEmptyNames(string? rawName)
    {
        Assert.Null(HardwareAdvisor.MatchGpu(rawName, 16));
    }

    // ===================== RAM Tiers =====================

    [Fact]
    public void DescribeRamTier_16GB_ReturnsStrictLimitTier()
    {
        var (label, advice) = HardwareAdvisor.DescribeRamTier(16, 16);

        Assert.Contains("16", label);
        Assert.False(string.IsNullOrWhiteSpace(advice));
    }

    [Fact]
    public void DescribeRamTier_32GB_DifferentiatesHighVsLowVramAdvice()
    {
        var (labelHigh, adviceHigh) = HardwareAdvisor.DescribeRamTier(32, 16);
        var (labelLow, adviceLow) = HardwareAdvisor.DescribeRamTier(32, 8);

        Assert.Contains("32", labelHigh);
        Assert.Equal(labelHigh, labelLow);
        Assert.Contains("DynamicVRAM", adviceHigh);
        Assert.NotEqual(adviceHigh, adviceLow);
    }

    [Fact]
    public void DescribeRamTier_64GB_ReturnsMaximumHeadroomTier()
    {
        var (label, advice) = HardwareAdvisor.DescribeRamTier(64, 24);

        Assert.Contains("64+", label);
        Assert.False(string.IsNullOrWhiteSpace(advice));
    }

    [Fact]
    public void BuildProfile_PopulatesSummaryForKnownAndUnknownGpu()
    {
        var known = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 500);
        Assert.NotNull(known.MatchedWiki);
        Assert.Equal(16, known.DetectedVramGB);
        Assert.Contains("Ada Lovelace", known.OverallTierSummaryRu);
        Assert.Contains("FP8", known.OverallTierSummaryRu);

        var cpuOnly = HardwareAdvisor.BuildProfile(null, 0, 16, 100);
        Assert.Null(cpuOnly.MatchedWiki);
        Assert.Contains("CPU", cpuOnly.OverallTierSummaryRu);
    }

    // ===================== EvaluateModel: MoE vs Dense =====================

    [Fact]
    public void EvaluateModel_Rtx4080_32GbRam_DistinguishesFullVramVsMoeOffloadVsDenseOffload()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 400);

        // Gemma 4 26B MoE (12.66 GB <= 14.5 GB usable VRAM) -> FullVram / Ideal
        var gemma26 = HardwareAdvisor.EvaluateModel(RequireModel("llm-gemma4-26b-a4b-iq4xs"), hw);
        Assert.Equal(ModelPlacementGroup.FullVram, gemma26.Placement);
        Assert.Equal(ModelFitLevel.Ideal, gemma26.Level);

        // Qwen 3.8 27B Q3_K_P Dense (12.52 GB <= 14.5 GB usable VRAM) -> FullVram / Ideal
        var qwen27Q3 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen38-27b-hauhau-q3kp"), hw);
        Assert.Equal(ModelPlacementGroup.FullVram, qwen27Q3.Placement);
        Assert.Equal(ModelFitLevel.Ideal, qwen27Q3.Level);

        // Qwen 3.6 35B MoE (19.71 GB) -> VramPlusRam / GoodWithOffload (MoE stays fast)
        var qwen35Moe = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen36-35b-moe-hauhau-q4"), hw);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, qwen35Moe.Placement);
        Assert.Equal(ModelFitLevel.GoodWithOffload, qwen35Moe.Level);

        // Qwen3-Next 80B MoE (28.06 GB) -> VramPlusRam / GoodWithOffload
        var qwen80Moe = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen3-next-80b-instruct-q2xl"), hw);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, qwen80Moe.Placement);
        Assert.Equal(ModelFitLevel.GoodWithOffload, qwen80Moe.Level);

        // Qwen 3.8 27B Q6_K Dense (20.47 GB) -> VramPlusRam / Tight (Dense slows down in RAM)
        var qwen27Q6 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen38-27b-unsloth-q6k"), hw);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, qwen27Q6.Placement);
        Assert.Equal(ModelFitLevel.Tight, qwen27Q6.Level);
    }

    [Fact]
    public void EvaluateModel_Rtx5070Ti_16GbRam_Marks80BMoeTooHeavyWhileFittingSmallerModels()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 5070 Ti", 16, 16, 400);
        // usable VRAM = 14.5, usable RAM = 6.0, totalPool = 20.5 (+2.5 for MoE = 23.0)

        var qwen80 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen3-next-80b-instruct-q2xl"), hw);
        Assert.Equal(ModelPlacementGroup.TooHeavy, qwen80.Placement);
        Assert.Equal(ModelFitLevel.Unsupported, qwen80.Level);

        var qwen35 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen36-35b-moe-hauhau-q4"), hw);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, qwen35.Placement);
        Assert.Equal(ModelFitLevel.GoodWithOffload, qwen35.Level);

        var gemma26 = HardwareAdvisor.EvaluateModel(RequireModel("llm-gemma4-26b-a4b-iq4xs"), hw);
        Assert.Equal(ModelPlacementGroup.FullVram, gemma26.Placement);
        Assert.Equal(ModelFitLevel.Ideal, gemma26.Level);
    }

    [Fact]
    public void EvaluateModel_Gtx1060_16GbRam_MarksHeavyDenseAndLargeMoeTooHeavy()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce GTX 1060 6GB", 6, 16, 200);
        // usable VRAM = 4.5, usable RAM = 6.0, totalPool = 10.5 (+2.5 MoE = 13.0)

        // Assistant 4B (2.33 GB <= 4.5) fits 100% VRAM
        var assistant = HardwareAdvisor.EvaluateModel(ModelCatalog.AssistantSpec, hw);
        Assert.Equal(ModelPlacementGroup.FullVram, assistant.Placement);
        Assert.Equal(ModelFitLevel.Ideal, assistant.Level);

        // Gemma 4 26B MoE (12.66 GB <= 13.0) -> VramPlusRam
        var gemma26 = HardwareAdvisor.EvaluateModel(RequireModel("llm-gemma4-26b-a4b-iq4xs"), hw);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, gemma26.Placement);
        Assert.Equal(ModelFitLevel.GoodWithOffload, gemma26.Level);

        // Qwen 3.8 27B Q3_K_P Dense (12.52 GB > 10.5) -> TooHeavy
        var qwen27Q3 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen38-27b-hauhau-q3kp"), hw);
        Assert.Equal(ModelPlacementGroup.TooHeavy, qwen27Q3.Placement);
        Assert.Equal(ModelFitLevel.Unsupported, qwen27Q3.Level);

        // Qwen 3.8 27B Q6_K Dense (20.47 GB > 10.5) -> TooHeavy
        var qwen27Q6 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen38-27b-unsloth-q6k"), hw);
        Assert.Equal(ModelPlacementGroup.TooHeavy, qwen27Q6.Placement);
        Assert.Equal(ModelFitLevel.Unsupported, qwen27Q6.Level);

        // Qwen 3.6 35B MoE (19.71 GB > 13.0) -> TooHeavy
        var qwen35 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen36-35b-moe-hauhau-q4"), hw);
        Assert.Equal(ModelPlacementGroup.TooHeavy, qwen35.Placement);
        Assert.Equal(ModelFitLevel.Unsupported, qwen35.Level);

        // Qwen3-Next 80B MoE (28.06 GB > 13.0) -> TooHeavy
        var qwen80 = HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen3-next-80b-instruct-q2xl"), hw);
        Assert.Equal(ModelPlacementGroup.TooHeavy, qwen80.Placement);
        Assert.Equal(ModelFitLevel.Unsupported, qwen80.Level);
    }

    [Fact]
    public void EvaluateModel_HighVramGpus_FitLargeModelsInFullVram()
    {
        var rtx4090 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4090", 24, 64, 1000);
        Assert.Equal(ModelPlacementGroup.FullVram, HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen36-35b-moe-hauhau-q4"), rtx4090).Placement);
        Assert.Equal(ModelPlacementGroup.FullVram, HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen38-27b-unsloth-q6k"), rtx4090).Placement);

        var rtx5090 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 5090", 32, 64, 1000);
        Assert.Equal(ModelPlacementGroup.FullVram, HardwareAdvisor.EvaluateModel(RequireModel("llm-qwen3-next-80b-instruct-q2xl"), rtx5090).Placement);
    }

    [Fact]
    public void EvaluateModel_MediaModels_CheckVramFp8AndBf16Constraints()
    {
        var wanFp8 = RequireModel("video-wan22-fp8-svi");
        var flux3 = RequireModel("photo-flux3-klein");

        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 500);
        var wanOn4080 = HardwareAdvisor.EvaluateModel(wanFp8, rtx4080);
        Assert.Equal(ModelFitLevel.Ideal, wanOn4080.Level);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, wanOn4080.Placement); // 16GB < 24GB uses DynamicVRAM

        var fluxOn4080 = HardwareAdvisor.EvaluateModel(flux3, rtx4080);
        Assert.Equal(ModelFitLevel.Ideal, fluxOn4080.Level);
        Assert.Equal(ModelPlacementGroup.FullVram, fluxOn4080.Placement);

        // RTX 3060 12GB has no native FP8 -> Wan FP8 reports GoodWithOffload (emulation)
        var rtx3060 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 3060", 12, 32, 500);
        var wanOn3060 = HardwareAdvisor.EvaluateModel(wanFp8, rtx3060);
        Assert.Equal(ModelFitLevel.GoodWithOffload, wanOn3060.Level);
        Assert.Contains("FP8", wanOn3060.BadgeText);

        // GTX 1060 6GB fails MinVram for Wan 2.2 FP8 (needs 12 GB) and FLUX 3 (needs 8 GB)
        var gtx1060 = HardwareAdvisor.BuildProfile("NVIDIA GeForce GTX 1060 6GB", 6, 16, 200);
        Assert.Equal(ModelPlacementGroup.TooHeavy, HardwareAdvisor.EvaluateModel(wanFp8, gtx1060).Placement);
        Assert.Equal(ModelPlacementGroup.TooHeavy, HardwareAdvisor.EvaluateModel(flux3, gtx1060).Placement);
    }
}
