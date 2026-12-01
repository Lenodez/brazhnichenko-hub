using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class StudioPresetServiceTests
{
    [Fact]
    public void Load_BuiltInPhotoPresets_ContainsExpectedDefaults()
    {
        using var _ = new ConfigFileBackupScope(StudioPresetService.PresetsFilePath, clearForTest: true);

        var presets = StudioPresetService.Load("photo");

        Assert.Equal(3, presets.Count);
        Assert.All(presets, p =>
        {
            Assert.True(p.IsBuiltIn);
            Assert.Equal("photo", p.Kind);
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.False(string.IsNullOrWhiteSpace(p.Size));
        });
        Assert.Contains(presets, p => p.Engine == "flux3");
        Assert.Contains(presets, p => p.Engine == "zimage");
        Assert.Contains(presets, p => p.Engine == "qwen21");
    }

    [Fact]
    public void Load_BuiltInVideoPresets_ContainsExpectedDefaults()
    {
        using var _ = new ConfigFileBackupScope(StudioPresetService.PresetsFilePath, clearForTest: true);

        var presets = StudioPresetService.Load("video");

        Assert.Equal(3, presets.Count);
        Assert.All(presets, p =>
        {
            Assert.True(p.IsBuiltIn);
            Assert.Equal("video", p.Kind);
            Assert.True(p.DurationSec > 0);
        });
        Assert.Contains(presets, p => p.Engine == "wan14b_fp8" && p.Size == "832x480");
        Assert.Contains(presets, p => p.Engine == "wan14b_fp8" && p.Size == "480x832");
        Assert.Contains(presets, p => p.Engine == "ltx25");
    }

    [Fact]
    public void SaveCustom_UpsertAndDeleteCustom_RoundTripsCleanly()
    {
        using var _ = new ConfigFileBackupScope(StudioPresetService.PresetsFilePath, clearForTest: true);

        // Save new custom video preset
        StudioPresetService.SaveCustom(new StudioPreset
        {
            Name = "  Мой Пресет  ",
            Kind = "video",
            Engine = "wan14b_fp8",
            Size = "832x480",
            DurationSec = 6,
            LoraHigh = "anime_high.safetensors",
            LoraHighStrength = 0.9,
            LoraLow = "anime_low.safetensors",
            LoraLowStrength = 0.5,
            IsBuiltIn = true // Service must force IsBuiltIn = false for custom presets
        });

        var loaded = StudioPresetService.Load("video");
        Assert.Equal(4, loaded.Count);
        var custom = Assert.Single(loaded, p => !p.IsBuiltIn);
        Assert.Equal("Мой Пресет", custom.Name);
        Assert.Equal(6, custom.DurationSec);
        Assert.Equal("anime_high.safetensors", custom.LoraHigh);
        Assert.Equal(0.9, custom.LoraHighStrength, precision: 3);
        Assert.Equal("anime_low.safetensors", custom.LoraLow);
        Assert.Equal(0.5, custom.LoraLowStrength, precision: 3);

        // Photo list should NOT contain the video custom preset
        Assert.Equal(3, StudioPresetService.Load("photo").Count);

        // Upsert (case-insensitive name match) updates in-place without duplicating
        StudioPresetService.SaveCustom(new StudioPreset
        {
            Name = "мой пресет",
            Kind = "video",
            Engine = "ltx25",
            Size = "1280x720",
            DurationSec = 8
        });

        loaded = StudioPresetService.Load("video");
        Assert.Equal(4, loaded.Count);
        custom = Assert.Single(loaded, p => !p.IsBuiltIn);
        Assert.Equal("ltx25", custom.Engine);
        Assert.Equal("1280x720", custom.Size);
        Assert.Equal(8, custom.DurationSec);

        // Delete custom preset (case-insensitive)
        StudioPresetService.DeleteCustom("video", "МОЙ ПРЕСЕТ");
        loaded = StudioPresetService.Load("video");
        Assert.Equal(3, loaded.Count);
        Assert.All(loaded, p => Assert.True(p.IsBuiltIn));
    }

    [Fact]
    public void DeleteCustom_NeverRemovesBuiltInPresets()
    {
        using var _ = new ConfigFileBackupScope(StudioPresetService.PresetsFilePath, clearForTest: true);

        var builtInsBefore = StudioPresetService.Load("photo");
        string firstBuiltInName = builtInsBefore[0].Name;

        StudioPresetService.DeleteCustom("photo", firstBuiltInName);

        var builtInsAfter = StudioPresetService.Load("photo");
        Assert.Equal(builtInsBefore.Count, builtInsAfter.Count);
        Assert.Contains(builtInsAfter, p => p.Name == firstBuiltInName && p.IsBuiltIn);
    }
}
