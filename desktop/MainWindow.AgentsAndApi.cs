using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LocalAIHub.Services;
using Forms = System.Windows.Forms;
using MediaBrush = System.Windows.Media.Brush;

namespace LocalAIHub;

public partial class MainWindow
{
    private string _agentsSubMode = "subagent";          // "subagent" | "engine"
    private string _agentsScriptMode = "markdown";       // "markdown" | "python"
    private string _engineSnippetTarget = "openai";      // "openai" | "claude_code" | "codex_cli" | "cline_opencode"
    private string? _activeModelHarnessGuideId;
    private int _activeModelHarnessRecCtx = 32768;
    private bool _suppressAgentsControlSync;
    private static readonly HttpClient EnginePingHttp = new() { Timeout = TimeSpan.FromSeconds(4) };

    private void InitAgentsAndApi()
    {
        SetAgentsSubMode("subagent");
        SetAgentsDelegationScriptMode("markdown");
        SetEngineSnippetTarget("openai");
        RefreshAgentsAndApiUi();
    }

    internal void SetAgentsSubMode(string mode)
    {
        _agentsSubMode = mode == "engine" ? "engine" : "subagent";
        var primary = (Style)FindResource("PrimaryButton");
        var dark = (Style)FindResource("DarkButton");

        AgentsAndApiTabView.AgentsModeSubagentBtn.Style = _agentsSubMode == "subagent" ? primary : dark;
        AgentsAndApiTabView.AgentsModeEngineBtn.Style = _agentsSubMode == "engine" ? primary : dark;
        AgentsAndApiTabView.AgentsSubagentView.Visibility = _agentsSubMode == "subagent" ? Visibility.Visible : Visibility.Collapsed;
        AgentsAndApiTabView.AgentsPureEngineView.Visibility = _agentsSubMode == "engine" ? Visibility.Visible : Visibility.Collapsed;

        RefreshAgentsAndApiUi();
    }

    internal void SetAgentsDelegationScriptMode(string mode)
    {
        _agentsScriptMode = mode == "python" ? "python" : "markdown";
        var primary = (Style)FindResource("PrimaryButton");
        var dark = (Style)FindResource("DarkButton");

        AgentsAndApiTabView.AgentsScriptMdBtn.Style = _agentsScriptMode == "markdown" ? primary : dark;
        AgentsAndApiTabView.AgentsScriptPyBtn.Style = _agentsScriptMode == "python" ? primary : dark;
        RefreshAgentsDelegationPreview();
    }

    internal void SetEngineSnippetTarget(string target)
    {
        _engineSnippetTarget = target is "claude_code" or "codex_cli" or "cline_opencode" or "freehand" ? target : "openai";
        var primary = (Style)FindResource("PrimaryButton");
        var dark = (Style)FindResource("DarkButton");

        AgentsAndApiTabView.EngineSnipOpenAiBtn.Style = _engineSnippetTarget == "openai" ? primary : dark;
        AgentsAndApiTabView.EngineSnipClaudeBtn.Style = _engineSnippetTarget == "claude_code" ? primary : dark;
        AgentsAndApiTabView.EngineSnipCodexBtn.Style = _engineSnippetTarget == "codex_cli" ? primary : dark;
        AgentsAndApiTabView.EngineSnipClineBtn.Style = _engineSnippetTarget == "cline_opencode" ? primary : dark;
        AgentsAndApiTabView.EngineSnipFreeHandBtn.Style = _engineSnippetTarget == "freehand" ? primary : dark;
        RefreshEngineSnippetsPreview();
    }

    internal void RefreshAgentsAndApiUi()
    {
        if (AgentsAndApiTabView is null) return;

        string mcpExe = AgentHarnessService.ResolveMcpExePath();
        bool mcpExists = File.Exists(mcpExe);
        AgentsAndApiTabView.AgentsMcpPathText.Text = mcpExists
            ? mcpExe
            : $"{mcpExe}  (будет создан при сборке/установке)";

        RenderHarnessCards(mcpExe);
        RenderModelHarnessCards();
        SyncPureEngineCombos();
        RefreshAgentsDelegationPreview();
        RefreshEngineSnippetsPreview();
        if (!string.IsNullOrWhiteSpace(_activeModelHarnessGuideId))
            ShowModelHarnessGuide(_activeModelHarnessGuideId);

        int port = HubConfig.Current.QwenPort;
        AgentsAndApiTabView.EngineOpenAiUrlText.Text = $"http://127.0.0.1:{port}/v1";
        AgentsAndApiTabView.EngineAnthropicUrlText.Text = $"http://127.0.0.1:{port}";
        AgentsAndApiTabView.EngineCliFlagText.Text = "LocalAIHub.exe --engine-only";

        _suppressAgentsControlSync = true;
        try
        {
            AgentsAndApiTabView.EngineOpenBrowserCheck.IsChecked = HubConfig.Current.EngineOpenWebUiOnStart;
            AgentsAndApiTabView.EngineAntiLoopCheck.IsChecked = HubConfig.Current.StrataAntiLoop;
            AgentsAndApiTabView.EngineQwen4LoopCheck.IsChecked = HubConfig.Current.StrataQwen4Loop;
        }
        finally
        {
            _suppressAgentsControlSync = false;
        }
    }

    private void RenderHarnessCards(string mcpExe)
    {
        var statuses = AgentHarnessService.GetHarnessStatuses(mcpExe);
        AgentsAndApiTabView.AgentsTop5HarnessesPanel.Children.Clear();
        AgentsAndApiTabView.AgentsBonusHarnessesPanel.Children.Clear();

        foreach (var st in statuses)
        {
            var card = BuildHarnessCard(st, mcpExe);
            if (st.Harness.Category == "top5")
                AgentsAndApiTabView.AgentsTop5HarnessesPanel.Children.Add(card);
            else
                AgentsAndApiTabView.AgentsBonusHarnessesPanel.Children.Add(card);
        }
    }

    private Border BuildHarnessCard(HarnessStatus st, string mcpExe)
    {
        var h = st.Harness;

        var surfaceBrush = (MediaBrush)FindResource("Surface2Brush");
        var borderBrush = st.IsConnected
            ? (MediaBrush)FindResource("SuccessBrush")
            : (MediaBrush)FindResource("BorderDefaultBrush");
        var textPrimary = (MediaBrush)FindResource("TextPrimaryBrush");
        var textSecondary = (MediaBrush)FindResource("TextSecondaryBrush");
        var textMuted = (MediaBrush)FindResource("TextMutedBrush");
        var monoFont = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily");

        MediaBrush pillBg = st.IsConnected
            ? (MediaBrush)FindResource("SuccessTintBrush")
            : st.IsDetected
                ? (MediaBrush)FindResource("AccentTintBrush")
                : (MediaBrush)FindResource("Surface1Brush");
        MediaBrush pillFg = st.IsConnected
            ? (MediaBrush)FindResource("SuccessBrush")
            : st.IsDetected
                ? (MediaBrush)FindResource("AccentBrush")
                : textMuted;

        var card = new Border
        {
            Background = surfaceBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 6)
        };

        var dock = new DockPanel { LastChildFill = true };

        var rightStack = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(rightStack, Dock.Right);

        var statusPill = new Border
        {
            Background = pillBg,
            BorderBrush = pillFg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = st.StatusText,
                FontSize = 10.5,
                FontFamily = monoFont,
                FontWeight = FontWeights.SemiBold,
                Foreground = pillFg
            }
        };
        rightStack.Children.Add(statusPill);

        var toggleBtn = new System.Windows.Controls.Button
        {
            Content = st.IsConnected ? "Отключить" : "Подключить MCP",
            Style = (Style)FindResource(st.IsConnected ? "DangerButton" : "PrimaryButton"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 6, 0)
        };
        toggleBtn.Click += (_, _) =>
        {
            try
            {
                var (ok, msg) = st.IsConnected
                    ? AgentHarnessService.DisconnectHarnessMcp(h.Id)
                    : AgentHarnessService.ConnectHarnessMcp(h.Id, overrideMcpExe: mcpExe);
                string uiMsg = ok && !st.IsConnected
                    ? $"{msg} · Перезапусти {h.Name}, чтобы подхватились MCP-инструменты."
                    : msg;
                StatusFooterText.Text = uiMsg;
                ShowToast(uiMsg, !ok ? "warn" : (st.IsConnected ? "info" : "success"));
                RefreshAgentsAndApiUi();
            }
            catch (Exception ex)
            {
                StatusFooterText.Text = $"Ошибка MCP ({h.Name}): {ex.Message}";
                ShowToast($"Ошибка ({h.Name}): {ex.Message}", "warn");
            }
        };
        rightStack.Children.Add(toggleBtn);

        var copyBtn = new System.Windows.Controls.Button
        {
            Content = "Копировать",
            Style = (Style)FindResource("DarkButton"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 11.5,
            ToolTip = $"Скопировать конфиг / CLI-команду для {h.Name}"
        };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                System.Windows.Clipboard.SetText(h.CliSnippet);
                ShowToast($"Конфиг для {h.Name} скопирован в буфер", "success");
            }
            catch (Exception ex)
            {
                ShowToast($"Не удалось скопировать: {ex.Message}", "warn");
            }
        };
        rightStack.Children.Add(copyBtn);

        dock.Children.Add(rightStack);

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = h.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = textPrimary
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = h.DescriptionRu,
            FontSize = 11.5,
            Foreground = textSecondary,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = h.ConfigPath,
            FontSize = 10.5,
            FontFamily = monoFont,
            Foreground = textMuted,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        dock.Children.Add(leftStack);
        card.Child = dock;
        return card;
    }

    private void RenderModelHarnessCards()
    {
        if (AgentsAndApiTabView?.EngineModelHarnessesPanel is null) return;
        var statuses = AgentHarnessService.GetModelHarnessStatuses();
        AgentsAndApiTabView.EngineModelHarnessesPanel.Children.Clear();
        foreach (var st in statuses)
            AgentsAndApiTabView.EngineModelHarnessesPanel.Children.Add(BuildModelHarnessCard(st));
    }

    private Border BuildModelHarnessCard(ModelHarnessStatus st)
    {
        var h = st.Harness;
        var surfaceBrush = (MediaBrush)FindResource("Surface2Brush");
        var borderBrush = st.IsConnected
            ? (MediaBrush)FindResource("SuccessBrush")
            : (MediaBrush)FindResource("BorderDefaultBrush");
        var textPrimary = (MediaBrush)FindResource("TextPrimaryBrush");
        var textSecondary = (MediaBrush)FindResource("TextSecondaryBrush");
        var textMuted = (MediaBrush)FindResource("TextMutedBrush");
        var monoFont = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily");

        MediaBrush pillBg = st.IsConnected
            ? (MediaBrush)FindResource("SuccessTintBrush")
            : st.IsDetected
                ? (MediaBrush)FindResource("AccentTintBrush")
                : (MediaBrush)FindResource("Surface1Brush");
        MediaBrush pillFg = st.IsConnected
            ? (MediaBrush)FindResource("SuccessBrush")
            : st.IsDetected
                ? (MediaBrush)FindResource("AccentBrush")
                : textMuted;

        var card = new Border
        {
            Background = surfaceBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 6)
        };

        var dock = new DockPanel { LastChildFill = true };

        var rightStack = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(rightStack, Dock.Right);

        rightStack.Children.Add(new Border
        {
            Background = pillBg,
            BorderBrush = pillFg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = st.StatusText,
                FontSize = 10.5,
                FontFamily = monoFont,
                FontWeight = FontWeights.SemiBold,
                Foreground = pillFg
            }
        });

        var connectBtn = new System.Windows.Controls.Button
        {
            Content = st.IsConnected ? "Обновить модель" : "Подключить модель",
            Style = (Style)FindResource("PrimaryButton"),
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 6, 0)
        };
        connectBtn.Click += (_, _) =>
        {
            try
            {
                var hw = GetActiveCatalogHardware();
                string activeFile = _manager.GetActiveLlmFileName();
                int recCtx = AgentHarnessService.ComputeRecommendedHarnessContext(hw, activeFile, GetLiveEngineMaxContext());
                var (ok, msg) = AgentHarnessService.ConnectModelHarness(
                    h.Id,
                    HubConfig.Current.QwenPort,
                    activeFile,
                    recCtx);
                StatusFooterText.Text = msg;
                ShowToast(msg, ok ? "success" : "warn");
                if (ok) ShowModelHarnessGuide(h.Id);
                RenderModelHarnessCards();
            }
            catch (Exception ex)
            {
                StatusFooterText.Text = $"Ошибка подключения ({h.Name}): {ex.Message}";
                ShowToast($"Ошибка ({h.Name}): {ex.Message}", "warn");
            }
        };
        rightStack.Children.Add(connectBtn);

        if (st.IsConnected)
        {
            var disconnectBtn = new System.Windows.Controls.Button
            {
                Content = "Отключить",
                Style = (Style)FindResource("DangerButton"),
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 6, 0)
            };
            disconnectBtn.Click += (_, _) =>
            {
                var (ok, msg) = AgentHarnessService.DisconnectModelHarness(h.Id);
                StatusFooterText.Text = msg;
                ShowToast(msg, ok ? "info" : "warn");
                RenderModelHarnessCards();
            };
            rightStack.Children.Add(disconnectBtn);
        }

        var guideBtn = new System.Windows.Controls.Button
        {
            Content = "Инструкция",
            Style = (Style)FindResource("DarkButton"),
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 11.5
        };
        guideBtn.Click += (_, _) => ShowModelHarnessGuide(h.Id);
        rightStack.Children.Add(guideBtn);

        dock.Children.Add(rightStack);

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = h.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = textPrimary
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = h.DescriptionRu,
            FontSize = 11.5,
            Foreground = textSecondary,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = h.ConfigPath,
            FontSize = 10.5,
            FontFamily = monoFont,
            Foreground = textMuted,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        dock.Children.Add(leftStack);
        card.Child = dock;
        return card;
    }

    private int? GetLiveEngineMaxContext() =>
        _lastInferenceSnapshot.Online && _lastInferenceSnapshot.MaxContext >= 8192
            ? _lastInferenceSnapshot.MaxContext
            : null;

    private List<string> SyncConnectedModelHarnessesContext(int? overrideContextTokens = null)
    {
        var updatedNames = new List<string>();
        try
        {
            var hw = GetActiveCatalogHardware();
            string activeFile = _manager.GetActiveLlmFileName();
            int targetCtx = overrideContextTokens is >= 8192
                ? overrideContextTokens.Value
                : AgentHarnessService.ComputeRecommendedHarnessContext(hw, activeFile, GetLiveEngineMaxContext());
            int port = HubConfig.Current.QwenPort;

            foreach (var st in AgentHarnessService.GetModelHarnessStatuses())
            {
                if (!st.IsConnected) continue;
                var (ok, _) = AgentHarnessService.ConnectModelHarness(st.Harness.Id, port, activeFile, targetCtx);
                if (ok) updatedNames.Add(st.Harness.Name);
            }
        }
        catch { }
        return updatedNames;
    }

    private void ShowModelHarnessGuide(string harnessId)
    {
        if (AgentsAndApiTabView?.EngineHarnessGuidePanel is null) return;
        _activeModelHarnessGuideId = harnessId;
        var hw = GetActiveCatalogHardware();
        string activeFile = _manager.GetActiveLlmFileName();
        bool running = AgentsAndApiTabView.EngineStopBtn.IsEnabled;
        var guide = AgentHarnessService.BuildModelHarnessGuide(
            harnessId,
            HubConfig.Current.QwenPort,
            activeFile,
            hw,
            running,
            GetLiveEngineMaxContext());

        _activeModelHarnessRecCtx = guide.RecommendedContextTokens;
        string recLabel = guide.RecommendedContextTokens >= 1_048_576 ? "1M" : $"{guide.RecommendedContextTokens / 1024}K";
        AgentsAndApiTabView.EngineHarnessGuideTitleText.Text = $"Подключение к {guide.HarnessName} — инструкция и советы";
        AgentsAndApiTabView.EngineHarnessGuideCmdText.Text = guide.LaunchCommand;
        AgentsAndApiTabView.EngineHarnessGuideStepsText.Text = guide.NextStepsRu;
        AgentsAndApiTabView.EngineHarnessGuideAdviceText.Text = guide.HardwareAdviceRu;
        AgentsAndApiTabView.EngineHarnessApplyCtxBtn.Content = $"Применить контекст {recLabel} в Хабе";
        AgentsAndApiTabView.EngineHarnessGuideConfigPathText.Text = $"Конфиг: {guide.ConfigPath}";
        AgentsAndApiTabView.EngineHarnessGuidePanel.Visibility = Visibility.Visible;
    }

    internal void EngineGuideCopyCmd_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(AgentsAndApiTabView.EngineHarnessGuideCmdText.Text);
            ShowToast("Команда запуска скопирована в буфер", "success");
        }
        catch (Exception ex)
        {
            ShowToast($"Не удалось скопировать: {ex.Message}", "warn");
        }
    }

    internal void EngineGuideApplyCtx_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            HubConfig.Current.LlmCtxSize = _activeModelHarnessRecCtx;
            HubConfig.Save();
            if (CfgLlmCtxBox is not null) CfgLlmCtxBox.Text = _activeModelHarnessRecCtx.ToString();
            SyncPureEngineCombos();
            var synced = SyncConnectedModelHarnessesContext(_activeModelHarnessRecCtx);
            string ctxLabel = _activeModelHarnessRecCtx >= 1_048_576 ? "1M" : $"{_activeModelHarnessRecCtx / 1024}K";
            string syncSuffix = synced.Count > 0 ? $" (обновлён конфиг: {string.Join(", ", synced)})" : "";
            string msg = $"Контекст LLM установлен на {ctxLabel} ({_activeModelHarnessRecCtx}){syncSuffix} — перезапусти движок для применения.";
            StatusFooterText.Text = msg;
            ShowToast(msg, "success");
        }
        catch (Exception ex)
        {
            ShowToast($"Не удалось сохранить контекст: {ex.Message}", "warn");
        }
    }

    internal void EngineGuideClose_Click(object sender, RoutedEventArgs e)
    {
        _activeModelHarnessGuideId = null;
        AgentsAndApiTabView.EngineHarnessGuidePanel.Visibility = Visibility.Collapsed;
    }

    private void SyncPureEngineCombos()
    {
        _suppressAgentsControlSync = true;
        try
        {
            var models = _manager.GetAvailableLlmModels();
            string activeFile = _manager.GetActiveLlmFileName();

            AgentsAndApiTabView.EngineModelCombo.ItemsSource = models;
            AgentsAndApiTabView.EngineModelCombo.DisplayMemberPath = "DisplayName";
            AgentsAndApiTabView.EngineModelCombo.SelectedValuePath = "FileName";
            if (models.Any(m => m.FileName.Equals(activeFile, StringComparison.OrdinalIgnoreCase)))
                AgentsAndApiTabView.EngineModelCombo.SelectedValue = activeFile;
            else if (models.Count > 0)
                AgentsAndApiTabView.EngineModelCombo.SelectedIndex = 0;

            string backend = (HubConfig.Current.LlmBackendMode ?? "auto").Trim().ToLowerInvariant();
            foreach (ComboBoxItem item in AgentsAndApiTabView.EngineBackendCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), backend, StringComparison.OrdinalIgnoreCase))
                {
                    AgentsAndApiTabView.EngineBackendCombo.SelectedItem = item;
                    break;
                }
            }
            if (AgentsAndApiTabView.EngineBackendCombo.SelectedIndex < 0)
                AgentsAndApiTabView.EngineBackendCombo.SelectedIndex = 0;

            if (AgentsAndApiTabView.EngineContextCombo is not null)
            {
                string ctxTag = HubConfig.Current.LlmCtxSize.ToString();
                bool matchedCtx = false;
                foreach (ComboBoxItem item in AgentsAndApiTabView.EngineContextCombo.Items)
                {
                    if (string.Equals(item.Tag?.ToString(), ctxTag, StringComparison.Ordinal))
                    {
                        AgentsAndApiTabView.EngineContextCombo.SelectedItem = item;
                        matchedCtx = true;
                        break;
                    }
                }
                if (!matchedCtx)
                    AgentsAndApiTabView.EngineContextCombo.SelectedIndex = 0;
            }

            if (AgentsAndApiTabView.EngineEffortCombo is not null)
            {
                string effortTag = (HubConfig.Current.StrataEffort ?? "medium").Trim().ToLowerInvariant();
                bool matchedEffort = false;
                foreach (ComboBoxItem item in AgentsAndApiTabView.EngineEffortCombo.Items)
                {
                    if (string.Equals(item.Tag?.ToString(), effortTag, StringComparison.OrdinalIgnoreCase))
                    {
                        AgentsAndApiTabView.EngineEffortCombo.SelectedItem = item;
                        matchedEffort = true;
                        break;
                    }
                }
                if (!matchedEffort)
                    AgentsAndApiTabView.EngineEffortCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _suppressAgentsControlSync = false;
        }
    }

    private string ResolveEngineDisplayLabel()
    {
        string backendMode = (HubConfig.Current.LlmBackendMode ?? "auto").Trim().ToLowerInvariant();
        if (_manager.ActiveLlmEngine.Equals("strata", StringComparison.OrdinalIgnoreCase))
            return "⚡ Strata MoE";
        return backendMode switch
        {
            "strata" => "⚡ Strata MoE",
            "llama" => "llama.cpp",
            _ => "llama.cpp / ⚡ Strata"
        };
    }

    private void RefreshAgentsDelegationPreview()
    {
        int port = HubConfig.Current.QwenPort;
        string activeFile = _manager.GetActiveLlmFileName();
        string engineLabel = ResolveEngineDisplayLabel();

        AgentsAndApiTabView.AgentsDelegationPreviewBox.Text = _agentsScriptMode == "python"
            ? AgentHarnessService.BuildDelegationPythonScript(port, activeFile)
            : AgentHarnessService.BuildDelegationPlaybookMarkdown(activeFile, engineLabel, port);
    }

    private void RefreshEngineSnippetsPreview()
    {
        int port = HubConfig.Current.QwenPort;
        string activeFile = _manager.GetActiveLlmFileName();
        string engineLabel = ResolveEngineDisplayLabel();

        AgentsAndApiTabView.EngineSnippetBox.Text = AgentHarnessService.BuildEngineSnippet(
            _engineSnippetTarget,
            port,
            activeFile,
            engineLabel);
    }

    private void UpdateAgentsEngineStatusUi(bool llmRunning, string? llmBusy)
    {
        if (AgentsAndApiTabView is null) return;
        int port = HubConfig.Current.QwenPort;
        string engineTag = _manager.ActiveLlmEngine.Equals("strata", StringComparison.OrdinalIgnoreCase)
            ? "⚡ Strata"
            : "llama.cpp";

        if (!string.IsNullOrWhiteSpace(llmBusy))
        {
            var warnBrush = (MediaBrush)FindResource("WarningBrush");
            var warnTint = (MediaBrush)FindResource("WarningTintBrush");
            AgentsAndApiTabView.AgentsHeaderEngineStatusText.Text = $"● {llmBusy.ToUpperInvariant()}";
            AgentsAndApiTabView.AgentsHeaderEngineStatusText.Foreground = warnBrush;
            AgentsAndApiTabView.EngineStatusBadge.Background = warnTint;
            AgentsAndApiTabView.EngineStatusBadge.BorderBrush = warnBrush;
            AgentsAndApiTabView.EngineStatusBadgeText.Text = $"● {llmBusy}";
            AgentsAndApiTabView.EngineStatusBadgeText.Foreground = warnBrush;
            AgentsAndApiTabView.EngineStartBtn.IsEnabled = false;
            AgentsAndApiTabView.EngineStopBtn.IsEnabled = false;
        }
        else if (llmRunning)
        {
            var okBrush = (MediaBrush)FindResource("SuccessBrush");
            var okTint = (MediaBrush)FindResource("SuccessTintBrush");
            AgentsAndApiTabView.AgentsHeaderEngineStatusText.Text = $"● ONLINE · {engineTag} · :{port}";
            AgentsAndApiTabView.AgentsHeaderEngineStatusText.Foreground = okBrush;
            AgentsAndApiTabView.EngineStatusBadge.Background = okTint;
            AgentsAndApiTabView.EngineStatusBadge.BorderBrush = okBrush;
            AgentsAndApiTabView.EngineStatusBadgeText.Text = $"● ONLINE · {engineTag} · http://127.0.0.1:{port}/v1";
            AgentsAndApiTabView.EngineStatusBadgeText.Foreground = okBrush;
            AgentsAndApiTabView.EngineStartBtn.IsEnabled = false;
            AgentsAndApiTabView.EngineStopBtn.IsEnabled = true;
        }
        else
        {
            var mutedBrush = (MediaBrush)FindResource("TextMutedBrush");
            var surfBrush = (MediaBrush)FindResource("Surface2Brush");
            var borderBrush = (MediaBrush)FindResource("BorderDefaultBrush");
            AgentsAndApiTabView.AgentsHeaderEngineStatusText.Text = $"○ ДВИЖОК ОСТАНОВЛЕН · :{port}";
            AgentsAndApiTabView.AgentsHeaderEngineStatusText.Foreground = mutedBrush;
            AgentsAndApiTabView.EngineStatusBadge.Background = surfBrush;
            AgentsAndApiTabView.EngineStatusBadge.BorderBrush = borderBrush;
            AgentsAndApiTabView.EngineStatusBadgeText.Text = "○ ОСТАНОВЛЕН";
            AgentsAndApiTabView.EngineStatusBadgeText.Foreground = mutedBrush;
            AgentsAndApiTabView.EngineStartBtn.IsEnabled = true;
            AgentsAndApiTabView.EngineStopBtn.IsEnabled = false;
        }
    }

    internal void AgentsConnectAllDetected_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string mcpExe = AgentHarnessService.ResolveMcpExePath();
            var statuses = AgentHarnessService.GetHarnessStatuses(mcpExe);
            int connected = 0;
            var names = new List<string>();

            foreach (var st in statuses.Where(s => s.IsDetected && !s.IsConnected))
            {
                var (ok, _) = AgentHarnessService.ConnectHarnessMcp(st.Harness.Id, overrideMcpExe: mcpExe);
                if (ok)
                {
                    connected++;
                    names.Add(st.Harness.Name);
                }
            }

            if (connected == 0)
            {
                int already = statuses.Count(s => s.IsConnected);
                string msg = already > 0
                    ? $"Все найденные харнессы уже подключены ({already})."
                    : "На ПК не найдены конфиги харнессов — нажми «Подключить MCP» на нужной карточке вручную.";
                StatusFooterText.Text = msg;
                ShowToast(msg, "info");
            }
            else
            {
                string msg = $"MCP подключён ({connected}): {string.Join(", ", names)} · Перезапусти клиент, чтобы подхватились инструменты.";
                StatusFooterText.Text = msg;
                ShowToast(msg, "success");
            }
            RefreshAgentsAndApiUi();
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Ошибка пакетного подключения MCP: {ex.Message}";
            ShowToast($"Ошибка: {ex.Message}", "warn");
        }
    }

    internal void AgentsCopyDelegationScript_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(AgentsAndApiTabView.AgentsDelegationPreviewBox.Text);
            string label = _agentsScriptMode == "python" ? "Скрипт local-subagent.py" : "Протокол делегирования (CLAUDE.md / AGENTS.md)";
            ShowToast($"{label} скопирован в буфер", "success");
        }
        catch (Exception ex)
        {
            ShowToast($"Ошибка буфера обмена: {ex.Message}", "warn");
        }
    }

    internal void AgentsSaveDelegationScript_Click(object sender, RoutedEventArgs e)
    {
        bool isPy = _agentsScriptMode == "python";
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = isPy ? "Сохранить скрипт local-subagent.py в проект" : "Сохранить инструкцию делегирования (CLAUDE.md / AGENTS.md)",
            FileName = isPy ? "local-subagent.py" : "AGENTS.md",
            Filter = isPy
                ? "Python script (*.py)|*.py|Все файлы (*.*)|*.*"
                : "Markdown (*.md)|*.md|Все файлы (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            string text = AgentsAndApiTabView.AgentsDelegationPreviewBox.Text;
            HubConfig.AtomicWriteText(dlg.FileName, text);
            string msg = $"Сохранено: {dlg.FileName}";
            StatusFooterText.Text = msg;
            ShowToast($"Файл сохранён: {Path.GetFileName(dlg.FileName)}", "success");
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Не удалось сохранить файл: {ex.Message}";
            ShowToast($"Ошибка сохранения: {ex.Message}", "warn");
        }
    }

    internal void EngineModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        if (AgentsAndApiTabView.EngineModelCombo.SelectedValue is not string file || string.IsNullOrWhiteSpace(file))
            return;

        try
        {
            _manager.SetActiveLlmFileName(file);
            RefreshLlmSelector();
            RefreshAgentsDelegationPreview();
            RefreshEngineSnippetsPreview();
            StatusFooterText.Text = $"Выбрана модель движка: {AiServiceManager.FriendlyLlmName(file)}";
        }
        catch (Exception ex)
        {
            ShowToast($"Не удалось выбрать модель: {ex.Message}", "warn");
        }
    }

    internal void EngineBackendCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        if (AgentsAndApiTabView.EngineBackendCombo.SelectedItem is not ComboBoxItem item) return;
        string mode = item.Tag?.ToString() ?? "auto";

        HubConfig.Current.LlmBackendMode = mode;
        HubConfig.Save();
        RefreshAgentsDelegationPreview();
        RefreshEngineSnippetsPreview();
        StatusFooterText.Text = $"Режим движка сохранён: {mode}";
    }

    internal void EngineContextCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        if (AgentsAndApiTabView.EngineContextCombo?.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag?.ToString(), out int ctx)) ctx = 0;

        HubConfig.Current.LlmCtxSize = ctx;
        HubConfig.Save();
        if (CfgLlmCtxBox is not null) CfgLlmCtxBox.Text = ctx.ToString();

        var synced = SyncConnectedModelHarnessesContext(ctx > 0 ? ctx : null);
        string ctxLabel = ctx <= 0
            ? "Авто (по движку)"
            : (ctx >= 1_048_576 ? "1M" : $"{ctx / 1024}K");
        string syncSuffix = synced.Count > 0 ? $" · обновлён конфиг {string.Join(", ", synced)}" : "";
        string msg = $"Контекст: {ctxLabel}{syncSuffix}. Перезапусти движок для применения.";
        StatusFooterText.Text = msg;
        ShowToast(msg, "success");

        if (!string.IsNullOrWhiteSpace(_activeModelHarnessGuideId))
            ShowModelHarnessGuide(_activeModelHarnessGuideId);
    }

    internal async void EngineStartBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceActionAsync("qwen", "switch", openBrowserOverride: HubConfig.Current.EngineOpenWebUiOnStart);
        var snap = await _inferenceTelemetry.QueryAsync(HubConfig.Current.QwenPort, _manager.GetActiveLlmFileName());
        UpdateInferenceTelemetryUi(snap);
        if (snap.Online && snap.MaxContext >= 8192)
        {
            var synced = SyncConnectedModelHarnessesContext(snap.MaxContext);
            if (synced.Count > 0)
            {
                string ctxLabel = snap.MaxContext >= 1_048_576 ? "1M" : $"{snap.MaxContext / 1024}K";
                StatusFooterText.Text = $"Движок запущен ({ctxLabel} контекст) · синхронизировано с {string.Join(", ", synced)}";
            }
        }
        RefreshAgentsDelegationPreview();
        RefreshEngineSnippetsPreview();
    }

    internal void EngineOpenWebUiBtn_Click(object sender, RoutedEventArgs e)
    {
        int port = HubConfig.Current.QwenPort;
        AiServiceManager.OpenExternal($"http://127.0.0.1:{port}");
    }

    internal void EngineOpenBrowserCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        HubConfig.Current.EngineOpenWebUiOnStart = AgentsAndApiTabView.EngineOpenBrowserCheck.IsChecked == true;
        HubConfig.Save();
    }

    internal void EngineEffortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        if (AgentsAndApiTabView.EngineEffortCombo?.SelectedItem is not ComboBoxItem item) return;
        string effort = item.Tag?.ToString() ?? "medium";
        bool appliedRecommended = AiServiceManager.ApplyStrataEffortPreset(HubConfig.Current, effort);
        HubConfig.Save();

        if (appliedRecommended)
        {
            _suppressAgentsControlSync = true;
            try
            {
                if (AgentsAndApiTabView.EngineAntiLoopCheck is not null)
                    AgentsAndApiTabView.EngineAntiLoopCheck.IsChecked = HubConfig.Current.StrataAntiLoop;
                if (AgentsAndApiTabView.EngineQwen4LoopCheck is not null)
                    AgentsAndApiTabView.EngineQwen4LoopCheck.IsChecked = HubConfig.Current.StrataQwen4Loop;
            }
            finally
            {
                _suppressAgentsControlSync = false;
            }
        }

        bool isCompact = (_manager.GetActiveLlmFileName() ?? "").Contains("compact", StringComparison.OrdinalIgnoreCase);
        var (cliEff, budget) = AiServiceManager.ResolveStrataEffortAndBudget(
            effort, HubConfig.Current.LlmReasoningBudget, HubConfig.Current.StrataAntiLoop, isCompactModel: isCompact);
        AiServiceManager.WriteStrataRunDefaults(budget, HubConfig.Current.StrataAntiLoop, HubConfig.Current.LlmTemperature);

        string msg;
        if (appliedRecommended)
        {
            var synced = SyncConnectedModelHarnessesContext();
            string syncSuffix = synced.Count > 0 ? $" · обновлён {string.Join(", ", synced)}" : "";
            msg = $"Применён рекомендуемый пресет: Medium (--effort {cliEff}, лимит {budget}, Анти-луп fp16 KV · 1 слот, MTP вкл){syncSuffix}. Перезапусти движок.";
        }
        else
        {
            string budgetText = budget > 0 ? $"лимит <think> {budget}" : "без лимита";
            msg = $"Strata Effort: {effort} (--effort {cliEff}, {budgetText}). Перезапусти движок для применения.";
        }
        StatusFooterText.Text = msg;
        ShowToast(msg, "success");
    }

    internal void EngineAntiLoopCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        bool on = AgentsAndApiTabView.EngineAntiLoopCheck.IsChecked == true;
        HubConfig.Current.StrataAntiLoop = on;
        HubConfig.Save();

        bool isCompact = (_manager.GetActiveLlmFileName() ?? "").Contains("compact", StringComparison.OrdinalIgnoreCase);
        var (_, budget) = AiServiceManager.ResolveStrataEffortAndBudget(
            HubConfig.Current.StrataEffort, HubConfig.Current.LlmReasoningBudget, on, isCompactModel: isCompact);
        AiServiceManager.WriteStrataRunDefaults(budget, on, HubConfig.Current.LlmTemperature);
        var synced = SyncConnectedModelHarnessesContext();
        string syncSuffix = synced.Count > 0 ? $" · обновлён {string.Join(", ", synced)}" : "";
        string msg = on
            ? $"Анти-луп включён (fp16 KV · 1 слот · recover · close-retry){syncSuffix}. Перезапусти движок."
            : $"Анти-луп выключен{syncSuffix}.";
        StatusFooterText.Text = msg;
        ShowToast(msg, on ? "success" : "info");
    }

    internal void EngineQwen4LoopCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAgentsControlSync) return;
        bool on = AgentsAndApiTabView.EngineQwen4LoopCheck.IsChecked == true;
        HubConfig.Current.StrataQwen4Loop = on;
        HubConfig.Save();

        string msg = on
            ? "Qwen 4 Loop 2x включён (при старте докачается адаптер 147 МБ; MTP будет выкл). Перезапусти движок."
            : "Qwen 4 Loop 2x выключен (MTP снова активен). Перезапусти движок.";
        StatusFooterText.Text = msg;
        ShowToast(msg, "info");
    }

    internal async void EngineStopBtn_Click(object sender, RoutedEventArgs e)
    {
        await RunServiceActionAsync("qwen", "stop");
    }

    internal async void EnginePingBtn_Click(object sender, RoutedEventArgs e)
    {
        int port = HubConfig.Current.QwenPort;
        string url = $"http://127.0.0.1:{port}/v1/models";
        try
        {
            using var resp = await EnginePingHttp.GetAsync(url);
            string body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                string preview = body.Length > 140 ? body[..140] + "…" : body;
                StatusFooterText.Text = $"API OK ({url}): {preview.Replace('\n', ' ').Replace('\r', ' ')}";
                ShowToast($"Движок отвечает: HTTP {(int)resp.StatusCode} ({url})", "success");
            }
            else
            {
                ShowToast($"HTTP {(int)resp.StatusCode} от {url}", "warn");
            }
        }
        catch
        {
            ShowToast($"Движок на :{port} не отвечает — нажми «▶ Запустить движок»", "warn");
        }
    }

    internal async void EngineMinimizeTrayBtn_Click(object sender, RoutedEventArgs e)
    {
        var qwen = _manager.GetService("qwen");
        if (!await _manager.IsRunningAsync(qwen))
        {
            await RunServiceActionAsync("qwen", "switch", openBrowserOverride: false);
            if (!await _manager.IsRunningAsync(qwen))
                return;
        }

        MinimizeToTrayCheck.IsChecked = true;
        Hide();
        TrimProcessMemory(clearThumbCache: true);

        int port = HubConfig.Current.QwenPort;
        try
        {
            _trayIcon?.ShowBalloonTip(
                5000,
                "Brazhnichenko Hub — Чисто движок",
                $"Локальный API работает в трее: http://127.0.0.1:{port}/v1",
                Forms.ToolTipIcon.Info);
        }
        catch { }
    }

    internal void EngineCopyEndpoint_Click(string kind)
    {
        int port = HubConfig.Current.QwenPort;
        string text = kind switch
        {
            "anthropic" => $"http://127.0.0.1:{port}",
            "cli" => "LocalAIHub.exe --engine-only",
            _ => $"http://127.0.0.1:{port}/v1"
        };
        try
        {
            System.Windows.Clipboard.SetText(text);
            ShowToast($"Скопировано: {text}", "success");
        }
        catch (Exception ex)
        {
            ShowToast($"Ошибка буфера обмена: {ex.Message}", "warn");
        }
    }

    internal void EngineCopySnippet_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(AgentsAndApiTabView.EngineSnippetBox.Text);
            ShowToast("Сниппет подключения скопирован в буфер", "success");
        }
        catch (Exception ex)
        {
            ShowToast($"Ошибка буфера обмена: {ex.Message}", "warn");
        }
    }

    private async Task StartEngineOnlyModeAsync()
    {
        MainTabs.SelectedItem = AgentsTab;
        SetAgentsSubMode("engine");
        MinimizeToTrayCheck.IsChecked = true;
        Hide();
        TrimProcessMemory(clearThumbCache: true);

        int port = HubConfig.Current.QwenPort;
        try
        {
            _trayIcon?.ShowBalloonTip(
                4000,
                "Brazhnichenko Hub — Чисто движок",
                $"Запуск локального API-движка на http://127.0.0.1:{port}/v1…",
                Forms.ToolTipIcon.Info);
        }
        catch { }

        await RunServiceActionAsync("qwen", "switch", openBrowserOverride: false);

        if (await _manager.IsRunningAsync(_manager.GetService("qwen")))
        {
            try
            {
                _trayIcon?.ShowBalloonTip(
                    5000,
                    "Движок готов — Brazhnichenko Hub",
                    $"OpenAI & Anthropic API онлайн: http://127.0.0.1:{port}/v1",
                    Forms.ToolTipIcon.Info);
            }
            catch { }
        }
    }
}
