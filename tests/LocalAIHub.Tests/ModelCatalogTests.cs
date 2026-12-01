using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class ModelCatalogTests
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.Ordinal) { "text", "photo", "video" };
    private static readonly HashSet<string> ValidTargetRoots = new(StringComparer.Ordinal) { "llm_models", "comfy_models" };

    [Fact]
    public void AllModels_HaveValidNonEmptyMetadataAndFiles()
    {
        Assert.NotEmpty(ModelCatalog.All);

        foreach (var model in ModelCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(model.Id), "Model Id must not be empty");
            Assert.Contains(model.Category, ValidCategories);
            Assert.False(string.IsNullOrWhiteSpace(model.Name), $"Model {model.Id} Name is empty");
            Assert.False(string.IsNullOrWhiteSpace(model.ShortTag), $"Model {model.Id} ShortTag is empty");
            Assert.False(string.IsNullOrWhiteSpace(model.SummaryRu), $"Model {model.Id} SummaryRu is empty");
            Assert.False(string.IsNullOrWhiteSpace(model.WhyChooseRu), $"Model {model.Id} WhyChooseRu is empty");

            Assert.True(model.MinVramGB > 0, $"Model {model.Id} MinVramGB must be > 0");
            Assert.True(model.IdealVramGB >= model.MinVramGB, $"Model {model.Id} IdealVramGB < MinVramGB");
            Assert.True(model.MinRamGB > 0, $"Model {model.Id} MinRamGB must be > 0");
            Assert.True(model.IdealRamGB >= model.MinRamGB, $"Model {model.Id} IdealRamGB < MinRamGB");
            Assert.True(model.TotalSizeGB > 0, $"Model {model.Id} TotalSizeGB must be > 0");

            Assert.NotNull(model.Files);
            Assert.NotEmpty(model.Files);

            foreach (var file in model.Files)
            {
                Assert.False(string.IsNullOrWhiteSpace(file.RepoId), $"Model {model.Id} has empty RepoId");
                Assert.Contains("/", file.RepoId);
                Assert.False(string.IsNullOrWhiteSpace(file.RemotePath), $"Model {model.Id} has empty RemotePath");
                Assert.Contains(file.TargetRoot, ValidTargetRoots);
                Assert.False(string.IsNullOrWhiteSpace(file.RelativeDest), $"Model {model.Id} has empty RelativeDest");
                Assert.True(file.SizeGB > 0, $"Model {model.Id} file {file.RelativeDest} has non-positive SizeGB");
            }
        }
    }

    [Fact]
    public void AllModels_HaveNoDuplicateIds()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in ModelCatalog.All)
        {
            Assert.True(seen.Add(model.Id), $"Duplicate catalog model ID detected: {model.Id}");
        }
    }

    [Fact]
    public void AssistantSpec_IsPresentAndValid()
    {
        Assert.NotNull(ModelCatalog.AssistantSpec);
        Assert.Equal(ModelCatalog.AssistantModelId, ModelCatalog.AssistantSpec.Id);
        Assert.Equal("text", ModelCatalog.AssistantSpec.Category);
        Assert.NotEmpty(ModelCatalog.AssistantSpec.Files);
        Assert.Contains(ModelCatalog.All, m => m.Id == ModelCatalog.AssistantModelId);
        Assert.Same(ModelCatalog.AssistantSpec, ModelCatalog.FindById(ModelCatalog.AssistantModelId));
    }

    [Fact]
    public void FindById_FindsCaseInsensitiveAndReturnsNullForUnknown()
    {
        var flux = ModelCatalog.FindById("photo-flux3-klein");
        Assert.NotNull(flux);
        Assert.Equal("photo", flux!.Category);

        var upper = ModelCatalog.FindById("PHOTO-FLUX3-KLEIN");
        Assert.NotNull(upper);
        Assert.Equal(flux.Id, upper!.Id);

        Assert.Null(ModelCatalog.FindById("non-existent-model-id"));
        Assert.Null(ModelCatalog.FindById(""));
    }

    [Theory]
    [InlineData("wan14b_fp8", "video")]
    [InlineData("wan14b", "video")]
    [InlineData("wan14b_q6", "video")]
    [InlineData("ltx25", "video")]
    [InlineData("LTX25", "video")]
    [InlineData("flux3", "photo")]
    [InlineData("zimage", "photo")]
    [InlineData("qwen21", "photo")]
    [InlineData("upscale", "photo")]
    public void EngineTagToCatalogCategory_MapsEnginesCorrectly(string engineTag, string expectedCategory)
    {
        Assert.Equal(expectedCategory, ModelCatalog.EngineTagToCatalogCategory(engineTag));
    }
}
