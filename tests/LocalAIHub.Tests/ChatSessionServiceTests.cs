using System.IO;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

[Collection("ConfigDirSequential")]
public sealed class ChatSessionServiceTests : IDisposable
{
    private readonly ConfigFileBackupScope _sessionsScope = new(ChatSessionService.SessionsFilePath, clearForTest: true);
    private readonly ConfigFileBackupScope _legacyScope = new(ChatSessionService.LegacyHistoryFilePath, clearForTest: true);
    private readonly TempDirScope _tmp = new("ChatSessionTests");

    public void Dispose()
    {
        _sessionsScope.Dispose();
        _legacyScope.Dispose();
        _tmp.Dispose();
    }

    [Fact]
    public void LoadAll_CreatesDefaultSessionWhenEmpty()
    {
        var sessions = ChatSessionService.LoadAll();
        Assert.Single(sessions);
        Assert.Equal("default", sessions[0].PersonaId);
        Assert.Equal("Новый чат", sessions[0].Title);
    }

    [Fact]
    public void SaveAllAndLoadAll_RoundTripsMultipleSessionsAndMessages()
    {
        var s1 = ChatSessionService.CreateNew("coder");
        s1.Title = "Отладка WPF";
        s1.Temperature = 0.3;
        s1.Messages.Add(new ChatMessageRecord { Role = "user", Content = "Привет", ImagePath = "C:\\test.png" });
        s1.Messages.Add(new ChatMessageRecord { Role = "assistant", Content = "Готово", Reasoning = "Подумал" });

        var s2 = ChatSessionService.CreateNew("director");
        s2.Title = "Сценарий ролика";
        s2.UpdatedAtUtc = DateTime.UtcNow.AddMinutes(5);

        ChatSessionService.SaveAll([s1, s2]);
        var loaded = ChatSessionService.LoadAll();

        Assert.Equal(2, loaded.Count);
        Assert.Equal("Сценарий ролика", loaded[0].Title);
        Assert.Equal("Отладка WPF", loaded[1].Title);
        Assert.Equal("coder", loaded[1].PersonaId);
        Assert.Equal(2, loaded[1].Messages.Count);
        Assert.Equal("C:\\test.png", loaded[1].Messages[0].ImagePath);
        Assert.Equal("Подумал", loaded[1].Messages[1].Reasoning);
    }

    [Fact]
    public void FilterSessions_MatchesTitleAndMessageContent()
    {
        var s1 = ChatSessionService.CreateNew();
        s1.Title = "Рецепт борща";
        var s2 = ChatSessionService.CreateNew();
        s2.Title = "Другой чат";
        s2.Messages.Add(new ChatMessageRecord { Role = "user", Content = "Как настроить ComfyUI LoRA?" });

        var byTitle = ChatSessionService.FilterSessions([s1, s2], "борщ");
        var byBody = ChatSessionService.FilterSessions([s1, s2], "ComfyUI");

        Assert.Single(byTitle);
        Assert.Equal(s1.Id, byTitle[0].Id);
        Assert.Single(byBody);
        Assert.Equal(s2.Id, byBody[0].Id);
    }

    [Fact]
    public void AutoTitleFromPrompt_TruncatesAndNormalizesWhitespace()
    {
        string shortTitle = ChatSessionService.AutoTitleFromPrompt("  Привет   мир  ");
        string longTitle = ChatSessionService.AutoTitleFromPrompt(new string('A', 60));

        Assert.Equal("Привет мир", shortTitle);
        Assert.True(longTitle.Length <= 42);
        Assert.EndsWith("…", longTitle);
    }

    [Fact]
    public void BuildImageDataUrl_ReturnsBase64DataUrlForPng()
    {
        string img = _tmp.FilePath("sample.png");
        File.WriteAllBytes(img, [0x89, 0x50, 0x4E, 0x47]);

        string? url = ChatSessionService.BuildImageDataUrl(img);
        Assert.NotNull(url);
        Assert.StartsWith("data:image/png;base64,", url);
    }
}
