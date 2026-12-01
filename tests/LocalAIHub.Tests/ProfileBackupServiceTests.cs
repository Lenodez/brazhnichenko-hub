using System.IO;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class ProfileBackupServiceTests : IDisposable
{
    private readonly ConfigFileBackupScope _cfgScope = new(HubConfig.ConfigFilePath, clearForTest: false, onBeforeAndAfter: HubConfig.Reload);
    private readonly ConfigFileBackupScope _sessionsScope = new(ChatSessionService.SessionsFilePath, clearForTest: true);
    private readonly TempDirScope _tmp = new("ProfileBackupTests");

    public void Dispose()
    {
        _sessionsScope.Dispose();
        _cfgScope.Dispose();
        _tmp.Dispose();
    }

    [Fact]
    public void ExportAndImportProfileZip_RoundTripsSessionsAndConfig()
    {
        var session = ChatSessionService.CreateNew("coder");
        session.Title = "Backup Test Session";
        ChatSessionService.SaveAll([session]);

        HubConfig.Current.LlmIdleUnloadMinutes = 15;
        HubConfig.Save();

        string zipPath = _tmp.FilePath("hub_backup.zip");
        var manifest = ProfileBackupService.ExportProfileZip(zipPath, "4.1.0");
        Assert.True(File.Exists(zipPath));
        Assert.Contains("config.json", manifest.IncludedFiles);
        Assert.Contains("chat_sessions.json", manifest.IncludedFiles);

        // Mutate state, then restore from zip
        HubConfig.Current.LlmIdleUnloadMinutes = 0;
        HubConfig.Save();
        ChatSessionService.SaveAll([ChatSessionService.CreateNew("default")]);

        var restored = ProfileBackupService.ImportProfileZip(zipPath);
        Assert.True(restored.RestoredFileCount >= 2);
        Assert.Equal(15, HubConfig.Current.LlmIdleUnloadMinutes);

        var loadedSessions = ChatSessionService.LoadAll();
        Assert.Contains(loadedSessions, s => s.Title == "Backup Test Session");
    }

    [Fact]
    public void ImportProfileZip_ThrowsOnNonExistentFile()
    {
        Assert.Throws<FileNotFoundException>(() => ProfileBackupService.ImportProfileZip(_tmp.FilePath("missing.zip")));
    }

    [Fact]
    public void TestProcessIsolation_RedirectsConfigDirAwayFromLiveUserProfile()
    {
        string tempRoot = Path.GetFullPath(Path.GetTempPath());
        Assert.StartsWith(tempRoot, Path.GetFullPath(HubConfig.ConfigDir), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExportProfileZip_IncludesRealGalleryFavoritesQueueAndReminders()
    {
        string favPath = Path.Combine(HubConfig.ConfigDir, "gallery-favorites.json");
        string queuePath = Path.Combine(HubConfig.ConfigDir, "generation-queue.json");
        string remPath = Path.Combine(HubConfig.ConfigDir, "assistant-reminders.json");
        File.WriteAllText(favPath, "[\"img1.png\"]");
        File.WriteAllText(queuePath, "[]");
        File.WriteAllText(remPath, "[]");

        try
        {
            string zipPath = _tmp.FilePath("full_profile.zip");
            var manifest = ProfileBackupService.ExportProfileZip(zipPath, "5.4.3");
            Assert.Contains("gallery-favorites.json", manifest.IncludedFiles);
            Assert.Contains("generation-queue.json", manifest.IncludedFiles);
            Assert.Contains("assistant-reminders.json", manifest.IncludedFiles);
        }
        finally
        {
            try { File.Delete(favPath); } catch { }
            try { File.Delete(queuePath); } catch { }
            try { File.Delete(remPath); } catch { }
        }
    }

    [Fact]
    public void AssistantReminderService_PicksUpExternalMcpWritesWithoutClobbering()
    {
        string store = _tmp.FilePath("reminders.json");
        using var appInstance = new AssistantReminderService(store);
        appInstance.AddReminder("From App", DateTime.Now.AddMinutes(30));

        // Simulate external LocalAIHub.Mcp.exe process adding another reminder to the same file
        Thread.Sleep(25);
        using (var mcpInstance = new AssistantReminderService(store))
        {
            mcpInstance.AddReminder("From MCP", DateTime.Now.AddMinutes(45));
        }

        // App instance must see BOTH reminders when reading or adding another!
        var active = appInstance.GetActiveReminders();
        Assert.Equal(2, active.Count);
        Assert.Contains(active, r => r.Text == "From App");
        Assert.Contains(active, r => r.Text == "From MCP");
    }
}
