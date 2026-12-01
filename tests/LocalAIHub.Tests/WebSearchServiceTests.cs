using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public class WebSearchServiceTests
{
    [Fact]
    public void BuildSmartSearchQuery_StripsRussianConversationalNoise()
    {
        string q = DesktopWebSearchService.BuildSmartSearchQuery(
            "Какие есть преимущества у inkling 2 mini sq 15? как у неё с бенчмарками?");
        Assert.DoesNotContain("Какие", q, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("есть", q, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("inkling", q, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sq", q, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("15", q, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("бенчмарками", q, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildSmartSearchQuery_MergesFollowUpRefinementWithPreviousTurn()
    {
        string prev = "Какие есть преимущества у inkling 2 mini sq 15? как у неё с бенчмарками?";
        string cur = "Это MOE модель такая, поищи получше";
        string merged = DesktopWebSearchService.BuildSmartSearchQuery(cur, prev);

        Assert.Contains("inkling", merged, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mini", merged, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MOE", merged, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("получше", merged, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("поищи", merged, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildTechEnglishQuery_TranslatesRussianTechTermsAlongsideModelName()
    {
        string smart = "преимущества inkling 2 mini sq 15 бенчмарками";
        string en = DesktopWebSearchService.BuildTechEnglishQuery(smart);

        Assert.Contains("inkling 2 mini sq 15", en, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("benchmarks", en, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExtractModelOrEntityQuery_ExtractsCleanModelNameForHfAndGithub()
    {
        string entity = DesktopWebSearchService.ExtractModelOrEntityQuery("inkling 2 mini sq 15 MOE модель преимущества бенчмарками");
        Assert.Equal("inkling 2 mini", entity, ignoreCase: true);

        string qwen = DesktopWebSearchService.ExtractModelOrEntityQuery("Qwen3.8-Flash-Next Coder benchmarks tok/s");
        Assert.Contains("Qwen3.8-Flash-Next", qwen, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IsTechOrAiQuery_DistinguishesAiTechFromGeneralWeather()
    {
        Assert.True(DesktopWebSearchService.IsTechOrAiQuery("inkling 2 mini sq 15 MoE benchmarks"));
        Assert.True(DesktopWebSearchService.IsTechOrAiQuery("Qwen 3.6 35B GGUF VRAM"));
        Assert.False(DesktopWebSearchService.IsTechOrAiQuery("погода Москва завтра"));
    }

    [Fact]
    public void ExtractCleanMarkdownExcerpt_StripsFrontmatterAndPrioritizesBenchmarks()
    {
        string md = """
            ---
            license: apache-2.0
            base_model: thinkingmachines/Inkling-2-Mini
            ---
            # Inkling-2-Mini Strata Packs
            Native SQ-15 quantization for 16 GB GPUs with DFlash 2 and Vision.
            | Pack | Size | MMLU-Pro | GPQA | Speed |
            | --- | --- | --- | --- | --- |
            | SQ-15 | 14.35 GB | 78.4% | 64.1% | 58 tok/s |
            """;

        string excerpt = DesktopWebSearchService.ExtractCleanMarkdownExcerpt(md, 600);
        Assert.DoesNotContain("base_model:", excerpt);
        Assert.Contains("SQ-15", excerpt);
        Assert.Contains("78.4%", excerpt);
    }
}
