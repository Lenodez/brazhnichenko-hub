using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class PromptHistoryServiceTests
{
    [Fact]
    public void Record_DeduplicatesCaseInsensitivelyAndSeparatesKinds()
    {
        using var _ = new ConfigFileBackupScope(PromptHistoryService.HistoryFilePath, clearForTest: true);

        PromptHistoryService.Record("photo", "   "); // ignored
        PromptHistoryService.Record("photo", "Golden hour mountain lake");
        Thread.Sleep(20);
        PromptHistoryService.Record("photo", "Cyberpunk Tokyo rain");
        Thread.Sleep(20);
        // Re-recording first prompt with different casing & spaces should deduplicate and bump it to top
        PromptHistoryService.Record("photo", "  golden hour mountain lake  ");
        PromptHistoryService.Record("video", "Golden hour mountain lake");

        var photoItems = PromptHistoryService.Load("photo");
        Assert.Equal(2, photoItems.Count);
        Assert.Equal("golden hour mountain lake", photoItems[0].Text);
        Assert.Equal("Cyberpunk Tokyo rain", photoItems[1].Text);

        var videoItems = PromptHistoryService.Load("video");
        var videoItem = Assert.Single(videoItems);
        Assert.Equal("Golden hour mountain lake", videoItem.Text);
    }

    [Fact]
    public void ToggleFavorite_SortsFavoritesFirstAndUpdatesState()
    {
        using var _ = new ConfigFileBackupScope(PromptHistoryService.HistoryFilePath, clearForTest: true);

        PromptHistoryService.Record("photo", "Older favorite prompt");
        Thread.Sleep(20);
        PromptHistoryService.Record("photo", "Newer normal prompt");

        Assert.False(PromptHistoryService.IsFavorite("photo", "Older favorite prompt"));

        bool toggledOn = PromptHistoryService.ToggleFavorite("photo", "Older favorite prompt");
        Assert.True(toggledOn);
        Assert.True(PromptHistoryService.IsFavorite("photo", "older favorite prompt"));

        // Even though "Newer normal prompt" is recorded again after toggle, favorite stays first
        Thread.Sleep(20);
        PromptHistoryService.Record("photo", "Newer normal prompt");

        var items = PromptHistoryService.Load("photo");
        Assert.Equal(2, items.Count);
        Assert.Equal("Older favorite prompt", items[0].Text);
        Assert.True(items[0].IsFavorite);
        Assert.Equal("Newer normal prompt", items[1].Text);
        Assert.False(items[1].IsFavorite);

        // Toggling a brand-new prompt directly adds it as favorite
        Assert.True(PromptHistoryService.ToggleFavorite("photo", "Brand new fav"));
        Assert.True(PromptHistoryService.IsFavorite("photo", "Brand new fav"));

        // Toggling off clears favorite flag
        Assert.False(PromptHistoryService.ToggleFavorite("photo", "Older favorite prompt"));
        Assert.False(PromptHistoryService.IsFavorite("photo", "Older favorite prompt"));
    }

    [Fact]
    public void Remove_DeletesOnlyMatchingKindAndPrompt()
    {
        using var _ = new ConfigFileBackupScope(PromptHistoryService.HistoryFilePath, clearForTest: true);

        PromptHistoryService.Record("photo", "Shared prompt");
        PromptHistoryService.Record("video", "Shared prompt");

        PromptHistoryService.Remove("photo", "SHARED PROMPT");

        Assert.Empty(PromptHistoryService.Load("photo"));
        Assert.Single(PromptHistoryService.Load("video"));
    }

    [Fact]
    public void PrunePerKind_CapsAtFortyAndPreservesFavorites()
    {
        using var _ = new ConfigFileBackupScope(PromptHistoryService.HistoryFilePath, clearForTest: true);

        // Add 3 favorites first
        PromptHistoryService.ToggleFavorite("photo", "Fav 1");
        PromptHistoryService.ToggleFavorite("photo", "Fav 2");
        PromptHistoryService.ToggleFavorite("photo", "Fav 3");

        // Add 45 non-favorites -> total should be pruned to 40 (3 favorites + 37 non-favorites)
        for (int i = 1; i <= 45; i++)
        {
            PromptHistoryService.Record("photo", $"Prompt #{i:D2}");
        }

        var items = PromptHistoryService.Load("photo");
        Assert.Equal(40, items.Count);
        Assert.Equal(3, items.Count(x => x.IsFavorite));
        Assert.Contains(items, x => x.Text == "Fav 1" && x.IsFavorite);
        Assert.Contains(items, x => x.Text == "Fav 2" && x.IsFavorite);
        Assert.Contains(items, x => x.Text == "Fav 3" && x.IsFavorite);
    }
}
