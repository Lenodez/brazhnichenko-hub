using System.IO;
using LocalAIHub.Services;
using Xunit;

namespace LocalAIHub.Tests;

public sealed class PersonalAssistantAndVulkanTests : IDisposable
{
    private readonly string _tempDir;

    public PersonalAssistantAndVulkanTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LocalAIHub_Tests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // ===================== 1. AssistantNotesService =====================

    [Fact]
    public void NotesService_SaveListSearchUpdateDelete_WorksWithObsidianFrontmatter()
    {
        string notesDir = Path.Combine(_tempDir, "Notes");
        var now = new DateTime(2026, 11, 25, 17, 15, 0, DateTimeKind.Local);

        var n1 = AssistantNotesService.SaveNote(
            "Идея для ролика про Intel Arc",
            "- Показать скорость **35 tok/s** на Qwen3-4B\n- Проверить диктовку Whisper",
            ["видео", "Intel-Arc"],
            notesDirOverride: notesDir,
            nowOverride: now);

        Assert.True(File.Exists(n1.FilePath));
        Assert.StartsWith("2026-11-25_17-15_ideya-dlya-rolika", n1.FileName);
        Assert.EndsWith(".md", n1.FileName);
        Assert.Contains("title: \"Идея для ролика про Intel Arc\"", n1.RawMarkdown);
        Assert.Contains("source: brazhnichenko-hub-assistant", n1.RawMarkdown);
        Assert.Contains("видео", n1.Tags);
        Assert.Contains("intel-arc", n1.Tags);

        // Saving duplicate timestamp + title creates _2.md instead of overwriting
        var n2 = AssistantNotesService.SaveNote(
            "Идея для ролика про Intel Arc",
            "Второй дубль",
            ["дубль"],
            notesDirOverride: notesDir,
            nowOverride: now);
        Assert.NotEqual(n1.FilePath, n2.FilePath);
        Assert.EndsWith("_2.md", n2.FileName);

        // List & search & tag filter
        var all = AssistantNotesService.ListNotes(notesDirOverride: notesDir);
        Assert.Equal(2, all.Count);

        var byTag = AssistantNotesService.ListNotes(tagFilter: "#видео", notesDirOverride: notesDir);
        Assert.Single(byTag);
        Assert.Equal(n1.FilePath, byTag[0].FilePath);

        var byQuery = AssistantNotesService.ListNotes(searchQuery: "Whisper", notesDirOverride: notesDir);
        Assert.Single(byQuery);
        Assert.Equal(n1.FilePath, byQuery[0].FilePath);

        // Update & Delete
        var updated = AssistantNotesService.UpdateNote(n1.FilePath, n1.RawMarkdown + "\n- Добавлен пункт", notesDirOverride: notesDir);
        Assert.Contains("Добавлен пункт", updated.BodyMarkdown);

        Assert.True(AssistantNotesService.DeleteNote(n2.FilePath, notesDirOverride: notesDir));
        Assert.Single(AssistantNotesService.ListNotes(notesDirOverride: notesDir));
    }

    [Fact]
    public void NotesService_BlocksPathTraversalAndNonMarkdownOutsideSandbox()
    {
        string notesDir = Path.Combine(_tempDir, "Notes");
        Directory.CreateDirectory(notesDir);

        string outsideMd = Path.Combine(_tempDir, "secret.md");
        string traversal = Path.Combine(notesDir, "..", "secret.md");
        string exeInside = Path.Combine(notesDir, "script.bat");

        Assert.False(AssistantNotesService.IsPathInsideNotesDir(outsideMd, notesDir));
        Assert.False(AssistantNotesService.IsPathInsideNotesDir(traversal, notesDir));
        Assert.False(AssistantNotesService.IsPathInsideNotesDir(exeInside, notesDir));
        Assert.Throws<UnauthorizedAccessException>(() =>
            AssistantNotesService.UpdateNote(traversal, "hacked", notesDirOverride: notesDir));
    }

    // ===================== 2. AssistantReminderService =====================

    [Theory]
    [InlineData("напомни через 20 минут выключить духовку", 20, "Выключить духовку")]
    [InlineData("Напомни мне через полчаса позвонить маме", 30, "Позвонить маме")]
    [InlineData("поставь таймер на 1 час 15 мин проверить рендер", 75, "Проверить рендер")]
    [InlineData("remind me in 45 minutes check the build", 45, "Check the build")]
    public void ReminderService_ParsesRelativeDurations(string phrase, int expectedMinutes, string expectedText)
    {
        var now = new DateTime(2026, 11, 25, 14, 0, 0, DateTimeKind.Local);
        bool ok = AssistantReminderService.TryParseReminderTime(phrase, now, out var fireAt, out var text);

        Assert.True(ok);
        Assert.Equal(now.AddMinutes(expectedMinutes), fireAt);
        Assert.Equal(expectedText, text);
    }

    [Fact]
    public void ReminderService_ParsesAbsoluteTimeTodayAndTomorrow()
    {
        var now = new DateTime(2026, 11, 25, 16, 0, 0, DateTimeKind.Local);

        Assert.True(AssistantReminderService.TryParseReminderTime("напомни в 18:30 созвон с командой", now, out var t1, out var msg1));
        Assert.Equal(new DateTime(2026, 11, 25, 18, 30, 0, DateTimeKind.Local), t1);
        Assert.Equal("Созвон с командой", msg1);

        // Already passed today -> rolls over to tomorrow
        Assert.True(AssistantReminderService.TryParseReminderTime("напомни в 9:15 оплатить сервер", now, out var t2, out var msg2));
        Assert.Equal(new DateTime(2026, 11, 26, 9, 15, 0, DateTimeKind.Local), t2);
        Assert.Equal("Оплатить сервер", msg2);
    }

    [Fact]
    public void ReminderService_PersistsFiresAndCancelsReminders()
    {
        string store = Path.Combine(_tempDir, "reminders.json");
        var now = new DateTime(2026, 11, 25, 14, 0, 0, DateTimeKind.Local);

        using (var svc = new AssistantReminderService(store))
        {
            var r1 = svc.AddReminder("Проверить чайник", now.AddMinutes(5));
            var r2 = svc.AddReminder("Отменить этот", now.AddMinutes(30));
            Assert.Equal(2, svc.GetActiveReminders().Count);
            Assert.True(svc.CancelReminder(r2.Id));
            Assert.Single(svc.GetActiveReminders());
            Assert.Equal(r1.Id, svc.GetActiveReminders()[0].Id);
        }

        // Reload from disk and trigger due reminder
        using (var svc2 = new AssistantReminderService(store))
        {
            AssistantReminderItem? fired = null;
            svc2.ReminderTriggered += item => fired = item;

            Assert.Empty(svc2.PollDueReminders(now.AddMinutes(4)));
            var due = svc2.PollDueReminders(now.AddMinutes(6));
            Assert.Single(due);
            Assert.NotNull(fired);
            Assert.Equal("Проверить чайник", fired!.Text);
            Assert.Empty(svc2.GetActiveReminders());
        }
    }

    // ===================== 3. AssistantActionRouter =====================

    [Fact]
    public void ActionRouter_ClassifiesSafeWhitelistedIntents()
    {
        var now = new DateTime(2026, 11, 25, 15, 0, 0, DateTimeKind.Local);

        var note = AssistantActionRouter.RouteUserInput("Сделай заметку: купить SSD на 2ТБ #покупки", now);
        Assert.Equal(AssistantIntentKind.SaveNote, note.Kind);
        Assert.Contains("купить SSD", note.ExtractedPayload);

        var rem = AssistantActionRouter.RouteUserInput("Напомни через 10 минут отправить отчёт", now);
        Assert.Equal(AssistantIntentKind.SetReminder, rem.Kind);
        Assert.Equal(now.AddMinutes(10), rem.ReminderFireAt);
        Assert.Equal("Отправить отчёт", rem.ExtractedPayload);

        var web = AssistantActionRouter.RouteUserInput("Найди в интернете актуальный курс доллара", now);
        Assert.Equal(AssistantIntentKind.WebSearch, web.Kind);
        Assert.Equal("актуальный курс доллара", web.ExtractedPayload);

        var chat = AssistantActionRouter.RouteUserInput("Объясни ошибку на экране", now);
        Assert.Equal(AssistantIntentKind.ChatOrScreen, chat.Kind);
    }

    [Fact]
    public void ActionRouter_HandlesPoliteConversationalVoiceCommands()
    {
        var now = new DateTime(2026, 11, 25, 17, 12, 0, DateTimeKind.Local);

        // Exact Whisper dictation reported on live laptop test!
        var note = AssistantActionRouter.RouteUserInput("Можешь, пожалуйста, написать заметку, я пишу эту заметку из и и.", now);
        Assert.Equal(AssistantIntentKind.SaveNote, note.Kind);
        Assert.Equal("я пишу эту заметку из и и.", note.ExtractedPayload);

        var note2 = AssistantActionRouter.RouteUserInput("Привет, слушай, можешь создать новую заметку про покупку кофе", now);
        Assert.Equal(AssistantIntentKind.SaveNote, note2.Kind);
        Assert.Equal("покупку кофе", note2.ExtractedPayload);

        var rem = AssistantActionRouter.RouteUserInput("Привет, можешь напомнить мне через 15 минут выключить плиту", now);
        Assert.Equal(AssistantIntentKind.SetReminder, rem.Kind);
        Assert.Equal(now.AddMinutes(15), rem.ReminderFireAt);
        Assert.Equal("Выключить плиту", rem.ExtractedPayload);

        var web = AssistantActionRouter.RouteUserInput("Слушай, можешь пожалуйста найти в интернете погоду в Москве", now);
        Assert.Equal(AssistantIntentKind.WebSearch, web.Kind);
        Assert.Equal("погоду в Москве", web.ExtractedPayload);
    }

    [Fact]
    public void ActionRouter_ExtractsSafeLlmActionTagAndBlocksUnsafeActions()
    {
        var (clean1, act1) = AssistantActionRouter.ExtractLlmAction(
            "Готово, сохранил заметку!\n<hub_action>{\"action\":\"save_note\",\"title\":\"Тест\",\"content\":\"Текст заметки\",\"tags\":[\"тест\"]}</hub_action>");
        Assert.Equal("Готово, сохранил заметку!", clean1);
        Assert.NotNull(act1);
        Assert.Equal("save_note", act1!.Action);
        Assert.Equal("Тест", act1.Title);

        var (clean2, act2) = AssistantActionRouter.ExtractLlmAction(
            "Поставил таймер.\n<hub_action>{\"action\":\"set_reminder\",\"minutes\":25,\"text\":\"Проверить почту\"}</hub_action>");
        Assert.Equal("Поставил таймер.", clean2);
        Assert.NotNull(act2);
        Assert.Equal("set_reminder", act2!.Action);
        Assert.Equal(25, act2.ReminderMinutes);

        // Unsafe action outside whitelist MUST be ignored
        var (_, blocked) = AssistantActionRouter.ExtractLlmAction(
            "Ок <hub_action>{\"action\":\"run_shell\",\"command\":\"rm -rf /\"}</hub_action>");
        Assert.Null(blocked);
    }

    [Fact]
    public void ActionRouter_ParsesStructuredNoteJsonAndFallsBackSafely()
    {
        string llmWithThink = """
            <think>Formatting user note cleanly.</think>
            ```json
            {"title":"План теста ноутбука","content":"- Проверить Vulkan 35 tok/s\n- Сохранить заметку","tags":["тест","arc"]}
            ```
            """;

        var parsed = AssistantActionRouter.ParseStructuredNoteOrFallback(llmWithThink, "сырой текст");
        Assert.Equal("План теста ноутбука", parsed.Title);
        Assert.Contains("Vulkan 35 tok/s", parsed.BodyMarkdown);
        Assert.Contains("arc", parsed.Tags);

        var fb = AssistantActionRouter.ParseStructuredNoteOrFallback("not json at all", "Список покупок: молоко, кофе #дом");
        Assert.Equal("Список покупок", fb.Title);
        Assert.Contains("Молоко", fb.BodyMarkdown);
        Assert.Contains("дом", fb.Tags);
    }

    // ===================== 4. Intel Arc & AMD Windows Vulkan =====================

    [Fact]
    public void WindowsVulkanSupport_EstimatesVramAndSelectsVulkanRuntime()
    {
        // Lunar Lake Intel Arc 140V (128 MB carveout, 32 GB UMA RAM -> 16384 MiB shared GPU budget)
        int arc140vMiB = AiServiceManager.EstimateWindowsVulkanGpuVramMiB("Intel(R) Arc(TM) 140V GPU (16GB)", 134_217_728L, 31.6);
        Assert.InRange(arc140vMiB, 15800, 16500);

        // Discrete Intel Arc B580 (12 GB dedicated)
        int arcB580MiB = AiServiceManager.EstimateWindowsVulkanGpuVramMiB("Intel(R) Arc(TM) B580 Graphics", 12L * 1024 * 1024 * 1024, 32.0);
        Assert.Equal(12288, arcB580MiB);

        var hwArc = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 16, 32, 200);
        Assert.True(hwArc.IsVulkanGpu);
        Assert.False(RuntimeInstaller.IsNvidiaGpu(hwArc));
        Assert.Contains("Vulkan", hwArc.OverallTierSummaryRu);

        var qwen4b = ModelCatalog.FindById("llm-qwen3-4b-instruct");
        if (qwen4b is not null)
        {
            var fit = HardwareAdvisor.EvaluateModel(qwen4b, hwArc);
            Assert.Equal(ModelPlacementGroup.FullVram, fit.Placement);
            Assert.Equal(ModelFitLevel.Ideal, fit.Level);
            Assert.Contains("VULKAN", fit.BadgeText);
        }

        ResolvedReleaseAsset[] winAssets =
        [
            new("llama-b12722-bin-win-cuda-13.5-x64.zip", "https://example/cuda13.zip", 200_000_000),
            new("cudart-llama-bin-win-cuda-13.5-x64.zip", "https://example/cudart13.zip", 400_000_000),
            new("llama-b12722-bin-win-cuda-12.4-x64.zip", "https://example/cuda12.zip", 200_000_000),
            new("cudart-llama-bin-win-cuda-12.4-x64.zip", "https://example/cudart12.zip", 400_000_000),
            new("llama-b12722-bin-win-vulkan-x64.zip", "https://example/vulkan.zip", 48_000_000),
        ];

        var arcPlan = RuntimeInstaller.SelectWindowsLlamaPlan("b12722", winAssets, hwArc);
        Assert.NotNull(arcPlan);
        Assert.Single(arcPlan!.Assets);
        Assert.Contains("vulkan-x64.zip", arcPlan.Assets[0].Name);

        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 400);
        var nvPlan = RuntimeInstaller.SelectWindowsLlamaPlan("b12722", winAssets, rtx4080);
        Assert.NotNull(nvPlan);
        Assert.Equal(2, nvPlan!.Assets.Count);
        Assert.Contains("cuda-12.4", nvPlan.Assets[0].Name);
    }

    // ===================== 5. Recommended Context & HF Top Hardware Filter =====================

    [Fact]
    public void HardwareAdvisor_EstimatesRecommendedContextAndFiltersHfReposBySpecs()
    {
        var arc140v = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 18, 32, 200);
        var rtx5090 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 5090", 32, 64, 500);
        var smallGpu = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4060", 8, 16, 200);

        // Recommended context scales cleanly with free VRAM/RAM
        var (ctxArc4b, badgeArc4b) = HardwareAdvisor.EstimateRecommendedContext(2.33, isMoe: false, arc140v, ModelPlacementGroup.FullVram);
        Assert.Equal(32768, ctxArc4b);
        Assert.Equal("CTX ~32K", badgeArc4b);

        var (ctx5090, badge5090) = HardwareAdvisor.EstimateRecommendedContext(5.0, isMoe: false, rtx5090, ModelPlacementGroup.FullVram);
        Assert.Equal(131072, ctx5090);
        Assert.Equal("CTX ~128K", badge5090);

        var (ctxSwap, badgeSwap) = HardwareAdvisor.EstimateRecommendedContext(45.0, isMoe: false, smallGpu, ModelPlacementGroup.TooHeavy);
        Assert.Equal(0, ctxSwap);
        Assert.Equal("", badgeSwap);

        // HF Repo parameter parsing + hardware filtering
        var fit8b = HardwareAdvisor.EstimateHfRepoFit("unsloth/Qwen3-8B-GGUF", arc140v);
        Assert.True(fit8b.FitsOnHardware);
        Assert.Equal(0, fit8b.SortPriority); // Full GPU!
        Assert.Equal(8.0, fit8b.EstimatedParamsB);

        var fit30bMoe = HardwareAdvisor.EstimateHfRepoFit("unsloth/Qwen3-30B-A3B-GGUF", arc140v);
        Assert.True(fit30bMoe.FitsOnHardware);
        Assert.Equal(1, fit30bMoe.SortPriority); // MoE + RAM

        var fit70bOnLaptop = HardwareAdvisor.EstimateHfRepoFit("bartowski/Llama-3.3-70B-Instruct-GGUF", arc140v);
        Assert.False(fit70bOnLaptop.FitsOnHardware);
        Assert.Equal(3, fit70bOnLaptop.SortPriority);

        var fit70bOn5090 = HardwareAdvisor.EstimateHfRepoFit("bartowski/Llama-3.3-70B-Instruct-GGUF", rtx5090);
        Assert.True(fit70bOn5090.FitsOnHardware);
    }

    [Fact]
    public void HardwareAdvisor_StandaloneMmprojInheritsParentPlacementAndVisionCatalogExpanded()
    {
        var arc140v = HardwareAdvisor.BuildProfile("Intel(R) Arc(TM) 140V GPU (16GB)", 18, 32, 200);
        var rtx4080 = HardwareAdvisor.BuildProfile("NVIDIA GeForce RTX 4080", 16, 32, 400);

        var mmproj35b = ModelCatalog.FindById("llm-qwen36-35b-hauhau-vision-mmproj");
        Assert.NotNull(mmproj35b);
        Assert.Equal("llm-qwen36-35b-moe-hauhau-q4", mmproj35b!.ParentModelId);

        // Parent Qwen 3.6 35B is 19.71 GB -> Yellow (VramPlusRam), so its 0.84 GB mmproj MUST also be Yellow, NEVER Green!
        var fitOnArc = HardwareAdvisor.EvaluateModel(mmproj35b, arc140v);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, fitOnArc.Placement);
        Assert.Contains("Qwen 3.6 35B", fitOnArc.ReasonRu);

        var fitOn4080 = HardwareAdvisor.EvaluateModel(mmproj35b, rtx4080);
        Assert.Equal(ModelPlacementGroup.VramPlusRam, fitOn4080.Placement);

        // Expanded Vision & Assistant curated catalog
        int visionCount = ModelCatalog.All.Count(m => m.Category == "text" && m.HasVision);
        int assistantCount = ModelCatalog.All.Count(m => m.Category == "text" && m.IsAssistantRecommended);
        Assert.True(visionCount >= 8, $"Expected >= 8 Vision models, got {visionCount}");
        Assert.True(assistantCount >= 7, $"Expected >= 7 Assistant models, got {assistantCount}");
    }

    [Fact]
    public void MatchMmprojPath_NeverPairsForeignOrTextOnlyModelWithWrongMmproj()
    {
        string[] mmprojs = [@"D:\LocalAI\LLM\models\mmproj-gemma-3-12b-it-F16.gguf"];

        // Exact bug from laptop: Qwen3-4B (text-only) MUST NOT match Gemma 3 12B's mmproj!
        Assert.Null(AiServiceManager.MatchMmprojPath("Qwen3-4B-Instruct-2507-Q4_K_M.gguf", mmprojs));
        // Gemma 3 4B must NOT match Gemma 3 12B's mmproj either
        Assert.Null(AiServiceManager.MatchMmprojPath("gemma-3-4b-it-Q4_K_M.gguf", mmprojs));
        // Gemma 3 12B DOES match its own mmproj!
        Assert.Equal(mmprojs[0], AiServiceManager.MatchMmprojPath("gemma-3-12b-it-Q4_K_M.gguf", mmprojs));

        string[] qwenVlMmprojs = [@"D:\LocalAI\LLM\models\mmproj-Qwen3-VL-4B-Instruct-F16.gguf"];
        // Qwen3-4B text-only must NOT match Qwen3-VL-4B mmproj
        Assert.Null(AiServiceManager.MatchMmprojPath("Qwen3-4B-Instruct-2507-Q4_K_M.gguf", qwenVlMmprojs));
        // Qwen3-VL-4B DOES match its own mmproj
        Assert.Equal(qwenVlMmprojs[0], AiServiceManager.MatchMmprojPath("Qwen3-VL-4B-Instruct-Q4_K_M.gguf", qwenVlMmprojs));
    }

    [Fact]
    public void ActionRouter_SkipsWebSearchForSmallTalkAndScreenQueries()
    {
        // Casual greetings / small talk MUST NOT trigger web search even with Web checked
        Assert.False(AssistantActionRouter.ShouldRunWebSearch("как ты поживаешь", AssistantIntentKind.ChatOrScreen, webCheckboxEnabled: true));
        Assert.False(AssistantActionRouter.ShouldRunWebSearch("Привет, как дела?", AssistantIntentKind.ChatOrScreen, webCheckboxEnabled: true));
        Assert.False(AssistantActionRouter.ShouldRunWebSearch("что видишь на экране", AssistantIntentKind.ChatOrScreen, webCheckboxEnabled: true));
        Assert.False(AssistantActionRouter.ShouldRunWebSearch("Переведи этот текст на английский", AssistantIntentKind.ChatOrScreen, webCheckboxEnabled: true));

        // Real factual / live queries DO trigger web search
        Assert.True(AssistantActionRouter.ShouldRunWebSearch("какая сегодня погода в Москве", AssistantIntentKind.ChatOrScreen, webCheckboxEnabled: true));
        Assert.True(AssistantActionRouter.ShouldRunWebSearch("курс доллара сегодня", AssistantIntentKind.ChatOrScreen, webCheckboxEnabled: true));
        // Explicit web search triggers even if checkbox is off
        Assert.True(AssistantActionRouter.ShouldRunWebSearch("погода в Питере", AssistantIntentKind.WebSearch, webCheckboxEnabled: false));
    }

    [Fact]
    public async Task PreloadLlmModelAsync_ReturnsNoModelGracefullyWhenEmptyRoot()
    {
        string tmpRoot = Path.Combine(Path.GetTempPath(), "LocalAIHub_PreloadTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpRoot);
        string prevRoot = HubConfig.Current.LlmRoot;
        try
        {
            HubConfig.Current.LlmRoot = tmpRoot;
            var mgr = new AiServiceManager();
            var res = await mgr.PreloadLlmModelAsync(null);
            Assert.False(res.IsReady);
            Assert.Equal("no_model", res.Status);
            Assert.False(mgr.IsLlmStarting);
        }
        finally
        {
            HubConfig.Current.LlmRoot = prevRoot;
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }
}
