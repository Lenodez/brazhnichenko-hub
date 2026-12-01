using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class HubKnowledgeBaseTests
{
    private static List<KnowledgeChunk> BuildSampleCorpus()
    {
        var hw = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16.0, 32.0, 120.0);
        return HubKnowledgeBase.BuildLiveKnowledgeBase(hw, hfConnected: true, hfUser: "tester");
    }

    [Theory]
    [InlineData("какие текстовые модели поддерживают картинки в чате? ну из тех что я могу к себе поставить", "chat-vision-mmproj-guide")]
    [InlineData("image input is not supported provide the mmproj ошибка 500", "chat-vision-mmproj-guide")]
    [InlineData("как создать новый диалог и сменить персону в локальном чате", "chat2-features-guide")]
    [InlineData("как нарисовать маску inpainting или сравнить до и после и сетку 2x2", "studio-pro-features-guide")]
    [InlineData("как вернуть промпт и seed из галереи в студию", "gallery-features-guide")]
    [InlineData("как включить микрофон whisper и озвучить видео через tts piper", "voice-stt-tts-guide")]
    [InlineData("как настроить авто-выгрузку vram при простое и сделать бэкап профиля zip", "system-gpu-backup-updates-guide")]
    [InlineData("где посмотреть crash.log и как сменить сервер обновлений", "system-gpu-backup-updates-guide")]
    [InlineData("qwen ходит по кругу и повторяется", "troubleshoot-qwen-loop")]
    public void Retrieve_FindsExpectedGuideInTop3(string query, string expectedChunkId)
    {
        var corpus = BuildSampleCorpus();
        var hits = HubKnowledgeBase.Retrieve(query, corpus, topK: 4);

        Assert.Contains(hits, h => h.Chunk.Id == expectedChunkId);
    }

    [Fact]
    public void ModelCatalog_IncludesVisionModelsWithMmproj()
    {
        var qwenVl = ModelCatalog.FindById("llm-qwen25-vl-7b-vision");
        var gemmaVl = ModelCatalog.FindById("llm-gemma3-12b-vision");
        var qwen36Mmproj = ModelCatalog.FindById("llm-qwen36-35b-hauhau-vision-mmproj");

        Assert.NotNull(qwenVl);
        Assert.NotNull(gemmaVl);
        Assert.NotNull(qwen36Mmproj);
        Assert.Contains(qwenVl!.Files, f => f.RelativeDest.Contains("mmproj", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(gemmaVl!.Files, f => f.RelativeDest.Contains("mmproj", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(qwen36Mmproj!.Files, f => f.RelativeDest.Contains("mmproj", StringComparison.OrdinalIgnoreCase));
    }
}
