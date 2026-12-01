using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class LocalVoiceServiceTests
{
    [Fact]
    public void CleanWhisperOutput_StripsBlankAudioAndLogs()
    {
        string raw = "whisper_init_from_file: loading\n[BLANK_AUDIO]\n  Привет, мир!  \nКак дела? \n";
        string cleaned = LocalVoiceService.CleanWhisperOutput(raw);
        Assert.Equal("Привет, мир! Как дела?", cleaned);
    }

    [Fact]
    public void GetAvailableTtsVoices_AlwaysIncludesBuiltInWindowsOfflineVoices()
    {
        var voices = LocalVoiceService.GetAvailableTtsVoices();
        Assert.True(voices.Count >= 3);
        Assert.Contains(voices, v => v.Engine == "sapi" && v.Id == "sapi:ru-male");
        Assert.Contains(voices, v => v.Engine == "sapi" && v.Id == "sapi:ru-female");
    }

    [Fact]
    public void GetStatus_ReturnsValidObjectWithoutThrowing()
    {
        var st = LocalVoiceService.GetStatus();
        Assert.NotNull(st);
    }
}
