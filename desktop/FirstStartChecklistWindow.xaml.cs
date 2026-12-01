using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LocalAIHub.Services;

namespace LocalAIHub;

public partial class FirstStartChecklistWindow : Window
{
    private readonly AiServiceManager _manager;
    private readonly HuggingFaceClient _hfClient = new();
    private readonly Func<Task> _installLlama;
    private readonly Action _openCatalogLlm;
    private readonly Func<Task> _installWhisper;
    private readonly Func<Task> _installPiper;
    private readonly Func<Task> _installComfy;
    private readonly Func<HardwareProfile?> _getHardware;
    private readonly Action? _onHfChanged;
    private bool _suppressCheckEvent;

    public FirstStartChecklistWindow(
        AiServiceManager manager,
        Func<HardwareProfile?> getHardware,
        Func<Task> installLlama,
        Action openCatalogLlm,
        Func<Task> installWhisper,
        Func<Task> installPiper,
        Func<Task> installComfy,
        Action? onHfChanged = null)
    {
        InitializeComponent();
        _manager = manager;
        _getHardware = getHardware;
        _installLlama = installLlama;
        _openCatalogLlm = openCatalogLlm;
        _installWhisper = installWhisper;
        _installPiper = installPiper;
        _installComfy = installComfy;
        _onHfChanged = onHfChanged;

        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarMode(this, !ThemeManager.Current.IsLight);

        _suppressCheckEvent = true;
        ShowOnStartupCheck.IsChecked = HubConfig.Current.ShowFirstStartGuideOnLaunch;
        _suppressCheckEvent = false;

        RefreshChecklist();
    }

    public void RefreshChecklist()
    {
        ChecklistPanel.Children.Clear();

        var rt = RuntimeInstaller.GetStatus();
        var llmModels = _manager.GetAvailableLlmModels();
        var voice = LocalVoiceService.GetStatus();
        var sherpa = SherpaDesktopSttEngine.GetStatus();
        bool anySttReady = sherpa.AnyReady || voice.WhisperReady;
        bool hfConnected = !string.IsNullOrWhiteSpace(HubConfig.GetHuggingFaceToken());
        var hw = _getHardware();
        bool isNvidia = RuntimeInstaller.IsNvidiaGpu(hw);

        if (hw is not null)
        {
            HwLineText.Text = $"Оборудование: {hw.OverallTierSummaryRu}";
        }

        int coreDone = (hfConnected ? 1 : 0) + (rt.LlamaInstalled ? 1 : 0) + (llmModels.Count > 0 ? 1 : 0) + (anySttReady ? 1 : 0);
        int totalDone = coreDone + (voice.PiperReady ? 1 : 0) + (rt.ComfyInstalled ? 1 : 0);
        ReadinessSummaryBadge.Text = coreDone == 4
            ? $"✓ БАЗА ГОТОВА ({totalDone}/6)"
            : $"БАЗА: {coreDone}/4 · ВСЕГО {totalDone}/6";
        ReadinessSummaryBadge.Foreground = ThemeManager.GetBrush(coreDone == 4 ? "SuccessBrush" : "AccentBrush");

        // Step 1: Hugging Face token (critical for fast downloads + gated models!)
        AddHuggingFaceCard(hfConnected);

        AddModuleCard(
            stepTag: "БАЗА · 2",
            title: isNvidia ? "Движок llama.cpp (NVIDIA CUDA)" : "Движок llama.cpp (Vulkan GPU)",
            purpose: "Необходим для локального чата, ассистента Alt+Space и умного оформления заметок. Подбирает CUDA или Vulkan автоматически.",
            installed: rt.LlamaInstalled,
            installedDetail: rt.LlamaInstalled ? $"Установлен: {rt.LlamaExePath}" : "Не установлен (~50–620 МБ)",
            required: true,
            actionLabel: "Установить llama.cpp",
            onAction: async btn =>
            {
                btn.IsEnabled = false;
                LiveStatusText.Text = "Запуск установки llama.cpp...";
                await _installLlama();
                RefreshChecklist();
            });

        AddModuleCard(
            stepTag: "БАЗА · 3",
            title: "Языковая модель LLM (например, Qwen 3 4B / Gemma 3)",
            purpose: "Мозг чата и персонального ассистента: отвечает на вопросы, ищет в сети, смотрит экран и структурирует заметки (.md). Для ноутбука оптимальна 4B (2.3 ГБ).",
            installed: llmModels.Count > 0,
            installedDetail: llmModels.Count > 0
                ? $"Найдено моделей: {llmModels.Count} ({llmModels[0].DisplayName})"
                : "Модели .gguf не скачаны — открой каталог и скачай рекомендованную под твой GPU",
            required: true,
            actionLabel: "Открыть каталог LLM",
            onAction: _ =>
            {
                _openCatalogLlm();
                Close();
                return Task.CompletedTask;
            });

        AddModuleCard(
            stepTag: "БАЗА · 4",
            title: "Офлайн-голос GigaAM v2 RU (Sherpa-ONNX, как на Android)",
            purpose: "Мгновенная офлайн-диктовка (~0.2 с) с авто-стопом по паузе для кнопки «Голос» в ассистенте Alt+Space.",
            installed: anySttReady,
            installedDetail: sherpa.AnyReady
                ? $"Установлен: {sherpa.ActiveModelLabel} — мгновенная диктовка готова"
                : (voice.WhisperReady ? "Установлен Whisper STT (можно также добавить GigaAM v2 в Настройках)" : "Не установлен — установи GigaAM v2 (~230 МБ) для мгновенной диктовки"),
            required: true,
            actionLabel: "Установить GigaAM v2 (~230 МБ)",
            onAction: async btn =>
            {
                btn.IsEnabled = false;
                btn.Content = "Установка GigaAM v2...";
                LiveStatusText.Text = "Скачивание Sherpa-ONNX + GigaAM v2 Russian (~230 МБ)...";
                await _installWhisper();
                RefreshChecklist();
                LiveStatusText.Text = "Готово! Статусы обновлены.";
            });

        AddModuleCard(
            stepTag: "ОПЦИОНАЛЬНО",
            title: "Офлайн-озвучка ответов (Piper HD TTS, ~80 МБ)",
            purpose: "Натуральный русский нейро-голос для озвучки ответов ассистента и озвучки видео-историй. Без него работает базовый Windows TTS.",
            installed: voice.PiperReady,
            installedDetail: voice.PiperReady ? "Установлен (русский нейро-голос готов)" : "Не установлен (опционально)",
            required: false,
            actionLabel: "Установить Piper HD (~80 МБ)",
            onAction: async btn =>
            {
                btn.IsEnabled = false;
                btn.Content = "Установка Piper...";
                LiveStatusText.Text = "Установка Piper HD TTS (~80 МБ)...";
                await _installPiper();
                RefreshChecklist();
                LiveStatusText.Text = "Готово! Статусы обновлены.";
            });

        AddModuleCard(
            stepTag: "ОПЦИОНАЛЬНО",
            title: "Студия фото и видео (ComfyUI, ~2 ГБ)",
            purpose: isNvidia
                ? "Нужен только если планируешь генерировать фото и видео (FLUX 3, Z-Image, Wan 2.2, LTX-2.5)."
                : "Нужен только для генерации фото/видео (рассчитан на NVIDIA CUDA; на Intel/AMD ноутбуке для ассистента и чата НЕ требуется).",
            installed: rt.ComfyInstalled,
            installedDetail: rt.ComfyInstalled ? $"Установлен: {rt.ComfyRootDir}" : "Не установлен (опционально)",
            required: false,
            actionLabel: "Установить ComfyUI",
            onAction: async btn =>
            {
                btn.IsEnabled = false;
                LiveStatusText.Text = "Запуск установки ComfyUI...";
                await _installComfy();
                RefreshChecklist();
            });
    }

    private void AddHuggingFaceCard(bool connected)
    {
        var monoFont = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily");

        var card = new Border
        {
            Background = ThemeManager.GetBrush("Surface1Brush"),
            BorderBrush = ThemeManager.GetBrush(connected ? "SuccessBrush" : "AccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(14, 11, 14, 12),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var root = new StackPanel();

        var topDock = new DockPanel();
        var badgeText = new TextBlock
        {
            Text = connected ? "✓ ПОДКЛЮЧЕНО" : "○ НУЖНО ДЛЯ БЫСТРОЙ СКАЧКИ",
            FontSize = 10,
            FontFamily = monoFont,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeManager.GetBrush(connected ? "SuccessBrush" : "AccentBrush")
        };
        var badge = new Border
        {
            Background = ThemeManager.GetBrush(connected ? "SuccessTintBrush" : "AccentTintBrush"),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Child = badgeText
        };
        DockPanel.SetDock(badge, Dock.Right);
        topDock.Children.Add(badge);

        var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titleRow.Children.Add(new Border
        {
            Background = ThemeManager.GetBrush("Surface2Brush"),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "БАЗА · 1",
                FontSize = 9.5,
                FontFamily = monoFont,
                Foreground = ThemeManager.GetBrush("TextSecondaryBrush")
            }
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = "Вход в Hugging Face (высокая скорость скачивания моделей)",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeManager.GetBrush("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        topDock.Children.Add(titleRow);
        root.Children.Add(topDock);

        root.Children.Add(new TextBlock
        {
            Text = "Без токена Hugging Face сильно режет скорость скачивания весов (иногда до 1–3 МБ/с) и блокирует закрытые модели (Gemma, Llama, FLUX). Создай бесплатный Read-токен и вставь сюда один раз.",
            FontSize = 12,
            Foreground = ThemeManager.GetBrush("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 8)
        });

        var detailText = new TextBlock
        {
            Text = connected
                ? "Токен Hugging Face сохранён (зашифрован DPAPI) — скачивание работает на полной скорости."
                : "Токен не подключён — рекомендуем подключить до загрузки первой модели.",
            FontSize = 11,
            FontFamily = monoFont,
            Foreground = ThemeManager.GetBrush(connected ? "SuccessBrush" : "TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, connected ? 0 : 8)
        };
        root.Children.Add(detailText);

        if (!connected)
        {
            var inputGrid = new Grid();
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var boxHost = new Grid();
            var tokenBox = new PasswordBox
            {
                Height = 32,
                MinWidth = 220,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = ThemeManager.GetBrush("WellBrush"),
                Foreground = ThemeManager.GetBrush("TextPrimaryBrush"),
                BorderBrush = ThemeManager.GetBrush("BorderDefaultBrush"),
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 12,
                FontFamily = monoFont
            };
            var placeholder = new TextBlock
            {
                Text = "hf_... — вставь Read-токен Hugging Face",
                FontSize = 11.5,
                FontFamily = monoFont,
                Foreground = ThemeManager.GetBrush("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 10, 0),
                IsHitTestVisible = false
            };
            tokenBox.PasswordChanged += (_, _) =>
                placeholder.Visibility = string.IsNullOrEmpty(tokenBox.Password) ? Visibility.Visible : Visibility.Collapsed;

            boxHost.Children.Add(tokenBox);
            boxHost.Children.Add(placeholder);
            Grid.SetColumn(boxHost, 0);
            inputGrid.Children.Add(boxHost);

            var btns = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var connectBtn = new System.Windows.Controls.Button
            {
                Content = "Подключить",
                Style = (Style)FindResource("SuccessButton"),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12,
                Margin = new Thickness(0, 0, 6, 0)
            };
            var openBtn = new System.Windows.Controls.Button
            {
                Content = "HF Tokens ↗",
                Style = (Style)FindResource("DarkButton"),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12
            };
            openBtn.Click += (_, _) => AiServiceManager.OpenSafeUrl("https://huggingface.co/settings/tokens");
            connectBtn.Click += async (_, _) =>
            {
                string tok = tokenBox.Password.Trim();
                if (string.IsNullOrWhiteSpace(tok))
                {
                    LiveStatusText.Text = "Вставь токен hf_... в поле выше (кнопка «HF Tokens ↗» откроет страницу создания).";
                    tokenBox.Focus();
                    return;
                }
                connectBtn.IsEnabled = false;
                connectBtn.Content = "Проверка...";
                LiveStatusText.Text = "Проверка токена Hugging Face...";
                try
                {
                    var info = await _hfClient.VerifyTokenAsync(tok);
                    if (!info.Connected)
                    {
                        LiveStatusText.Text = $"Ошибка HF: {info.Error ?? "неверный токен"}";
                        detailText.Text = $"Ошибка проверки: {info.Error ?? "неверный токен"}";
                        detailText.Foreground = ThemeManager.GetBrush("DangerBrush");
                        connectBtn.IsEnabled = true;
                        connectBtn.Content = "Подключить";
                        return;
                    }
                    HubConfig.SaveHuggingFaceToken(tok);
                    LiveStatusText.Text = $"Hugging Face подключён: @{info.Username ?? "ok"} — максимальная скорость активна!";
                    _onHfChanged?.Invoke();
                    RefreshChecklist();
                }
                catch (Exception ex)
                {
                    LiveStatusText.Text = $"Ошибка HF: {ex.Message}";
                    connectBtn.IsEnabled = true;
                    connectBtn.Content = "Подключить";
                }
            };

            btns.Children.Add(connectBtn);
            btns.Children.Add(openBtn);
            Grid.SetColumn(btns, 1);
            inputGrid.Children.Add(btns);

            root.Children.Add(inputGrid);
        }

        card.Child = root;
        ChecklistPanel.Children.Add(card);
    }

    private void AddModuleCard(
        string stepTag,
        string title,
        string purpose,
        bool installed,
        string installedDetail,
        bool required,
        string actionLabel,
        Func<System.Windows.Controls.Button, Task> onAction)
    {
        var monoFont = (System.Windows.Media.FontFamily)FindResource("MonoFontFamily");

        var card = new Border
        {
            Background = ThemeManager.GetBrush("Surface1Brush"),
            BorderBrush = ThemeManager.GetBrush(installed ? "SuccessBrush" : (required ? "AccentBrush" : "BorderDefaultBrush")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var dock = new DockPanel();

        var rightCol = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(rightCol, Dock.Right);

        var statusBadge = new Border
        {
            Background = ThemeManager.GetBrush(installed ? "SuccessTintBrush" : (required ? "AccentTintBrush" : "Surface2Brush")),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Child = new TextBlock
            {
                Text = installed ? "✓ УСТАНОВЛЕНО" : (required ? "○ НУЖНО ДЛЯ СТАРТА" : "○ ОПЦИОНАЛЬНО"),
                FontSize = 10,
                FontFamily = monoFont,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeManager.GetBrush(installed ? "SuccessBrush" : (required ? "AccentBrush" : "TextMutedBrush"))
            }
        };
        rightCol.Children.Add(statusBadge);

        if (!installed)
        {
            var btn = new System.Windows.Controls.Button
            {
                Content = actionLabel,
                Style = (Style)FindResource(required ? "SuccessButton" : "DarkButton"),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 7, 0, 0)
            };
            btn.Click += async (_, _) => await onAction(btn);
            rightCol.Children.Add(btn);
        }

        dock.Children.Add(rightCol);

        var leftCol = new StackPanel();
        var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titleRow.Children.Add(new Border
        {
            Background = ThemeManager.GetBrush("Surface2Brush"),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = stepTag,
                FontSize = 9.5,
                FontFamily = monoFont,
                Foreground = ThemeManager.GetBrush("TextSecondaryBrush")
            }
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeManager.GetBrush("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        leftCol.Children.Add(titleRow);

        leftCol.Children.Add(new TextBlock
        {
            Text = purpose,
            FontSize = 12,
            Foreground = ThemeManager.GetBrush("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 4)
        });
        leftCol.Children.Add(new TextBlock
        {
            Text = installedDetail,
            FontSize = 11,
            FontFamily = monoFont,
            Foreground = ThemeManager.GetBrush(installed ? "SuccessBrush" : "TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        dock.Children.Add(leftCol);
        card.Child = dock;
        ChecklistPanel.Children.Add(card);
    }

    private void ShowOnStartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressCheckEvent) return;
        HubConfig.Current.ShowFirstStartGuideOnLaunch = ShowOnStartupCheck.IsChecked == true;
        HubConfig.Save();
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshChecklist();
        LiveStatusText.Text = "Статусы модулей обновлены.";
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        HubConfig.Current.FirstRunCompleted = true;
        HubConfig.Save();
        Close();
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
