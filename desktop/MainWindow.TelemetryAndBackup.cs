using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LocalAIHub.Services;

namespace LocalAIHub;

public partial class MainWindow
{
    private readonly TelemetryHistoryBuffer _vramHistory = new(30);
    private readonly TelemetryHistoryBuffer _tempHistory = new(30);
    private readonly TelemetryHistoryBuffer _ramHistory = new(30);
    private readonly TelemetryHistoryBuffer _llmSpeedHistory = new(36);
    private readonly InferenceTelemetryService _inferenceTelemetry = new();
    private InferenceTelemetrySnapshot _lastInferenceSnapshot = InferenceTelemetrySnapshot.Offline;
    private string _lastRenderedRecentRequestsSig = "";

    private DateTime _lastLlmActivityUtc = DateTime.UtcNow;
    private double _lastLlmTokPerSec;
    private bool _idleUnloadInProgress;
    private bool _suppressIdleComboChange;

    private void InitTelemetryAndBackup()
    {
        SyncLlmIdleComboFromConfig();
    }

    internal void MarkLlmActivity(double? tokPerSec = null)
    {
        _lastLlmActivityUtc = DateTime.UtcNow;
        if (tokPerSec is > 0.05)
            _lastLlmTokPerSec = tokPerSec.Value;
    }

    private void SyncLlmIdleComboFromConfig()
    {
        if (CfgLlmIdleCombo is null) return;
        _suppressIdleComboChange = true;
        try
        {
            string tag = HubConfig.Current.LlmIdleUnloadMinutes.ToString();
            SelectComboByTag(CfgLlmIdleCombo, tag);
            if (CfgLlmIdleCombo.SelectedIndex < 0)
                CfgLlmIdleCombo.SelectedIndex = 0;
        }
        finally
        {
            _suppressIdleComboChange = false;
        }
    }

    private void UpdateTelemetrySparklines(double? vramPct, double? gpuTempC, double ramPct)
    {
        if (vramPct is double vp)
        {
            _vramHistory.Push(vp);
            if (VramSparkline is not null)
            {
                VramSparkline.Points = ToPointCollection(_vramHistory.ComputeSparklinePoints(64, 26, 0, 100, 2));
                VramSparkline.Stroke = vp > 85 ? BrushFromHex("#EF4444")
                                     : vp > 60 ? BrushFromHex("#F59E0B")
                                     : BrushFromHex("#FF521B");
            }
        }

        if (gpuTempC is double tc)
        {
            _tempHistory.Push(tc);
            if (TempSparkline is not null)
                TempSparkline.Points = ToPointCollection(_tempHistory.ComputeSparklinePoints(64, 26, 25, 95, 2));
        }

        _ramHistory.Push(ramPct);
        if (RamSparkline is not null)
            RamSparkline.Points = ToPointCollection(_ramHistory.ComputeSparklinePoints(64, 26, 0, 100, 2));

        if (GpuTelemetryCard is not null && _vramHistory.Count > 0)
        {
            string tpsLine = _lastLlmTokPerSec > 0 ? $"\nПоследняя скорость LLM: {_lastLlmTokPerSec:F1} tok/s" : "";
            string tempLine = _tempHistory.Count > 0 ? $"\nТемпература GPU: {_tempHistory.Min:0}–{_tempHistory.Max:0}°C (сейчас {_tempHistory.Latest:0}°C)" : "";
            GpuTelemetryCard.ToolTip = $"VRAM (75 сек): {_vramHistory.Min:0}–{_vramHistory.Max:0}%{tempLine}{tpsLine}";
        }

        if (RamTelemetryCard is not null && _ramHistory.Count > 0)
        {
            RamTelemetryCard.ToolTip = $"RAM (75 сек): {_ramHistory.Min:0}–{_ramHistory.Max:0}% (сейчас {_ramHistory.Latest:0}%)";
        }
    }

    private void UpdateInferenceTelemetryUi(InferenceTelemetrySnapshot snap)
    {
        _lastInferenceSnapshot = snap;

        if (snap.IsGenerating)
        {
            double activeTps = snap.LiveTokPerSec > 0.05 ? snap.LiveTokPerSec : snap.MeanTokPerSec;
            MarkLlmActivity(activeTps > 0.05 ? activeTps : null);
        }

        // 1. Top rack-mount LLM Speed module
        if (LlmSpeedText is not null && LlmSpeedExtraText is not null && LlmSpeedLabelText is not null && LlmSpeedBar is not null)
        {
            if (!snap.Online)
            {
                LlmSpeedLabelText.Text = "LLM SPEED";
                LlmSpeedText.Text = "— tok/s";
                LlmSpeedText.Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush");
                LlmSpeedExtraText.Text = "стоп";
                LlmSpeedBar.Value = 0;
                if (LlmSpeedSparkline is not null)
                    LlmSpeedSparkline.Points = new PointCollection();
                if (LlmSpeedTelemetryCard is not null)
                    LlmSpeedTelemetryCard.ToolTip = "Локальная LLM остановлена. Запустите модель — здесь появится live-скорость (tok/s) для любого клиента (OpenCode, pi, Aider, Чат, MCP).";
            }
            else
            {
                double dispTps = snap.IsGenerating
                    ? (snap.LiveTokPerSec > 0.05 ? snap.LiveTokPerSec : snap.MeanTokPerSec)
                    : snap.MeanTokPerSec;

                if (snap.IsGenerating)
                {
                    LlmSpeedLabelText.Text = snap.EngineKind == "strata" ? "⚡ STRATA LIVE" : "LLAMA LIVE";
                    LlmSpeedText.Text = dispTps > 0.05 ? $"{dispTps:F1} tok/s" : "prefill…";
                    LlmSpeedText.Foreground = BrushFromHex("#FF521B");
                    LlmSpeedExtraText.Text = snap.ActiveGeneratedTokens > 0
                        ? $"{snap.Phase} · {snap.ActiveGeneratedTokens}t"
                        : snap.Phase;
                    LlmSpeedBar.Value = snap.ActiveMaxTokens > 0 && snap.ActiveGeneratedTokens > 0
                        ? Math.Clamp(snap.ActiveGeneratedTokens * 100.0 / snap.ActiveMaxTokens, 8, 100)
                        : (snap.KvCacheUsagePercent ?? 100);
                    LlmSpeedBar.Foreground = BrushFromHex("#FF521B");
                }
                else
                {
                    LlmSpeedLabelText.Text = snap.EngineKind == "strata" ? "⚡ STRATA" : "LLAMA.CPP";
                    LlmSpeedText.Text = dispTps > 0.05 ? $"{dispTps:F1} tok/s" : "готов";
                    LlmSpeedText.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
                    LlmSpeedExtraText.Text = snap.TotalRequests > 0 ? $"idle · {snap.TotalRequests} req" : "idle";
                    LlmSpeedBar.Value = snap.KvCacheUsagePercent ?? 0;
                    LlmSpeedBar.Foreground = BrushFromHex("#34D399");
                }

                // Sparkline: prefer Strata's native history.tok_s if present, else accumulate local ring buffer
                if (LlmSpeedSparkline is not null)
                {
                    if (snap.TokPerSecHistory.Count >= 2)
                    {
                        var slice = snap.TokPerSecHistory.Count > 36
                            ? snap.TokPerSecHistory.Skip(snap.TokPerSecHistory.Count - 36).ToList()
                            : snap.TokPerSecHistory.ToList();
                        var tmp = new TelemetryHistoryBuffer(Math.Max(2, slice.Count));
                        foreach (double v in slice) tmp.Push(v);
                        double maxScale = Math.Max(15.0, tmp.Max * 1.15);
                        LlmSpeedSparkline.Points = ToPointCollection(tmp.ComputeSparklinePoints(64, 26, 0, maxScale, 2));
                    }
                    else
                    {
                        _llmSpeedHistory.Push(snap.IsGenerating ? dispTps : 0);
                        double maxScale = Math.Max(15.0, _llmSpeedHistory.Max * 1.15);
                        LlmSpeedSparkline.Points = ToPointCollection(_llmSpeedHistory.ComputeSparklinePoints(64, 26, 0, maxScale, 2));
                    }
                    LlmSpeedSparkline.Stroke = snap.IsGenerating ? BrushFromHex("#FF521B") : BrushFromHex("#34D399");
                }

                if (LlmSpeedTelemetryCard is not null)
                {
                    var tip = new System.Text.StringBuilder();
                    tip.AppendLine($"Движок: {(snap.EngineKind == "strata" ? "⚡ Strata Engine" : "llama.cpp")} ({(string.IsNullOrWhiteSpace(snap.ModelName) ? "активная модель" : snap.ModelName)})");
                    tip.AppendLine($"Состояние: {(snap.IsGenerating ? $"генерация ({snap.Phase})" : "ожидание (idle)")}");
                    if (dispTps > 0.05) tip.AppendLine($"Decode: {dispTps:F1} tok/s (средн. {snap.MeanTokPerSec:F1} tok/s)");
                    if (snap.PrefillTokPerSec > 0.05) tip.AppendLine($"Prefill: {snap.PrefillTokPerSec:F1} tok/s");
                    if (snap.KvReusePercent is double kvr) tip.AppendLine($"KV-кэш reuse: {kvr:F1}%");
                    if (snap.KvCacheUsagePercent is double kvu) tip.AppendLine($"KV-кэш занят: {kvu:F1}%");
                    if (snap.DraftAcceptPercent is double mtp) tip.AppendLine($"MTP / Draft accept: {mtp:F1}%");
                    if (snap.TotalRequests > 0 || snap.TotalOutputTokens > 0)
                        tip.Append($"Сессия: {snap.TotalRequests} req · {snap.TotalOutputTokens:N0} output tok");
                    LlmSpeedTelemetryCard.ToolTip = tip.ToString().TrimEnd();
                }
            }
        }

        // 2. Detailed telemetry card inside "Agents & API -> Pure Engine"
        if (AgentsAndApiTabView is null) return;

        if (!snap.Online)
        {
            AgentsAndApiTabView.EngineTelPhaseText.Text = "○ ОСТАНОВЛЕН";
            AgentsAndApiTabView.EngineTelPhaseText.Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush");
            AgentsAndApiTabView.EngineTelDecodeText.Text = "— tok/s";
            AgentsAndApiTabView.EngineTelDecodeSubText.Text = "движок не запущен";
            AgentsAndApiTabView.EngineTelPrefillText.Text = "— tok/s";
            AgentsAndApiTabView.EngineTelPrefillSubText.Text = "чтение промпта";
            AgentsAndApiTabView.EngineTelKvText.Text = "—";
            AgentsAndApiTabView.EngineTelKvSubText.Text = "reuse / занято";
            AgentsAndApiTabView.EngineTelMtpText.Text = "—";
            AgentsAndApiTabView.EngineTelMtpSubText.Text = "принято драфтов";
            AgentsAndApiTabView.EngineTelSessionText.Text = "0 req";
            AgentsAndApiTabView.EngineTelSessionSubText.Text = "0 tok";
            AgentsAndApiTabView.EngineTelRecentSection.Visibility = Visibility.Collapsed;
            _lastRenderedRecentRequestsSig = "";
            return;
        }

        double mainTps = snap.IsGenerating
            ? (snap.LiveTokPerSec > 0.05 ? snap.LiveTokPerSec : snap.MeanTokPerSec)
            : snap.MeanTokPerSec;

        if (snap.IsGenerating)
        {
            string phaseUpper = snap.Phase.ToUpperInvariant();
            AgentsAndApiTabView.EngineTelPhaseText.Text = snap.ActiveGeneratedTokens > 0
                ? $"● {phaseUpper} · {snap.ActiveGeneratedTokens} TOK"
                : $"● {phaseUpper}";
            AgentsAndApiTabView.EngineTelPhaseText.Foreground = BrushFromHex("#FF521B");
        }
        else
        {
            AgentsAndApiTabView.EngineTelPhaseText.Text = snap.EngineKind == "strata" ? "● STRATA · IDLE" : "● LLAMA · IDLE";
            AgentsAndApiTabView.EngineTelPhaseText.Foreground = BrushFromHex("#34D399");
        }

        AgentsAndApiTabView.EngineTelDecodeText.Text = mainTps > 0.05 ? $"{mainTps:F1} tok/s" : "— tok/s";
        AgentsAndApiTabView.EngineTelDecodeSubText.Text = snap.IsGenerating && snap.MeanTokPerSec > 0.05
            ? $"средн. {snap.MeanTokPerSec:F1} tok/s"
            : (snap.IsGenerating ? "идёт генерация…" : "последний запрос");

        AgentsAndApiTabView.EngineTelPrefillText.Text = snap.PrefillTokPerSec > 0.05 ? $"{snap.PrefillTokPerSec:F1} tok/s" : "— tok/s";
        AgentsAndApiTabView.EngineTelPrefillSubText.Text = snap.MaxContext > 0 ? $"контекст {snap.MaxContext / 1024}K" : "чтение промпта";

        if (snap.KvReusePercent is double kvReuse)
        {
            AgentsAndApiTabView.EngineTelKvText.Text = $"{kvReuse:F1}%";
            AgentsAndApiTabView.EngineTelKvSubText.Text = snap.IsGenerating && snap.ActivePromptTokens > 0
                ? $"reuse {snap.ActiveReusedTokens}/{snap.ActivePromptTokens}"
                : "KV cache hit";
        }
        else if (snap.KvCacheUsagePercent is double kvUse)
        {
            AgentsAndApiTabView.EngineTelKvText.Text = $"{kvUse:F1}%";
            AgentsAndApiTabView.EngineTelKvSubText.Text = "занято KV-кэша";
        }
        else
        {
            AgentsAndApiTabView.EngineTelKvText.Text = "—";
            AgentsAndApiTabView.EngineTelKvSubText.Text = "нет данных";
        }

        if (snap.DraftAcceptPercent is double mtpPct)
        {
            AgentsAndApiTabView.EngineTelMtpText.Text = $"{mtpPct:F1}%";
            AgentsAndApiTabView.EngineTelMtpSubText.Text = "MTP accept rate";
        }
        else
        {
            AgentsAndApiTabView.EngineTelMtpText.Text = "—";
            AgentsAndApiTabView.EngineTelMtpSubText.Text = snap.EngineKind == "strata" ? "MTP выкл / н/д" : "только Strata";
        }

        AgentsAndApiTabView.EngineTelSessionText.Text = snap.TotalRequests > 0
            ? $"{snap.TotalRequests} req"
            : (snap.TotalOutputTokens > 0 ? $"{snap.TotalOutputTokens:N0} tok" : "онлайн");
        AgentsAndApiTabView.EngineTelSessionSubText.Text = snap.TotalOutputTokens > 0
            ? $"выдано {snap.TotalOutputTokens:N0} tok"
            : (snap.TotalPromptTokens > 0 ? $"промпт {snap.TotalPromptTokens:N0} tok" : "ждёт запросов");

        // Render recent completed requests (only rebuild when signature changes)
        if (snap.RecentRequests.Count == 0)
        {
            AgentsAndApiTabView.EngineTelRecentSection.Visibility = Visibility.Collapsed;
            _lastRenderedRecentRequestsSig = "";
        }
        else
        {
            string sig = string.Join('|', snap.RecentRequests.Select(r => $"{r.Id}:{r.OutputTokens}:{r.DecodeTokPerSec:F1}"));
            if (sig != _lastRenderedRecentRequestsSig)
            {
                _lastRenderedRecentRequestsSig = sig;
                AgentsAndApiTabView.EngineTelRecentPanel.Children.Clear();
                var monoFont = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily");
                var textPrimary = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
                var textSecondary = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
                var textMuted = (System.Windows.Media.Brush)FindResource("TextMutedBrush");
                var surface2 = (System.Windows.Media.Brush)FindResource("Surface2Brush");
                var borderSubtle = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");

                foreach (var req in snap.RecentRequests.Take(5))
                {
                    string kvPart = req.KvReusePercent is double kv ? $" · KV {kv:F0}%" : "";
                    string mtpPart = req.DraftAcceptPercent is double da ? $" · MTP {da:F0}%" : "";
                    string prefillPart = req.PrefillTokPerSec > 0.05 ? $" · prefill {req.PrefillTokPerSec:F0}" : "";

                    var row = new Border
                    {
                        Background = surface2,
                        BorderBrush = borderSubtle,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(9, 4, 9, 4),
                        Margin = new Thickness(0, 0, 0, 4)
                    };
                    var dp = new DockPanel();
                    var right = new TextBlock
                    {
                        Text = $"{req.DecodeTokPerSec:F1} tok/s{prefillPart}{kvPart}{mtpPart}",
                        FontFamily = monoFont,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = textPrimary,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    DockPanel.SetDock(right, Dock.Right);
                    dp.Children.Add(right);

                    var left = new TextBlock
                    {
                        Text = $"{req.Timestamp:HH:mm:ss}  ·  in {req.PromptTokens} (reused {req.ReusedTokens}) → out {req.OutputTokens} tok  ·  {req.DurationSeconds:F1}s",
                        FontFamily = monoFont,
                        FontSize = 11,
                        Foreground = textSecondary,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0)
                    };
                    dp.Children.Add(left);
                    row.Child = dp;
                    AgentsAndApiTabView.EngineTelRecentPanel.Children.Add(row);
                }
            }
            AgentsAndApiTabView.EngineTelRecentSection.Visibility = Visibility.Visible;
        }
    }

    private static PointCollection ToPointCollection(List<(double X, double Y)> pts)
    {
        var pc = new PointCollection(pts.Count);
        foreach (var (x, y) in pts)
            pc.Add(new System.Windows.Point(x, y));
        pc.Freeze();
        return pc;
    }

    private async Task CheckLlmIdleAutoUnloadAsync(Dictionary<string, bool> statuses, SystemMetrics m)
    {
        int limitMin = HubConfig.Current.LlmIdleUnloadMinutes;
        bool llmRunning = statuses.GetValueOrDefault("qwen");

        if (limitMin <= 0 || !llmRunning)
        {
            if (LlmIdleStatusText is not null && limitMin > 0 && !llmRunning)
                LlmIdleStatusText.Text = $"Авто-выгрузка активна ({limitMin} мин) • LLM сейчас остановлена.";
            return;
        }

        // Reset activity timestamp if any local AI workflow (including Alt+Space overlay) is busy OR GPU compute is active
        if (AssistantOverlayWindow.LastActivityUtc > _lastLlmActivityUtc)
            _lastLlmActivityUtc = AssistantOverlayWindow.LastActivityUtc;

        bool busyNow = _localChatBusy || _directorBusy || _storyBusy || AssistantOverlayWindow.IsBusyGlobal
            || _lastInferenceSnapshot.IsGenerating
            || (m.Gpu is not null && m.Gpu.UtilPct >= 15);
        if (busyNow)
        {
            _lastLlmActivityUtc = DateTime.UtcNow;
            if (LlmIdleStatusText is not null)
                LlmIdleStatusText.Text = $"Авто-выгрузка ({limitMin} мин) • LLM активна сейчас.";
            return;
        }

        double idleMin = (DateTime.UtcNow - _lastLlmActivityUtc).TotalMinutes;
        double remainMin = Math.Max(0, limitMin - idleMin);

        if (LlmIdleStatusText is not null)
            LlmIdleStatusText.Text = $"Авто-выгрузка активна • до освобождения VRAM осталось ~{Math.Ceiling(remainMin):0} мин.";

        if (idleMin < limitMin || _idleUnloadInProgress) return;

        _idleUnloadInProgress = true;
        try
        {
            await _manager.StopServiceAsync("qwen");
            _lastLlmActivityUtc = DateTime.UtcNow;
            StatusFooterText.Text = $"LLM автоматически выгружена из VRAM после {limitMin} мин простоя.";
            ShowToast($"LLM выгружена из VRAM ({limitMin} мин простоя)", "info");
        }
        catch { }
        finally
        {
            _idleUnloadInProgress = false;
        }
    }

    internal void CfgLlmIdleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressIdleComboChange || !IsLoaded) return;
        if (CfgLlmIdleCombo?.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag as string, out int mins)) mins = 0;

        HubConfig.Current.LlmIdleUnloadMinutes = Math.Clamp(mins, 0, 240);
        HubConfig.Save();
        _lastLlmActivityUtc = DateTime.UtcNow;

        if (LlmIdleStatusText is not null)
        {
            LlmIdleStatusText.Text = mins > 0
                ? $"Авто-выгрузка включена: llama-server остановится через {mins} мин бездействия."
                : "Авто-выгрузка отключена — LLM работает до ручной остановки или запуска ComfyUI.";
        }
        ShowToast(mins > 0 ? $"Авто-выгрузка VRAM: через {mins} мин" : "Авто-выгрузка VRAM отключена", "success");
    }

    internal void ExportProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Экспорт профиля Brazhnichenko Hub",
            Filter = "ZIP-архив профиля|*.zip",
            FileName = $"BrazhnichenkoHub-Backup-{DateTime.Now:yyyyMMdd-HHmm}.zip"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string ver = AppUpdateService.CurrentVersion;
            var manifest = ProfileBackupService.ExportProfileZip(dlg.FileName, ver);
            StatusFooterText.Text = $"Профиль экспортирован ({manifest.IncludedFiles.Count} файлов): {dlg.FileName}";
            ShowToast($"Профиль сохранён ({manifest.IncludedFiles.Count} файлов)", "success");
        }
        catch (Exception ex)
        {
            HubDialogWindow.Show(ex.Message, "Ошибка экспорта профиля", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal void ImportProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Импорт профиля Brazhnichenko Hub",
            Filter = "ZIP-архив профиля|*.zip|Все файлы|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        var confirm = HubDialogWindow.Show(
            $"Восстановить настройки, пресеты, диалоги Чата, историю промптов и избранное из файла:\n{Path.GetFileName(dlg.FileName)}?\n\nТекущие файлы профиля будут перезаписаны.",
            "Импорт профиля Brazhnichenko Hub",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var res = ProfileBackupService.ImportProfileZip(dlg.FileName);
            LoadSettingsForm();
            SyncLlmIdleComboFromConfig();
            InitLocalChat();
            InitQueueAndPresets();
            _ = RefreshStatusAsync();

            StatusFooterText.Text = $"Профиль восстановлен ({res.RestoredFileCount} файлов): {string.Join(", ", res.RestoredFiles)}";
            ShowToast($"Профиль импортирован ({res.RestoredFileCount} файлов)!", "success");
        }
        catch (Exception ex)
        {
            HubDialogWindow.Show(ex.Message, "Ошибка импорта профиля", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
