using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class GalleryFavoritesStoreTests
{
    [Fact]
    public void ToggleIsFavoriteRemoveAndCount_RoundTripWithPersistence()
    {
        using var _ = new ConfigFileBackupScope(
            GalleryFavoritesStore.StoreFilePath,
            clearForTest: true,
            onBeforeAndAfter: ConfigFileBackupScope.ResetGalleryFavoritesCache);
        using var tmp = new TempDirScope();

        string img1 = tmp.FilePath("frame_01.png");
        string img2 = tmp.FilePath("frame_02.png");

        Assert.Equal(0, GalleryFavoritesStore.Count());
        Assert.False(GalleryFavoritesStore.IsFavorite(null));
        Assert.False(GalleryFavoritesStore.IsFavorite("  "));
        Assert.False(GalleryFavoritesStore.IsFavorite(img1));

        // Toggle ON
        Assert.True(GalleryFavoritesStore.Toggle(img1));
        Assert.True(GalleryFavoritesStore.IsFavorite(img1));
        Assert.True(GalleryFavoritesStore.IsFavorite(img1.ToUpperInvariant())); // case-insensitive
        Assert.Equal(1, GalleryFavoritesStore.Count());

        // Toggle second ON
        Assert.True(GalleryFavoritesStore.Toggle(img2));
        Assert.Equal(2, GalleryFavoritesStore.Count());

        // Reset in-memory cache and verify reload from disk
        ConfigFileBackupScope.ResetGalleryFavoritesCache();
        Assert.Equal(2, GalleryFavoritesStore.Count());
        Assert.True(GalleryFavoritesStore.IsFavorite(img1));
        Assert.True(GalleryFavoritesStore.IsFavorite(img2));

        // Toggle first OFF
        Assert.False(GalleryFavoritesStore.Toggle(img1));
        Assert.False(GalleryFavoritesStore.IsFavorite(img1));
        Assert.Equal(1, GalleryFavoritesStore.Count());

        // Remove second
        Assert.True(GalleryFavoritesStore.Remove(img2));
        Assert.False(GalleryFavoritesStore.Remove(img2)); // already removed
        Assert.Equal(0, GalleryFavoritesStore.Count());
    }

    [Fact]
    public void PruneMissing_RemovesNonExistentFilesAndKeepsExistingFiles()
    {
        using var _ = new ConfigFileBackupScope(
            GalleryFavoritesStore.StoreFilePath,
            clearForTest: true,
            onBeforeAndAfter: ConfigFileBackupScope.ResetGalleryFavoritesCache);
        using var tmp = new TempDirScope();

        string existingFile = tmp.FilePath("exists.png");
        File.WriteAllBytes(existingFile, [1, 2, 3, 4]);
        string missingFile1 = tmp.FilePath("deleted_1.png");
        string missingFile2 = tmp.FilePath("deleted_2.mp4");

        GalleryFavoritesStore.Toggle(existingFile);
        GalleryFavoritesStore.Toggle(missingFile1);
        GalleryFavoritesStore.Toggle(missingFile2);
        Assert.Equal(3, GalleryFavoritesStore.Count());

        int pruned = GalleryFavoritesStore.PruneMissing();
        Assert.Equal(2, pruned);
        Assert.Equal(1, GalleryFavoritesStore.Count());
        Assert.True(GalleryFavoritesStore.IsFavorite(existingFile));
        Assert.False(GalleryFavoritesStore.IsFavorite(missingFile1));
        Assert.False(GalleryFavoritesStore.IsFavorite(missingFile2));

        // Second prune removes nothing
        Assert.Equal(0, GalleryFavoritesStore.PruneMissing());
    }
}
