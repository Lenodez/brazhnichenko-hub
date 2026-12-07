using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LocalAIHub.Services;

namespace LocalAIHub;

public partial class MainWindow
{
    private readonly RalphPipelineService _pipeline = new();
    private bool _pipelineHybridMode;
    private bool _pipelineQuickStartInitialized;
    private string? _selectedPipelineJobId;
    private string _lastPipelineQueueFingerprint = "";

    private void InitPipeline()
    {
        _pipeline.LogReceived += line =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (PipelineTabView?.PipelineLogBox is null) return;
                PipelineTabView.PipelineLogBox.AppendText(line + Environment.NewLine);
                if (PipelineTabView.PipelineLogBox.Text.Length > 28000)
                    PipelineTabView.PipelineLogBox.Text = PipelineTabView.PipelineLogBox.Text[^20000..];
                PipelineTabView.PipelineLogBox.ScrollToEnd();
            });
        };

        _pipeline.StateChanged += () =>
        {
            Dispatcher.BeginInvoke(RefreshPipelineUi);
        };

        SetPipelineInputMode(hybrid: false);
        RefreshPipelineUi();
    }

    internal void SetPipelineInputMode(bool hybrid)
    {
        _pipelineHybridMode = hybrid;
        if (PipelineTabView is null) return;

        PipelineTabView.PipelineFullModeContainer.Visibility = hybrid ? Visibility.Collapsed : Visibility.Visible;
        PipelineTabView.PipelineHybridModeContainer.Visibility = hybrid ? Visibility.Visible : Visibility.Collapsed;

        PipelineTabView.PipelineModeFullBtn.Style = (Style)FindResource(hybrid ? "DarkButton" : "PrimaryButton");
        PipelineTabView.PipelineModeHybridBtn.Style = (Style)FindResource(hybrid ? "PrimaryButton" : "DarkButton");

        PipelineTabView.PipelineCard1TitleText.Text = hybrid
            ? "Гибридный режим: большая модель проектирует → Хаб кодит локально ($0)"
            : "Новая задача в FIFO-очередь";
        PipelineTabView.PipelineModeHintText.Text = hybrid
            ? "Ничего заполнять вручную не нужно: скопируй 1 стартовый промпт в чат своей большой модели — она проверит MCP, обсудит с тобой ТЗ и сама отправит фичу сюда."
            : "Локальный ПМ создаст .pipeline/SPEC.md и TASKS.md, затем пауза на проверку и автоматическая реализация 2→3→4.";

        if (hybrid)
            RefreshHybridBootstrapPrompt();
    }

    private string BuildHybridBootstrapPrompt()
    {
        string activeFile = _manager.GetActiveLlmFileName() ?? "Qwen4-35B-A3B-Compact.strata";
        string friendly = AiServiceManager.FriendlyLlmName(activeFile);
        return
            "У тебя подключён локальный 4-стадийный конвейер разработки через MCP-сервер `brazhnichenko-hub` " +
            $"(активная локальная модель: {friendly}, стоимость реализации $0/токен).\n\n" +
            "Сделай сейчас 2 шага:\n" +
            "1. Проверь связь с Хабом: вызови MCP-инструменты `get_engine_connection_info` и `get_pipeline_status`.\n" +
            "2. Коротко подтверди мне, что доступ к Brazhnichenko Hub работает (укажи активную модель и состояние очереди) " +
            "и спроси, какой проект/фичу мы делаем и в какую папку (можно указать новую — Git создастся сам).\n\n" +
            "Наш протокол дальнейшей работы:\n" +
            "- Ты выступаешь как Архитектор и Техлид: обсуждаешь со мной задачу, уточняешь детали и составляешь `SPEC.md` " +
            "(архитектура, контракты, граничные случаи, команда тестов) и `TASKS.md` (3–6 атомарных подзадач `- [ ] T1: ...`, " +
            "где чистая логика вынесена в `src/`, а автотесты в `tests/` проходят после каждой подзадачи).\n" +
            "- Сначала покажи мне план на утверждение. Как только я скажу «поехали» — НЕ пиши сам код руками, а отправь задачу " +
            "в локальный конвейер через MCP-инструмент `enqueue_pipeline_task` (передай `repo_path`, `feature_slug`, `spec_markdown`, " +
            "`tasks_markdown` и при необходимости `init_template`: `js` / `dotnet` / `python`). Дальше код, тесты, QA и ревью сделает локальная модель.";
    }

    private void RefreshHybridBootstrapPrompt()
    {
        if (PipelineTabView?.PipelineHybridBootstrapPromptBox is not null)
            PipelineTabView.PipelineHybridBootstrapPromptBox.Text = BuildHybridBootstrapPrompt();
    }

    internal void PipelineCopyHybridBootstrap_Click()
    {
        string text = BuildHybridBootstrapPrompt();
        try { System.Windows.Clipboard.SetText(text); } catch { }
        ShowToast("Стартовый промпт скопирован! Вставь его в чат Antigravity / Claude Code / Cursor / Codex.", "success");
    }

    internal void PipelineToggleGoalHelp_Click()
    {
        if (PipelineTabView?.PipelineGoalHelpCard is null) return;
        bool open = PipelineTabView.PipelineGoalHelpCard.Visibility != Visibility.Visible;
        PipelineTabView.PipelineGoalHelpCard.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void PipelineInsertGoalTemplate_Click()
    {
        if (PipelineTabView?.PipelineGoalBox is null) return;
        const string template =
            "Цель и стек:\n" +
            "- Что создаём и на чём (например: игра / сервис на JS или C#, без внешних библиотек).\n\n" +
            "Ключевые требования:\n" +
            "1. ...\n" +
            "2. ...\n" +
            "3. ...\n\n" +
            "Инварианты и граничные случаи:\n" +
            "- (например: фиксированный шаг 60 Гц для 60/120/144 Гц, валидация входных данных, поведение при ошибках)\n\n" +
            "Тестируемость и ограничения:\n" +
            "- Чистую логику вынести в src/ с юнит-тестами в tests/.\n" +
            "- Не добавлять лишние зависимости и не менять несвязанные файлы.";

        if (string.IsNullOrWhiteSpace(PipelineTabView.PipelineGoalBox.Text))
            PipelineTabView.PipelineGoalBox.Text = template;
        else
            PipelineTabView.PipelineGoalBox.Text = PipelineTabView.PipelineGoalBox.Text.TrimEnd() + "\n\n" + template;

        PipelineTabView.PipelineGoalHelpCard.Visibility = Visibility.Collapsed;
        PipelineTabView.PipelineGoalBox.Focus();
        PipelineTabView.PipelineGoalBox.CaretIndex = PipelineTabView.PipelineGoalBox.Text.Length;
    }

    internal void PipelineCopyCloudSpecPrompt_Click()
    {
        const string prompt =
            "Спроектируй фичу и выдай два отдельных markdown-файла для локального TDD-конвейера:\n\n" +
            "1) SPEC.md — цель, структура файлов, публичные контракты/функции, граничные случаи, инварианты и команда запуска автотестов.\n" +
            "2) TASKS.md — от 3 до 6 атомарных подзадач строго в формате чекбоксов:\n" +
            "- [ ] T1: <реализация первого модуля + юнит-тесты в tests/> (тесты должны проходить с exit 0 после каждой подзадачи)\n" +
            "- [ ] T2: ...\n\n" +
            "Важно: чистую логику/физику выноси в отдельные модули в src/ (без DOM), чтобы её проверяли автотесты. Вот задача:\n" +
            "[ВСТАВЬ СЮДА ОПИСАНИЕ ТВОЕЙ ИДЕИ]";
        try { System.Windows.Clipboard.SetText(prompt); } catch { }
        ShowToast("Промпт для веб-чата (ChatGPT / Claude) скопирован — вставь идею и сохрани SPEC.md + TASKS.md.", "success");
    }

    internal void PipelineNavigateToAgents_Click(string subMode)
    {
        MainTabs.SelectedItem = AgentsTab;
        SetAgentsSubMode(subMode);
        RefreshAgentsAndApiUi();
    }

    internal void PipelineCopyPiInstall_Click()
    {
        try { System.Windows.Clipboard.SetText("npm i -g @mariozechner/pi-coding-agent"); } catch { }
        ShowToast("Команда установки pi скопирована: npm i -g @mariozechner/pi-coding-agent", "success");
    }

    internal void PipelineBrowseFolder_Click(string target)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = target == "spec_dir" ? "Выбери папку с SPEC.md и TASKS.md" : "Выбери рабочую папку проекта"
        };
        if (dlg.ShowDialog(this) != true) return;

        if (target == "spec_dir")
            PipelineTabView.PipelineSpecDirBox.Text = dlg.FolderName;
        else if (target == "hybrid_repo")
            PipelineTabView.PipelineHybridRepoBox.Text = dlg.FolderName;
        else
            PipelineTabView.PipelineRepoBox.Text = dlg.FolderName;
    }

    internal void PipelineEnqueueHybridManual_Click(bool startImmediately)
    {
        try
        {
            string repo = PipelineTabView.PipelineHybridRepoBox.Text.Trim();
            string slug = PipelineTabView.PipelineHybridSlugBox.Text.Trim();
            string specDir = PipelineTabView.PipelineSpecDirBox.Text.Trim();

            var job = RalphPipelineService.EnqueueJob(
                repoPath: repo,
                featureSlug: slug,
                goal: "",
                hybridFromSpec: true,
                externalSpecDir: string.IsNullOrWhiteSpace(specDir) ? null : specDir,
                pauseAfterStage1: false,
                useWorktree: true,
                autoStartEngine: true);

            _selectedPipelineJobId = job.Id;
            RefreshPipelineUi();
            ShowToast($"Гибридная задача «{job.FeatureSlug}» добавлена в очередь.", "success");

            if (startImmediately)
                StartPipelineQueueBackground();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, "error");
            StatusFooterText.Text = ex.Message;
        }
    }

    internal void PipelineEnqueue_Click(bool startImmediately)
    {
        try
        {
            string repo = PipelineTabView.PipelineRepoBox.Text.Trim();
            string slug = PipelineTabView.PipelineSlugBox.Text.Trim();
            string testCmd = PipelineTabView.PipelineTestCmdBox.Text.Trim();
            string goal = PipelineTabView.PipelineGoalBox.Text.Trim();
            string specDir = PipelineTabView.PipelineSpecDirBox.Text.Trim();
            bool pauseStage1 = PipelineTabView.PipelinePauseStage1Check.IsChecked == true;
            bool useWorktree = PipelineTabView.PipelineWorktreeCheck.IsChecked == true;
            bool autoStart = PipelineTabView.PipelineAutoStartCheck.IsChecked == true;
            int maxCycles = 2;
            if (PipelineTabView.PipelineMaxCyclesCombo.SelectedItem is ComboBoxItem ci
                && int.TryParse(ci.Tag?.ToString(), out int parsed))
            {
                maxCycles = parsed;
            }
            string initTemplate = (PipelineTabView.PipelineTemplateCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";

            var job = RalphPipelineService.EnqueueJob(
                repoPath: repo,
                featureSlug: slug,
                goal: goal,
                hybridFromSpec: _pipelineHybridMode,
                externalSpecDir: string.IsNullOrWhiteSpace(specDir) ? null : specDir,
                pauseAfterStage1: pauseStage1,
                useWorktree: useWorktree,
                autoStartEngine: autoStart,
                testCommand: string.IsNullOrWhiteSpace(testCmd) ? null : testCmd,
                maxFixCycles: maxCycles,
                initTemplate: initTemplate);

            _selectedPipelineJobId = job.Id;
            if (!_pipelineHybridMode)
                PipelineTabView.PipelineGoalBox.Clear();

            RefreshPipelineUi();
            ShowToast($"Задача «{job.FeatureSlug}» добавлена в очередь конвейера.", "success");

            if (startImmediately)
                StartPipelineQueueBackground();
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, "error");
            StatusFooterText.Text = ex.Message;
        }
    }

    internal void PipelineStartQueue_Click()
    {
        StartPipelineQueueBackground();
    }

    internal void PipelineStop_Click()
    {
        _pipeline.StopActiveRun();
        ShowToast("Останавливаю активный шаг конвейера…", "info");
    }

    internal void PipelineApproveSelected_Click()
    {
        if (string.IsNullOrWhiteSpace(_selectedPipelineJobId)) return;
        if (_pipeline.ApproveOrResumeJob(_selectedPipelineJobId, resetFixCycles: true))
        {
            ShowToast("Задача утверждена — запускаю Stage 2→3→4.", "success");
            StartPipelineQueueBackground();
        }
    }

    internal void PipelineOpenSelectedArtifact_Click(string fileName)
    {
        var job = GetSelectedPipelineJob();
        if (job is null) return;
        string root = !string.IsNullOrWhiteSpace(job.WorktreePath) ? job.WorktreePath : job.RepoPath;
        string path = Path.Combine(root, ".pipeline", fileName);
        if (!File.Exists(path))
        {
            ShowToast($"Файл {fileName} ещё не создан.", "info");
            return;
        }
        AiServiceManager.OpenExternal(path);
    }

    internal void PipelineOpenSelectedWorktree_Click()
    {
        var job = GetSelectedPipelineJob();
        if (job is null) return;
        string dir = !string.IsNullOrWhiteSpace(job.WorktreePath) ? job.WorktreePath : job.RepoPath;
        if (Directory.Exists(dir))
            AiServiceManager.OpenExternal(dir);
    }

    internal void PipelineCopyMergeCmd_Click()
    {
        var job = GetSelectedPipelineJob();
        if (job is null || string.IsNullOrWhiteSpace(job.Branch)) return;
        string cmd = $"git -C \"{job.RepoPath}\" merge --no-ff {job.Branch}";
        try { System.Windows.Clipboard.SetText(cmd); } catch { }
        ShowToast("Команда git merge скопирована в буфер.", "success");
    }

    internal void PipelineClearLog_Click()
    {
        PipelineTabView?.PipelineLogBox?.Clear();
    }

    internal void PipelineClearFinished_Click()
    {
        int removed = _pipeline.ClearFinishedJobs();
        RefreshPipelineUi();
        if (removed > 0)
            ShowToast($"Очищено завершённых задач: {removed}.", "info");
    }

    private void StartPipelineQueueBackground()
    {
        if (_pipeline.IsRunning)
        {
            ShowToast("Конвейер уже работает.", "info");
            return;
        }

        string activeFile = _manager.GetActiveLlmFileName() ?? "Qwen4-35B-A3B-Compact.strata";
        int port = HubConfig.Current.QwenPort;

        _ = Task.Run(async () =>
        {
            await _pipeline.StartQueueLoopAsync(
                ensureEngineReadyAsync: async (log, ct) =>
                {
                    await _manager.StartServiceAsync("qwen", msg => log(msg));
                },
                defaultModelId: activeFile,
                llmPort: port);
        });
        RefreshPipelineUi();
    }

    private RalphQueueJob? GetSelectedPipelineJob()
    {
        var jobs = RalphPipelineService.LoadQueue();
        if (jobs.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(_selectedPipelineJobId))
        {
            var found = jobs.FirstOrDefault(j => j.Id == _selectedPipelineJobId);
            if (found is not null) return found;
        }
        return jobs.FirstOrDefault(j => j.Id == _pipeline.ActiveJobId)
            ?? jobs.FirstOrDefault(j => j.Status is "RUNNING" or "WAIT_APPROVAL" or "QUEUED" or "NEEDS_HUMAN")
            ?? jobs[^1];
    }

    internal void MaybeRefreshPipelineQueueFromDisk()
    {
        if (PipelineTabView is null)
            return;
        string qPath = RalphPipelineService.GetDefaultQueuePath();
        string fp = File.Exists(qPath) ? File.GetLastWriteTimeUtc(qPath).Ticks.ToString() : "none";
        if (fp != _lastPipelineQueueFingerprint)
        {
            bool hadPrev = !string.IsNullOrEmpty(_lastPipelineQueueFingerprint);
            _lastPipelineQueueFingerprint = fp;
            if (ReferenceEquals(MainTabs.SelectedItem, PipelineTab))
                RefreshPipelineUi();

            if (hadPrev && !_pipeline.IsRunning && PipelineTabView.PipelineAutoRunFromMcpCheck?.IsChecked == true)
            {
                var queued = RalphPipelineService.LoadQueue().FirstOrDefault(j => j.Status == "QUEUED");
                if (queued is not null)
                {
                    _selectedPipelineJobId = queued.Id;
                    ShowToast($"Получена задача «{queued.FeatureSlug}» из MCP — запускаю конвейер!", "success");
                    StartPipelineQueueBackground();
                }
            }
        }
    }

    internal void RefreshPipelineUi()
    {
        if (PipelineTabView is null) return;

        string? piPath = RalphPipelineService.FindPiLauncherPath();
        PipelineTabView.PipelinePiStatusText.Text = piPath is not null ? "● pi готов" : "○ pi не найден";
        PipelineTabView.PipelinePiStatusText.Foreground = (System.Windows.Media.Brush)FindResource(piPath is not null ? "SuccessBrush" : "WarningBrush");

        UpdatePipelineReadinessChecklist(piPath is not null);

        bool running = _pipeline.IsRunning;
        PipelineTabView.PipelineStartQueueBtn.IsEnabled = !running;
        PipelineTabView.PipelineStopBtn.IsEnabled = running;

        var jobs = RalphPipelineService.LoadQueue();
        string qPath = RalphPipelineService.GetDefaultQueuePath();
        _lastPipelineQueueFingerprint = File.Exists(qPath) ? File.GetLastWriteTimeUtc(qPath).Ticks.ToString() : "none";

        var selected = GetSelectedPipelineJob();
        if (selected is not null)
            _selectedPipelineJobId = selected.Id;

        RenderSelectedPipelineJob(selected);
        RenderPipelineQueueList(jobs, selected?.Id);
    }

    private bool? _cachedGitAvailable;

    private bool CheckGitAvailable()
    {
        if (_cachedGitAvailable.HasValue) return _cachedGitAvailable.Value;
        _cachedGitAvailable = RalphPipelineService.IsGitAvailable();
        return _cachedGitAvailable.Value;
    }

    private void UpdatePipelineReadinessChecklist(bool piReady)
    {
        if (PipelineTabView?.PipelineCheckGitText is null) return;

        bool gitReady = CheckGitAvailable();
        string? activeModelFile = _manager.GetActiveLlmFileName();
        bool hasModel = !string.IsNullOrWhiteSpace(activeModelFile);
        string effort = (HubConfig.Current.StrataEffort ?? "medium").Trim().ToLowerInvariant();
        string modelDisplay = hasModel ? AiServiceManager.FriendlyLlmName(activeModelFile!) : "не выбрана";

        int mcpCount = 0;
        try
        {
            mcpCount = AgentHarnessService.GetSupportedHarnesses().Count(h => AgentHarnessService.IsHarnessConnected(h, h.ConfigPath));
        }
        catch { }

        PipelineTabView.PipelineCheckGitText.Text = gitReady ? "● Git готов" : "○ Git не найден";
        PipelineTabView.PipelineCheckGitText.Foreground = (System.Windows.Media.Brush)FindResource(gitReady ? "SuccessBrush" : "DangerBrush");

        PipelineTabView.PipelineCheckPiText.Text = piReady ? "● pi CLI готов" : "○ pi CLI не установлен";
        PipelineTabView.PipelineCheckPiText.Foreground = (System.Windows.Media.Brush)FindResource(piReady ? "SuccessBrush" : "WarningBrush");

        PipelineTabView.PipelineCheckModelText.Text = hasModel
            ? $"● Модель: {modelDisplay} · effort={effort}"
            : "○ Модель не выбрана";
        PipelineTabView.PipelineCheckModelText.Foreground = (System.Windows.Media.Brush)FindResource(hasModel ? "SuccessBrush" : "WarningBrush");

        PipelineTabView.PipelineCheckMcpText.Text = mcpCount > 0
            ? $"● MCP подключён ({mcpCount})"
            : "○ MCP не подключён (опц. для гибрида)";
        PipelineTabView.PipelineCheckMcpText.Foreground = (System.Windows.Media.Brush)FindResource(mcpCount > 0 ? "SuccessBrush" : "TextMutedBrush");

        int readyCore = (gitReady ? 1 : 0) + (piReady ? 1 : 0) + (hasModel ? 1 : 0);
        PipelineTabView.PipelineReadinessSummaryText.Text = readyCore == 3
            ? "  ·  ✓ всё готово к запуску"
            : $"  ·  готово {readyCore}/3 (настрой шаги ниже)";
        PipelineTabView.PipelineReadinessSummaryText.Foreground = (System.Windows.Media.Brush)FindResource(readyCore == 3 ? "SuccessBrush" : "WarningBrush");

        if (!_pipelineQuickStartInitialized)
        {
            _pipelineQuickStartInitialized = true;
            PipelineTabView.PipelineQuickStartExpander.IsExpanded = readyCore < 3;
        }

        if (_pipelineHybridMode)
            RefreshHybridBootstrapPrompt();
    }

    private void RenderSelectedPipelineJob(RalphQueueJob? job)
    {
        if (job is null)
        {
            PipelineTabView.PipelineSelectedTitleText.Text = "Активный конвейер — выбери или добавь задачу";
            PipelineTabView.PipelineSelectedMetaText.Text = "Ветка, текущая подзадача и телеметрия Strata появятся здесь после запуска.";
            PipelineTabView.PipelineSelectedStatusText.Text = "НЕТ ЗАДАЧ";
            PipelineTabView.PipelineSelectedStatusText.Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush");
            PipelineTabView.PipelineApproveResumeBtn.Visibility = Visibility.Collapsed;
            PipelineTabView.PipelineErrorBanner.Visibility = Visibility.Collapsed;
            UpdateStagePill(PipelineTabView.StagePill1, PipelineTabView.StageText1, "SPEC + TASKS", "idle");
            UpdateStagePill(PipelineTabView.StagePill2, PipelineTabView.StageText2, "Очередь 0/0", "idle");
            UpdateStagePill(PipelineTabView.StagePill3, PipelineTabView.StageText3, "Тесты (tests/)", "idle");
            UpdateStagePill(PipelineTabView.StagePill4, PipelineTabView.StageText4, "Read-only аудит", "idle");
            return;
        }

        PipelineTabView.PipelineSelectedTitleText.Text = $"{job.FeatureSlug}  ·  {(job.HybridFromSpec ? "Гибрид (2→4)" : "Полный цикл (1→4)")}";
        string metricsStr = job.LastDecodeTokS > 0
            ? $" · ⚡ {job.LastDecodeTokS:0.0} tok/s · KV {job.LastKvReusePct:0}%"
              + (job.LastMtpAcceptPct.HasValue ? $" · MTP {job.LastMtpAcceptPct:0}%" : "")
            : "";
        string subtaskStr = string.IsNullOrWhiteSpace(job.CurrentSubtask) ? "" : $" · {job.CurrentSubtask}";
        PipelineTabView.PipelineSelectedMetaText.Text =
            $"ветка: {(string.IsNullOrWhiteSpace(job.Branch) ? $"feat/{job.FeatureSlug}" : job.Branch)} · тест: `{job.TestCommand}` · циклы QA: {job.FixCycles}/{job.MaxFixCycles}{metricsStr}{subtaskStr}";

        PipelineTabView.PipelineSelectedStatusText.Text = job.Status;
        PipelineTabView.PipelineSelectedStatusText.Foreground = GetPipelineStatusBrush(job.Status);

        bool canApproveOrResume = job.Status is "WAIT_APPROVAL" or "NEEDS_HUMAN" or "STOPPED" or "FAILED";
        PipelineTabView.PipelineApproveResumeBtn.Visibility = canApproveOrResume ? Visibility.Visible : Visibility.Collapsed;
        PipelineTabView.PipelineApproveResumeBtn.Content = job.Status == "WAIT_APPROVAL"
            ? "✓ Утвердить SPEC и запустить Stage 2→4"
            : "▶ Продолжить с текущей стадии";

        if (!string.IsNullOrWhiteSpace(job.Error))
        {
            PipelineTabView.PipelineErrorBanner.Visibility = Visibility.Visible;
            PipelineTabView.PipelineErrorText.Text = job.Error;
        }
        else
        {
            PipelineTabView.PipelineErrorBanner.Visibility = Visibility.Collapsed;
        }

        int stageOrder = job.Stage switch
        {
            "stage1_pm" => 1,
            "stage2_dev" => 2,
            "stage3_qa" => 3,
            "stage4_review" => 4,
            "done" => 5,
            _ => 0
        };

        string StateFor(int idx)
        {
            if (stageOrder > idx) return "done";
            if (stageOrder == idx)
                return job.Status == "WAIT_APPROVAL" ? "pause" : (job.Status == "RUNNING" ? "active" : "pending");
            return "idle";
        }

        UpdateStagePill(PipelineTabView.StagePill1, PipelineTabView.StageText1,
            job.HybridFromSpec ? "Внешний SPEC" : (stageOrder > 1 ? "✓ SPEC + TASKS" : "SPEC + TASKS"),
            job.HybridFromSpec ? "done" : StateFor(1));
        UpdateStagePill(PipelineTabView.StagePill2, PipelineTabView.StageText2,
            $"Подзадачи {job.TasksCompleted}/{job.TasksTotal}", StateFor(2));
        UpdateStagePill(PipelineTabView.StagePill3, PipelineTabView.StageText3,
            job.FixCycles > 0 ? $"QA · циклов {job.FixCycles}/{job.MaxFixCycles}" : "Тесты (tests/)", StateFor(3));
        UpdateStagePill(PipelineTabView.StagePill4, PipelineTabView.StageText4,
            string.IsNullOrWhiteSpace(job.ReviewVerdict) ? "Read-only аудит" : job.ReviewVerdict, StateFor(4));

        if (string.IsNullOrWhiteSpace(PipelineTabView.PipelineLogBox.Text) && job.History.Count > 0)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var h in job.History)
            {
                string gate = h.TestGatePassed.HasValue ? $" · tests={(h.TestGatePassed.Value ? "PASS" : "FAIL")}" : "";
                string verd = !string.IsNullOrWhiteSpace(h.Verdict) ? $" · {h.Verdict}" : "";
                sb.AppendLine($"[{h.TimestampUtc}] [{job.FeatureSlug}] {h.Stage} · {h.Label}: {h.ElapsedSec:0.0}s · tools={h.ToolCalls} · hmm={h.HmmCount}{gate}{verd}");
            }
            PipelineTabView.PipelineLogBox.Text = sb.ToString();
            PipelineTabView.PipelineLogBox.ScrollToEnd();
        }
    }

    private void UpdateStagePill(Border pill, TextBlock label, string text, string state)
    {
        label.Text = text;
        switch (state)
        {
            case "done":
                pill.Background = (System.Windows.Media.Brush)FindResource("SuccessTintBrush");
                pill.BorderBrush = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                label.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                break;
            case "active":
                pill.Background = (System.Windows.Media.Brush)FindResource("Surface2Brush");
                pill.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush");
                label.Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush");
                break;
            case "pause":
                pill.Background = (System.Windows.Media.Brush)FindResource("Surface2Brush");
                pill.BorderBrush = (System.Windows.Media.Brush)FindResource("WarningBrush");
                label.Foreground = (System.Windows.Media.Brush)FindResource("WarningBrush");
                break;
            default:
                pill.Background = (System.Windows.Media.Brush)FindResource("WellBrush");
                pill.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
                label.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                break;
        }
    }

    private System.Windows.Media.Brush GetPipelineStatusBrush(string status) =>
        (System.Windows.Media.Brush)FindResource(status switch
        {
            "DONE" => "SuccessBrush",
            "RUNNING" => "AccentBrush",
            "WAIT_APPROVAL" or "NEEDS_HUMAN" => "WarningBrush",
            "FAILED" => "DangerBrush",
            _ => "TextMutedBrush"
        });

    private void RenderPipelineQueueList(List<RalphQueueJob> jobs, string? selectedId)
    {
        PipelineTabView.PipelineQueueHeaderText.Text = $"FIFO-очередь и история ({jobs.Count})";
        PipelineTabView.PipelineQueuePanel.Children.Clear();

        if (jobs.Count == 0)
        {
            PipelineTabView.PipelineQueuePanel.Children.Add(new TextBlock
            {
                Text = "Очередь пуста. Добавь задачу выше или отправь её через MCP enqueue_pipeline_task.",
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(2, 4, 2, 4)
            });
            return;
        }

        foreach (var job in jobs)
        {
            bool isSelected = string.Equals(job.Id, selectedId, StringComparison.OrdinalIgnoreCase);
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource(isSelected ? "Surface2Brush" : "WellBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentBrush" : "BorderSubtleBrush"),
                BorderThickness = isSelected ? new Thickness(2, 1, 1, 1) : new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var dock = new DockPanel();

            var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);

            var selectBtn = new System.Windows.Controls.Button
            {
                Content = "Открыть",
                Style = (Style)FindResource("DarkButton"),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
                Margin = new Thickness(0, 0, 5, 0)
            };
            selectBtn.Click += (_, _) =>
            {
                _selectedPipelineJobId = job.Id;
                RefreshPipelineUi();
            };
            actions.Children.Add(selectBtn);

            if (job.Status is "WAIT_APPROVAL" or "NEEDS_HUMAN" or "STOPPED" or "FAILED")
            {
                var resumeBtn = new System.Windows.Controls.Button
                {
                    Content = job.Status == "WAIT_APPROVAL" ? "✓ Утвердить" : "▶ Продолжить",
                    Style = (Style)FindResource("SuccessButton"),
                    Padding = new Thickness(8, 3, 8, 3),
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 5, 0)
                };
                resumeBtn.Click += (_, _) =>
                {
                    _selectedPipelineJobId = job.Id;
                    PipelineApproveSelected_Click();
                };
                actions.Children.Add(resumeBtn);
            }

            if (job.Status == "QUEUED")
            {
                var upBtn = new System.Windows.Controls.Button
                {
                    Content = "↑",
                    Style = (Style)FindResource("DarkButton"),
                    Padding = new Thickness(7, 3, 7, 3),
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 5, 0),
                    ToolTip = "Поднять выше в очереди"
                };
                upBtn.Click += (_, _) => _pipeline.MoveJobUp(job.Id);
                actions.Children.Add(upBtn);
            }

            if (job.Status != "RUNNING")
            {
                var delBtn = new System.Windows.Controls.Button
                {
                    Content = "✕",
                    Style = (Style)FindResource("DarkButton"),
                    Padding = new Thickness(7, 3, 7, 3),
                    FontSize = 11,
                    ToolTip = "Удалить из списка"
                };
                delBtn.Click += (_, _) => _pipeline.RemoveJob(job.Id);
                actions.Children.Add(delBtn);
            }

            dock.Children.Add(actions);

            var info = new StackPanel();
            var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = $"[{job.Status}]",
                FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = GetPipelineStatusBrush(job.Status),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = job.FeatureSlug,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"({job.Stage} · {job.TasksCompleted}/{job.TasksTotal})",
                FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily"),
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            info.Children.Add(titleRow);

            string sub = $"{job.RepoPath}";
            if (job.LastDecodeTokS > 0)
                sub += $" · ⚡ {job.LastDecodeTokS:0.0} tok/s · KV {job.LastKvReusePct:0}%";
            info.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 10, 0)
            });

            dock.Children.Add(info);
            card.Child = dock;
            PipelineTabView.PipelineQueuePanel.Children.Add(card);
        }
    }
}
