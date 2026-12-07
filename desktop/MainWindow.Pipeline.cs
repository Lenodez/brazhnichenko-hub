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

        PipelineTabView.PipelineGoalPanel.Visibility = hybrid ? Visibility.Collapsed : Visibility.Visible;
        PipelineTabView.PipelineHybridPanel.Visibility = hybrid ? Visibility.Visible : Visibility.Collapsed;
        PipelineTabView.PipelinePauseStage1Check.Visibility = hybrid ? Visibility.Collapsed : Visibility.Visible;

        PipelineTabView.PipelineModeFullBtn.Style = (Style)FindResource(hybrid ? "DarkButton" : "PrimaryButton");
        PipelineTabView.PipelineModeHybridBtn.Style = (Style)FindResource(hybrid ? "PrimaryButton" : "DarkButton");

        PipelineTabView.PipelineModeHintText.Text = hybrid
            ? "Гибридный режим: пропустит Stage 1 и сразу запустит Stage 2 (TDD) → Stage 3 (QA) → Stage 4 (Review) по готовым SPEC.md и TASKS.md."
            : "Режим 1: локальный ПМ создаст .pipeline/SPEC.md и TASKS.md, затем пауза на проверку и автоматическая реализация 2→3→4.";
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

    internal void PipelineBrowseFolder_Click(bool isSpecDir)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = isSpecDir ? "Выбери папку с SPEC.md и TASKS.md" : "Выбери git-репозиторий проекта"
        };
        if (dlg.ShowDialog(this) != true) return;

        if (isSpecDir)
            PipelineTabView.PipelineSpecDirBox.Text = dlg.FolderName;
        else
            PipelineTabView.PipelineRepoBox.Text = dlg.FolderName;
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
        if (PipelineTabView is null || !ReferenceEquals(MainTabs.SelectedItem, PipelineTab))
            return;
        string qPath = RalphPipelineService.GetDefaultQueuePath();
        string fp = File.Exists(qPath) ? File.GetLastWriteTimeUtc(qPath).Ticks.ToString() : "none";
        if (fp != _lastPipelineQueueFingerprint)
        {
            _lastPipelineQueueFingerprint = fp;
            RefreshPipelineUi();
        }
    }

    internal void RefreshPipelineUi()
    {
        if (PipelineTabView is null) return;

        string? piPath = RalphPipelineService.FindPiLauncherPath();
        PipelineTabView.PipelinePiStatusText.Text = piPath is not null ? "● pi готов" : "○ pi не найден";
        PipelineTabView.PipelinePiStatusText.Foreground = (System.Windows.Media.Brush)FindResource(piPath is not null ? "SuccessBrush" : "WarningBrush");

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
