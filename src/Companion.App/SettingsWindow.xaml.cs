using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Companion.Core;
using Microsoft.Win32;

namespace Companion;

/// <summary>Что окну настроек нужно от MainWindow: применение, проверка микрофона, память, позиция и сводка.</summary>
public sealed record SettingsWindowOptions
{
    /// <summary>Сохранить и применить черновик. Возвращает текст для полосы уведомлений.</summary>
    public Func<AppSettings, string>? Apply { get; init; }

    /// <summary>Проверить микрофон (3 секунды) и вернуть итог для уведомления.</summary>
    public Func<Task<string>>? TestMicrophone { get; init; }

    /// <summary>Стереть память и историю. Возвращает текст для уведомления.</summary>
    public Func<string>? ForgetAll { get; init; }

    /// <summary>Вернуть Фам в правый нижний угол экрана.</summary>
    public Action? ResetPosition { get; init; }

    /// <summary>Сводка для раздела «Обзор».</summary>
    public Func<SettingsOverviewInfo>? GetOverview { get; init; }

    /// <summary>Текущий кадр Фам для карточки в «Обзоре» и предпросмотра масштаба.</summary>
    public Func<ImageSource?>? GetSpritePreview { get; init; }
}

/// <summary>
/// Окно настроек Фам в духе CapriCore: тёмная палитра с розово-красными акцентами,
/// сайдбар с группами и поиском, карточки настроек и применение черновика по кнопке.
/// </summary>
public partial class SettingsWindow : Window
{
    private enum NoticeKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    private sealed record MicOption(string Value, string Label);

    /// <summary>Контролы одной панели «модель не скачана / скачивается» под списком моделей.</summary>
    private sealed record ModelDownloadUi(
        ComboBox Combo,
        Border Panel,
        TextBlock Text,
        Button Button,
        Grid ProgressRow,
        ProgressBar Progress,
        TextBlock Percent,
        TextBlock Detail);

    /// <summary>Состояние проверки и скачивания для одной модели: разговорной или зрячей.</summary>
    private sealed class ModelSlot
    {
        public bool Pulling;
        public string PullModel = "";
        public ModelPullProgress? Progress;
        public CancellationTokenSource? PullCts;
        public string? Error;
        public string ErrorModel = "";
        public string Key = "";
        public bool Checked;
        public bool? Installed;
        public bool Checking;
        // сглаженная скорость скачивания (байт/с) и опорная точка для её расчёта
        public long SpeedBytes;
        public long SpeedLastCompleted;
        public long SpeedLastTicks;
        public int Version;
    }

    private readonly SettingsDraft _draft;
    private readonly SettingsWindowOptions _options;
    private readonly ModelSlot _chatSlot = new();
    private readonly ModelSlot _visionSlot = new();
    private ModelDownloadUi? _chatDownloadUi;
    private ModelDownloadUi? _visionDownloadUi;
    private bool _windowClosed;

    private readonly DispatcherTimer _noticeTimer;
    private readonly DispatcherTimer _forgetTimer;
    private readonly DispatcherTimer _highlightTimer;

    private readonly Dictionary<string, RadioButton> _navButtons = new();
    private readonly Dictionary<string, FrameworkElement> _panels = new();
    private readonly Dictionary<string, FrameworkElement> _anchors = new();

    private const string DefaultVoiceLaunchHint =
        "Например: фраза «открой доту», путь F:\\SteamLibrary\\steamapps\\common\\dota 2 beta\\game\\bin\\win64\\dota2.exe.";

    private List<MicOption> _micOptions = new();
    private string _currentSection = "overview";
    private int _editingVoiceLaunchIndex = -1;
    private string? _highlightedSettingId;
    private FrameworkElement? _highlightedElement;
    private int _searchResultsCount;
    private bool _loading;
    private bool _navSyncing;
    private bool _closeArmed;
    private bool _allowClose;
    private bool _forgetArmed;
    private bool _testingMic;

    // цвета уведомлений
    private static readonly Brush InfoBackground = Frozen(0x1F, 0xFF, 0x80, 0x95);
    private static readonly Brush InfoBorder = Frozen(0x66, 0xFF, 0x80, 0x95);
    private static readonly Brush InfoText = Frozen(0xFF, 0xF0, 0xD7, 0xDC);
    private static readonly Brush SuccessBackground = Frozen(0x1F, 0x3D, 0xDC, 0x97);
    private static readonly Brush SuccessBorder = Frozen(0x88, 0x3D, 0xDC, 0x97);
    private static readonly Brush SuccessText = Frozen(0xFF, 0xBD, 0xF5, 0xE2);
    private static readonly Brush WarningBackground = Frozen(0x1F, 0xFF, 0xC8, 0x57);
    private static readonly Brush WarningBorder = Frozen(0x99, 0xFF, 0xC8, 0x57);
    private static readonly Brush WarningText = Frozen(0xFF, 0xFF, 0xE6, 0xB0);
    private static readonly Brush ErrorBackground = Frozen(0x26, 0xFF, 0x33, 0x55);
    private static readonly Brush ErrorBorder = Frozen(0xB3, 0xFF, 0x33, 0x55);
    private static readonly Brush ErrorText = Frozen(0xFF, 0xFF, 0xC2, 0xCC);
    private static readonly Brush GoldBrush = Frozen(0xFF, 0xFF, 0xC8, 0x57);
    private static readonly Brush HighlightBrush = Frozen(0x38, 0xFF, 0x33, 0x55);

    public SettingsWindow(AppSettings settings, SettingsWindowOptions options, string initialSection = "overview")
    {
        // поднимаем флаг до InitializeComponent: XAML выставляет значения контролов и будит обработчики
        _loading = true;
        _options = options;
        _draft = new SettingsDraft(settings);

        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            NoticeBar.Visibility = Visibility.Collapsed;
        };

        _forgetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _forgetTimer.Tick += (_, _) => ResetForgetButton();

        _highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _highlightTimer.Tick += (_, _) =>
        {
            _highlightTimer.Stop();
            ClearHighlight();
        };

        InitializeComponent();

        _chatDownloadUi = new ModelDownloadUi(ModelCombo, ModelDownloadPanel, ModelDownloadText, ModelDownloadButton,
            ModelDownloadProgressRow, ModelDownloadProgress, ModelDownloadPercent, ModelDownloadDetail);
        _visionDownloadUi = new ModelDownloadUi(VisionModelCombo, VisionModelDownloadPanel, VisionModelDownloadText, VisionModelDownloadButton,
            VisionModelDownloadProgressRow, VisionModelDownloadProgress, VisionModelDownloadPercent, VisionModelDownloadDetail);

        // закрыли окно во время скачивания - отменяем pull, уже загруженное Ollama сохранит
        Closed += (_, _) =>
        {
            _windowClosed = true;
            CancelPull(_chatSlot);
            CancelPull(_visionSlot);
        };

        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);

        RegisterPanels();
        RegisterAnchors();
        BuildNav();
        LoadUiFromDraft();
        UpdateDirtyUi();
        SelectSection(initialSection);

        Loaded += (_, _) => RefreshOverview();
    }

    // ---------- публичное состояние (для основного окна и живых тестов) ----------

    public string CurrentSectionId => _currentSection;
    public bool IsDirty => _draft.IsDirty;
    public int SearchResultsCount => _searchResultsCount;
    public string? HighlightedSettingId => _highlightedSettingId;
    public SettingsDraft Draft => _draft;

    /// <summary>Закрыть окно со стороны основного приложения, не спрашивая про несохранённые правки.</summary>
    public void CloseFromOwner()
    {
        _allowClose = true;
        Close();
    }

    // ---------- разметка: панели, якоря поиска, навигация ----------

    private void RegisterPanels()
    {
        _panels["overview"] = Panel_overview;
        _panels["character"] = Panel_character;
        _panels["appearance"] = Panel_appearance;
        _panels["communication"] = Panel_communication;
        _panels["memory"] = Panel_memory;
        _panels["screen"] = Panel_screen;
        _panels["mic"] = Panel_mic;
        _panels["launch"] = Panel_launch;
        _panels["model"] = Panel_model;
        _panels["system"] = Panel_system;
    }

    private void RegisterAnchors()
    {
        _anchors["prompt"] = SystemPromptBox;
        _anchors["temperature"] = RowTemperature;
        _anchors["max-tokens"] = RowMaxTokens;

        _anchors["provider"] = RowProvider;
        _anchors["base-url"] = RowBaseUrl;
        _anchors["api-key"] = RowApiKey;
        _anchors["model"] = RowModel;
        _anchors["ollama-url"] = RowOllamaUrl;
        _anchors["ollama-path"] = RowOllamaPath;

        _anchors["sprite-scale"] = RowSpriteScale;

        _anchors["idle-chatter"] = RowIdleChatter;
        _anchors["proactive"] = RowProactive;
        _anchors["dance"] = RowDance;

        _anchors["memory-enabled"] = RowMemoryEnabled;
        _anchors["memory-db"] = RowMemoryDb;
        _anchors["forget-all"] = RowForgetAll;
        _anchors["mood"] = RowMood;
        _anchors["context"] = RowContext;

        _anchors["screen-vision"] = RowScreenVision;
        _anchors["vision-model"] = RowVisionModel;
        _anchors["web-search"] = RowWebSearch;

        _anchors["microphone"] = RowMic;
        _anchors["mic-test"] = RowMicTest;
        _anchors["wake-word"] = RowWakeWord;
        _anchors["speech-model"] = RowSpeechModel;

        _anchors["voice-launch"] = RowVoiceLaunch;
        _anchors["voice-launch-add"] = RowVoiceLaunchAdd;

        _anchors["autostart"] = RowAutostart;
        _anchors["reset-position"] = RowResetPosition;
        _anchors["system32"] = RowSystem32;
        _anchors["open-json"] = RowOpenJson;
    }

    private void BuildNav()
    {
        NavPanel.Children.Clear();
        _navButtons.Clear();

        foreach (var group in SettingsCatalog.Groups)
        {
            NavPanel.Children.Add(new TextBlock
            {
                Text = group.Label,
                Style = (Style)FindResource("StatLabel"),
                Margin = new Thickness(10, group.Id == "fam" ? 0 : 13, 0, 5)
            });

            foreach (var section in group.Sections)
            {
                var button = new RadioButton
                {
                    Style = (Style)FindResource("NavItem"),
                    GroupName = "FamSettingsNav",
                    Content = section.Title,
                    Tag = section.Id
                };
                button.Checked += OnNavChecked;

                _navButtons[section.Id] = button;
                NavPanel.Children.Add(button);
            }
        }
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (_navSyncing) return;
        if ((sender as FrameworkElement)?.Tag is string id)
            SelectSection(id);
    }

    private void OnQuickNavClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string id)
            SelectSection(id);
    }

    /// <summary>Открыть раздел по id и подсветить его в сайдбаре.</summary>
    public void SelectSection(string sectionId)
    {
        var section = SettingsCatalog.FindSection(sectionId) ?? SettingsCatalog.Sections[0];
        _currentSection = section.Id;

        foreach (var pair in _panels)
            pair.Value.Visibility = pair.Key == section.Id ? Visibility.Visible : Visibility.Collapsed;

        if (_navButtons.TryGetValue(section.Id, out var nav) && nav.IsChecked != true)
        {
            _navSyncing = true;
            try { nav.IsChecked = true; }
            finally { _navSyncing = false; }
        }

        if (section.Id == "overview") RefreshOverview();
        ContentScroll.ScrollToTop();
        ClearHighlight();
    }

    /// <summary>Открыть раздел и (если указан) подсветить нужную строку настроек.</summary>
    public void ShowSetting(string sectionId, string? settingId = null)
    {
        SelectSection(sectionId);
        if (!string.IsNullOrEmpty(settingId)) HighlightSetting(settingId);
    }

    // ---------- поиск по настройкам ----------

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading && !IsLoaded) return;
        UpdateSearchResults();
    }

    private void UpdateSearchResults()
    {
        var query = SearchBox.Text ?? "";
        SearchPlaceholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            _searchResultsCount = 0;
            SearchResultsList.Children.Clear();
            SearchResultsScroll.Visibility = Visibility.Collapsed;
            NavScroll.Visibility = Visibility.Visible;
            return;
        }

        var results = SettingsCatalog.Search(trimmed);
        _searchResultsCount = results.Count;

        SearchResultsList.Children.Clear();
        if (results.Count == 0)
        {
            SearchResultsList.Children.Add(new TextBlock
            {
                Text = "Ничего не найдено. Попробуй «модель», «микрофон» или «память».",
                FontSize = 12,
                Foreground = (Brush)FindResource("MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 4, 8, 0),
                LineHeight = 17
            });
        }
        else
        {
            SearchResultsList.Children.Add(new TextBlock
            {
                Text = $"НАЙДЕНО: {results.Count}",
                Style = (Style)FindResource("StatLabel"),
                Margin = new Thickness(9, 2, 0, 6)
            });

            foreach (var entry in results)
            {
                var section = SettingsCatalog.FindSection(entry.SectionId);

                var text = new StackPanel();
                text.Children.Add(new TextBlock
                {
                    Text = entry.Title,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                text.Children.Add(new TextBlock
                {
                    Text = section is null ? entry.Description : $"{entry.Description} · {section.Title}",
                    FontSize = 10.5,
                    Foreground = (Brush)FindResource("MutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });

                var button = new Button
                {
                    Style = (Style)FindResource("SearchResultButton"),
                    Content = text,
                    Tag = entry
                };
                button.Click += OnSearchResultClick;
                SearchResultsList.Children.Add(button);
            }
        }

        NavScroll.Visibility = Visibility.Collapsed;
        SearchResultsScroll.Visibility = Visibility.Visible;
    }

    private void OnSearchResultClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not SettingsSearchEntry entry) return;

        SearchBox.Text = "";
        ShowSetting(entry.SectionId, entry.Id);
    }

    private void HighlightSetting(string settingId)
    {
        ClearHighlight();
        if (!_anchors.TryGetValue(settingId, out var element)) return;

        _highlightedSettingId = settingId;
        _highlightedElement = element;

        if (element is Panel panel)
            panel.Background = HighlightBrush;
        else if (element is Border border)
            border.Background = HighlightBrush;
        else if (element is Control control)
            control.SetValue(Control.BorderBrushProperty, (Brush)FindResource("AccentHoverBrush"));

        element.BringIntoView();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_highlightedSettingId == settingId) element.BringIntoView();
        }));

        _highlightTimer.Stop();
        _highlightTimer.Start();
    }

    private void ClearHighlight()
    {
        _highlightTimer.Stop();

        if (_highlightedElement is Panel panel)
            panel.Background = Brushes.Transparent;
        else if (_highlightedElement is Border border)
            border.Background = Brushes.Transparent;
        else if (_highlightedElement is Control control)
            control.ClearValue(Control.BorderBrushProperty);

        _highlightedElement = null;
        _highlightedSettingId = null;
    }

    // ---------- загрузка значений в контролы и синхронизация ----------

    private void LoadUiFromDraft()
    {
        _loading = true;
        try
        {
            var v = _draft.Values;

            // Характер
            SystemPromptBox.Text = v.SystemPrompt ?? "";

            TemperatureSlider.Value = Compat.Clamp(v.Temperature, TemperatureSlider.Minimum, TemperatureSlider.Maximum);
            TemperatureValue.Text = Math.Round(v.Temperature, 2).ToString("0.00", CultureInfo.InvariantCulture);

            MaxTokensSlider.Value = Compat.Clamp(v.MaxTokens, MaxTokensSlider.Minimum, MaxTokensSlider.Maximum);
            MaxTokensValue.Text = ((int)Math.Round(MaxTokensSlider.Value)).ToString(CultureInfo.InvariantCulture);

            // Внешность
            SpriteScaleSlider.Value = Compat.Clamp(v.SpriteScale, SpriteScaleSlider.Minimum, SpriteScaleSlider.Maximum);
            SpriteScaleValue.Text = $"{Math.Round(SpriteScaleSlider.Value * 100):0} %";

            // Общение
            IdleChatterToggle.IsChecked = v.IdleChatter;
            ProactiveTalkToggle.IsChecked = v.ProactiveTalk;
            DanceToMusicToggle.IsChecked = v.DanceToMusic;

            // Память и контекст
            MemoryEnabledToggle.IsChecked = v.MemoryEnabled;
            MemoryDbPathBox.Text = v.MemoryDbPath ?? "";
            MoodEnabledToggle.IsChecked = v.MoodEnabled;
            ContextEnabledToggle.IsChecked = v.ContextEnabled;

            // Экран и интернет
            ScreenVisionToggle.IsChecked = v.ScreenVision;
            ReloadVisionModelChoices(v.VisionModel ?? "");
            WebSearchToggle.IsChecked = v.WebSearch;

            // Слух и микрофон
            ReloadMicOptions(v.MicrophoneDevice ?? "");
            WakeWordToggle.IsChecked = v.WakeWord;
            SpeechModelBox.Text = v.SpeechModel ?? "";

            // Голосовой запуск
            ResetVoiceLaunchForm();
            RefreshVoiceLaunchList();

            // Модель и сервер
            var cloud = string.Equals(v.Provider, "cloud", StringComparison.OrdinalIgnoreCase);
            ProviderLocal.IsChecked = !cloud;
            ProviderCloud.IsChecked = cloud;
            BaseUrlBox.Text = v.BaseUrl ?? "";
            ApiKeyBox.Password = v.ApiKey ?? "";
            ReloadChatModelChoices(v.Model ?? "");
            OllamaUrlBox.Text = v.OllamaUrl ?? "";
            OllamaPathBox.Text = v.OllamaPath ?? "";

            // Система (автозапуск живёт в реестре, а не в settings.json)
            AutostartToggle.IsChecked = Autostart.IsEnabled();
        }
        finally
        {
            _loading = false;
        }

        UpdatePromptMeta();
        UpdateProviderUi();
        UpdateScreenVisionUi();
        UpdateScalePreview();
        UpdateMemoryPathPreview();
    }

    private void ReloadMicOptions(string selectedValue)
    {
        var options = new List<MicOption>
        {
            new("", "Автоматически (по умолчанию Windows)")
        };

        try
        {
            foreach (var device in AudioInput.List())
            {
                var label = device.Name + (device.IsDefault ? "  ·  по умолчанию" : "");
                options.Add(new MicOption(device.Name, label));
            }
        }
        catch
        {
            // нет доступа к звуковой подсистеме - останется только «Автоматически»
        }

        if (!string.IsNullOrWhiteSpace(selectedValue) && !options.Any(o => o.Value == selectedValue))
            options.Add(new MicOption(selectedValue, selectedValue + "  ·  не найдено"));

        _micOptions = options;

        var wasLoading = _loading;
        _loading = true;
        try
        {
            MicCombo.ItemsSource = null;
            MicCombo.ItemsSource = options;
            MicCombo.SelectedItem = options.FirstOrDefault(o => o.Value == selectedValue) ?? options[0];
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void UpdatePromptMeta()
    {
        var text = SystemPromptBox.Text ?? "";
        PromptLengthText.Text = $"{text.Length} символов";

        var isDefault = string.Equals(text.Trim(), AppSettings.DefaultSystemPrompt.Trim(), StringComparison.Ordinal);
        PromptStateText.Text = isDefault ? "ЗАВОДСКОЙ ХАРАКТЕР" : "СВОЙ ВАРИАНТ";
        PromptStateText.Foreground = isDefault ? (Brush)FindResource("AccentSoftBrush") : GoldBrush;
    }

    private void UpdateProviderUi()
    {
        var cloud = string.Equals(_draft.Values.Provider, "cloud", StringComparison.OrdinalIgnoreCase);
        BaseUrlHint.Text = cloud
            ? "Адрес облачного провайдера, например https://api.openai.com/v1."
            : "Для локальной Ollama обычно http://localhost:11434/v1.";
        ApiKeyHint.Text = cloud
            ? "Ключ доступа к облачному API. Хранится в settings.json рядом с приложением."
            : "Для локальной Ollama обычно не нужен. Хранится в settings.json рядом с приложением.";
        ModelRowHint.Text = cloud
            ? "Выбери облачную модель из списка: под списком - что она умеет. Железо не нужно, нужны интернет и API-ключ."
            : "Выбери локальную модель из списка: под списком - сколько ей нужно видеопамяти, ОЗУ и диска и для чего она лучше.";
    }

    private void UpdateScreenVisionUi()
    {
        var on = ScreenVisionToggle.IsChecked == true;
        VisionModelHint.Text = on
            ? "Выбери модель Ollama для разбора скриншотов: в списке - сколько нужно железа и для чего она лучше."
            : "Взгляд на экран выключен - модель не используется. Можно выбрать заранее.";
    }

    // ---------- выбор модели из списка (железо и назначение) ----------

    private void ReloadChatModelChoices(string current)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var choices = ModelCatalog.ChatChoices(current, _draft.Values.Provider);
            ModelCombo.ItemsSource = choices;
            var wanted = (current ?? "").Trim();
            ModelCombo.SelectedItem = choices.FirstOrDefault(o => string.Equals(o.Id, wanted, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        }
        finally
        {
            _loading = wasLoading;
        }

        UpdateChatModelInfo();
        RefreshChatModelInstall();
    }

    private void ReloadVisionModelChoices(string current)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            var choices = ModelCatalog.VisionChoices(current);
            VisionModelCombo.ItemsSource = choices;
            var wanted = (current ?? "").Trim();
            VisionModelCombo.SelectedItem = choices.FirstOrDefault(o => string.Equals(o.Id, wanted, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        }
        finally
        {
            _loading = wasLoading;
        }

        UpdateVisionModelInfo();
        RefreshVisionModelInstall();
    }

    private void UpdateChatModelInfo()
    {
        if (ModelCombo.SelectedItem is not ModelOption option) return;
        ModelInfoHardware.Text = option.Hardware;
        ModelInfoDescription.Text = option.Description;
        ModelInfoHint.Text = option.Hint;
    }

    private void UpdateVisionModelInfo()
    {
        if (VisionModelCombo.SelectedItem is not ModelOption option) return;
        VisionModelInfoHardware.Text = option.Hardware;
        VisionModelInfoDescription.Text = option.Description;
        VisionModelInfoHint.Text = option.Hint;
    }

    private void OnModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (sender is not ComboBox combo || combo.SelectedItem is not ModelOption option) return;

        if (ReferenceEquals(combo, ModelCombo))
        {
            _draft.Values.Model = option.IsPlaceholder ? "" : option.Id;
            UpdateChatModelInfo();
            RefreshChatModelInstall();
        }
        else if (ReferenceEquals(combo, VisionModelCombo))
        {
            _draft.Values.VisionModel = option.IsPlaceholder ? "" : option.Id;
            UpdateVisionModelInfo();
            RefreshVisionModelInstall();
        }
        else
        {
            return;
        }

        MarkEdited();
    }

    // ---------- скачивание моделей из Ollama (кнопка «Скачать модель» и прогресс) ----------

    private static string InstallKey(bool isChat, string? ollamaUrl, string? model) =>
        (isChat ? "chat|" : "vision|") +
        (ollamaUrl ?? "").Trim().TrimEnd('/').ToLowerInvariant() + "|" +
        (model ?? "").Trim().ToLowerInvariant();

    private static void CancelPull(ModelSlot slot)
    {
        try
        {
            slot.PullCts?.Cancel();
        }
        catch
        {
            // скачивание уже завершилось
        }
    }

    private void RefreshChatModelInstall()
    {
        if (_chatDownloadUi is null || _windowClosed) return;

        var option = ModelCombo.SelectedItem as ModelOption;
        if (option is null || option.IsPlaceholder || option.IsCloud)
        {
            _chatSlot.Version++;
            _chatSlot.Checking = false;
            UpdateDownloadUi(_chatSlot, _chatDownloadUi, option, isChat: true);
            return;
        }

        _ = CheckInstalledAsync(_chatSlot, _chatDownloadUi, option, isChat: true);
    }

    private void RefreshVisionModelInstall()
    {
        if (_visionDownloadUi is null || _windowClosed) return;

        var option = VisionModelCombo.SelectedItem as ModelOption;
        if (option is null || option.IsPlaceholder || option.IsCloud)
        {
            _visionSlot.Version++;
            _visionSlot.Checking = false;
            UpdateDownloadUi(_visionSlot, _visionDownloadUi, option, isChat: false);
            return;
        }

        _ = CheckInstalledAsync(_visionSlot, _visionDownloadUi, option, isChat: false);
    }

    /// <summary>Спрашивает у Ollama список скачанных моделей и обновляет панель под списком.</summary>
    private async Task CheckInstalledAsync(ModelSlot slot, ModelDownloadUi ui, ModelOption option, bool isChat)
    {
        var url = (_draft.Values.OllamaUrl ?? "").Trim();
        var key = InstallKey(isChat, url, option.Id);
        var knownSame = slot.Checked && slot.Key == key;
        var version = ++slot.Version;
        slot.Checking = true;
        if (!knownSame)
        {
            // новая модель проверяется молча: старая панель сразу скрывается, без мигания
            slot.Checked = false;
            slot.Installed = null;
            slot.Key = key;
            UpdateDownloadUi(slot, ui, option, isChat);
        }

        IReadOnlyList<string>? installed;
        try
        {
            installed = await ModelDownloader.ListInstalledAsync(url);
        }
        catch
        {
            installed = null;
        }

        if (_windowClosed || version != slot.Version || slot.Pulling) return;

        slot.Checking = false;
        slot.Installed = installed is null ? null : ModelDownloader.IsInstalled(installed, option.Id);
        slot.Checked = true;
        slot.Key = key;
        if (slot.Installed == true && string.Equals(slot.ErrorModel, option.Id, StringComparison.OrdinalIgnoreCase))
        {
            slot.Error = null;
            slot.ErrorModel = "";
        }

        UpdateDownloadUi(slot, ui, ui.Combo.SelectedItem as ModelOption, isChat);
    }

    /// <summary>Показывает под списком: «модель не скачана» с кнопкой, ход скачивания или ошибку.</summary>
    private void UpdateDownloadUi(ModelSlot slot, ModelDownloadUi ui, ModelOption? option, bool isChat)
    {
        if (_windowClosed) return;

        // идёт скачивание - показываем прогресс, даже если выбрана другая модель или облако
        if (slot.Pulling)
        {
            ui.Panel.Visibility = Visibility.Visible;
            var same = option is not null && !option.IsCloud && !option.IsPlaceholder &&
                       string.Equals(option.Id, slot.PullModel, StringComparison.OrdinalIgnoreCase);
            ui.Text.Text = same
                ? $"Скачиваю модель «{slot.PullModel}» - Ollama загрузит её один раз, потом она останется на диске."
                : $"Скачивается модель «{slot.PullModel}». Ты выбрал другую - загрузка продолжится, её можно отменить этой кнопкой.";
            ui.Button.Content = "Отменить";
            ui.Button.Visibility = Visibility.Visible;
            ui.Button.IsEnabled = true;
            ui.ProgressRow.Visibility = Visibility.Visible;

            var p = slot.Progress;
            if (p is not null && p.HasTotal)
            {
                // десятые доли процента: на медленной сети первые проценты идут минутами, и «0 %» выглядит как зависание
                var percent = Compat.Clamp(p.Completed * 100.0 / p.Total, 0.0, 100.0);
                ui.Progress.Value = percent;
                ui.Percent.Text = percent.ToString("0.0", CultureInfo.InvariantCulture) + " %";
            }
            else
            {
                ui.Progress.Value = 0;
                ui.Percent.Text = "…";
            }

            ui.Detail.Visibility = Visibility.Visible;
            ui.Detail.Text = DescribePullProgress(p, slot.SpeedBytes);
            return;
        }

        ui.ProgressRow.Visibility = Visibility.Collapsed;
        ui.Progress.Value = 0;

        if (option is null || option.IsPlaceholder || option.IsCloud)
        {
            ui.Panel.Visibility = Visibility.Collapsed;
            return;
        }

        var key = InstallKey(isChat, _draft.Values.OllamaUrl, option.Id);
        var known = slot.Checked && slot.Key == key;

        // пока идёт проверка, панель не мигает; если Ollama молчит, она появится с кнопкой через таймаут
        if (!known && slot.Checking && slot.Key == key)
        {
            ui.Panel.Visibility = Visibility.Collapsed;
            return;
        }

        if (known && slot.Installed == true)
        {
            ui.Panel.Visibility = Visibility.Collapsed;
            return;
        }

        ui.Panel.Visibility = Visibility.Visible;
        var size = option.DiskGb > 0 ? $" ({option.DiskLabel})" : "";
        ui.Button.Content = "Скачать модель" + size;
        ui.Button.Visibility = Visibility.Visible;
        ui.Button.IsEnabled = true;

        if (known && slot.Installed == false)
            ui.Text.Text = $"Модель «{option.Id}» ещё не скачана в Ollama. Нажми «Скачать модель» - Ollama загрузит её один раз, потом она останется на диске.";
        else
            ui.Text.Text = $"Не удалось проверить, есть ли модель «{option.Id}» в Ollama (сервер не отвечает). Кнопка «Скачать модель» сначала поднимет Ollama, потом загрузит модель.";

        var error = string.Equals(slot.ErrorModel, option.Id, StringComparison.OrdinalIgnoreCase) ? slot.Error : null;
        if (!string.IsNullOrWhiteSpace(error))
        {
            ui.Detail.Visibility = Visibility.Visible;
            ui.Detail.Text = "Прошлая попытка не удалась: " + ShortenDetail(error!, 220);
        }
        else
        {
            ui.Detail.Visibility = Visibility.Collapsed;
            ui.Detail.Text = "";
        }
    }

    private static string DescribePullProgress(ModelPullProgress? progress, long speedBytes = 0)
    {
        if (progress is null) return "Ollama готовится к скачиванию…";

        var status = TranslatePullStatus(progress.Status);
        if (status.Length == 0) status = "Ollama готовится к скачиванию…";
        if (!progress.HasTotal) return speedBytes > 0 ? $"{status} · {FormatSpeed(speedBytes)}" : status;

        var text = $"{status} · {FormatSize(progress.Completed)} из {FormatSize(progress.Total)}";
        var pulling = (progress.Status ?? "").Trim().StartsWith("pulling ", StringComparison.OrdinalIgnoreCase);
        if (pulling && speedBytes > 0)
        {
            text += $" · {FormatSpeed(speedBytes)}";
            var remaining = progress.Total - progress.Completed;
            if (remaining > 0)
            {
                var seconds = (long)Math.Ceiling(remaining / (double)speedBytes);
                text += $" · осталось ≈ {FormatEta(seconds)}";
            }
        }

        return text;
    }

    private static string FormatSize(long bytes)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        if (bytes >= gb) return (bytes / gb).ToString("0.0", CultureInfo.InvariantCulture) + " ГБ";
        var megabytes = bytes / mb;
        return megabytes >= 10
            ? megabytes.ToString("0", CultureInfo.InvariantCulture) + " МБ"
            : megabytes.ToString("0.0", CultureInfo.InvariantCulture) + " МБ";
    }

    private static string FormatSpeed(long bytesPerSecond)
    {
        const double mb = 1024.0 * 1024.0;
        if (bytesPerSecond >= 10 * mb) return (bytesPerSecond / mb).ToString("0", CultureInfo.InvariantCulture) + " МБ/с";
        if (bytesPerSecond >= mb) return (bytesPerSecond / mb).ToString("0.00", CultureInfo.InvariantCulture) + " МБ/с";
        return (bytesPerSecond / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " КБ/с";
    }

    private static string FormatEta(long seconds)
    {
        if (seconds <= 0) return "меньше минуты";
        if (seconds < 60) return "меньше минуты";
        if (seconds < 3600) return $"{seconds / 60} мин";
        var hours = seconds / 3600;
        var minutes = seconds % 3600 / 60;
        if (hours >= 24) return $"{hours / 24} дн {hours % 24} ч";
        return minutes > 0 ? $"{hours} ч {minutes} мин" : $"{hours} ч";
    }

    private static string TranslatePullStatus(string? status)
    {
        var text = (status ?? "").Trim();
        if (text.Length == 0) return "";
        if (text.StartsWith("pulling manifest", StringComparison.OrdinalIgnoreCase)) return "Ollama читает манифест модели…";
        if (text.StartsWith("pulling ", StringComparison.OrdinalIgnoreCase)) return "Ollama скачивает слои модели…";
        if (text.StartsWith("verifying", StringComparison.OrdinalIgnoreCase)) return "Ollama проверяет целостность скачанного…";
        if (text.StartsWith("writing manifest", StringComparison.OrdinalIgnoreCase)) return "Ollama записывает манифест…";
        if (text.StartsWith("removing unused", StringComparison.OrdinalIgnoreCase)) return "Ollama убирает ненужные слои…";
        if (text.StartsWith("success", StringComparison.OrdinalIgnoreCase)) return "Готово";
        return text;
    }

    private static string ShortenDetail(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    private async void OnDownloadChatModelClick(object sender, RoutedEventArgs e) =>
        await OnDownloadButtonClickAsync(_chatSlot, _chatDownloadUi, isChat: true);

    private async void OnDownloadVisionModelClick(object sender, RoutedEventArgs e) =>
        await OnDownloadButtonClickAsync(_visionSlot, _visionDownloadUi, isChat: false);

    /// <summary>
    /// Кнопка под списком: «Скачать модель (X ГБ)» запускает «ollama pull» с прогрессом,
    /// «Отменить» останавливает загрузку (скачанные части Ollama сохранит).
    /// </summary>
    private async Task OnDownloadButtonClickAsync(ModelSlot slot, ModelDownloadUi? ui, bool isChat)
    {
        if (ui is null || _windowClosed) return;

        if (slot.Pulling)
        {
            CancelPull(slot);
            return;
        }

        var option = ui.Combo.SelectedItem as ModelOption;
        if (option is null || option.IsPlaceholder || option.IsCloud) return;

        var settings = _draft.Values.Clone();
        var exe = OllamaLauncher.FindExecutable(settings.OllamaPath);
        if (exe is null)
        {
            slot.Error = "ollama.exe не найден. Укажи путь к нему в разделе «Модель и сервер», поле «Путь к ollama.exe».";
            slot.ErrorModel = option.Id;
            UpdateDownloadUi(slot, ui, option, isChat);
            ShowNotice(slot.Error, NoticeKind.Error);
            return;
        }

        var model = option.Id.Trim();
        var url = (settings.OllamaUrl ?? "").Trim();

        slot.Pulling = true;
        slot.PullModel = model;
        slot.Progress = null;
        slot.SpeedBytes = 0;
        slot.SpeedLastCompleted = 0;
        slot.SpeedLastTicks = 0;
        slot.Error = null;
        slot.ErrorModel = "";
        slot.Version++;
        slot.Checking = false;
        _closeArmed = false;
        slot.PullCts = new CancellationTokenSource();
        var ct = slot.PullCts.Token;

        UpdateDownloadUi(slot, ui, option, isChat);
        ShowNotice($"Скачиваю модель «{model}» - Ollama загрузит её один раз, прогресс будет здесь.", NoticeKind.Info);

        var progress = new Progress<ModelPullProgress>(p =>
        {
            if (_windowClosed || !slot.Pulling) return;
            if (p.HasTotal)
            {
                // скорость считаем по окну примерно в секунду и слегка сглаживаем, чтобы цифра не дёргалась
                var now = Stopwatch.GetTimestamp();
                if (slot.SpeedLastTicks == 0 || p.Completed < slot.SpeedLastCompleted)
                {
                    slot.SpeedLastTicks = now;
                    slot.SpeedLastCompleted = p.Completed;
                    slot.SpeedBytes = 0;
                }
                else
                {
                    var elapsed = (now - slot.SpeedLastTicks) / (double)Stopwatch.Frequency;
                    if (elapsed >= 1.0)
                    {
                        var instant = (p.Completed - slot.SpeedLastCompleted) / elapsed;
                        slot.SpeedBytes = slot.SpeedBytes <= 0
                            ? (long)instant
                            : (long)(slot.SpeedBytes * 0.6 + instant * 0.4);
                        slot.SpeedLastTicks = now;
                        slot.SpeedLastCompleted = p.Completed;
                    }
                }
            }

            slot.Progress = p;
            UpdateDownloadUi(slot, ui, ui.Combo.SelectedItem as ModelOption, isChat);
        });

        ModelPullResult result;
        try
        {
            // если сервер Ollama не запущен - поднимаем его, потом качаем модель
            await OllamaLauncher.EnsureRunningAsync(new LlmClient(settings), settings, log: null, ct);
            result = await ModelDownloader.PullAsync(exe, model, progress, ct);
        }
        catch (OperationCanceledException)
        {
            result = ModelPullResult.Canceled();
        }
        catch (Exception ex)
        {
            result = ModelPullResult.Fail(ex.Message);
        }

        if (_windowClosed) return;

        slot.Pulling = false;
        slot.Progress = null;
        slot.SpeedBytes = 0;
        slot.SpeedLastCompleted = 0;
        slot.SpeedLastTicks = 0;
        try { slot.PullCts?.Dispose(); } catch { /* уже освобождён */ }
        slot.PullCts = null;

        if (result.Success)
        {
            // модель точно появилась в Ollama по этому адресу - панель под списком скрывается
            slot.Checked = true;
            slot.Key = InstallKey(isChat, url, model);
            slot.Installed = true;
            slot.Checking = false;
            slot.Error = null;
            slot.ErrorModel = "";
            UpdateDownloadUi(slot, ui, ui.Combo.SelectedItem as ModelOption, isChat);
            ShowNotice($"Модель «{model}» скачана - Ollama сохранила её на диске, милый.", NoticeKind.Success);
            if (isChat) RefreshChatModelInstall(); else RefreshVisionModelInstall();
            return;
        }

        if (!result.Cancelled)
        {
            slot.Error = string.IsNullOrWhiteSpace(result.Detail) ? "Ollama не смогла скачать модель." : result.Detail;
            slot.ErrorModel = model;
            UpdateDownloadUi(slot, ui, ui.Combo.SelectedItem as ModelOption, isChat);
            ShowNotice($"Не удалось скачать модель «{model}»: {ShortenDetail(slot.Error!, 220)}", NoticeKind.Error);
            return;
        }

        UpdateDownloadUi(slot, ui, ui.Combo.SelectedItem as ModelOption, isChat);
        ShowNotice($"Скачивание модели «{model}» отменено. Уже загруженные части Ollama сохранит и продолжит с них в следующий раз.", NoticeKind.Warning);
    }

    private void UpdateScalePreview()
    {
        var factor = SpriteScaleSlider.Value / 0.8;
        AppearanceScaleTransform.ScaleX = factor;
        AppearanceScaleTransform.ScaleY = factor;
    }

    private void UpdateMemoryPathPreview()
    {
        try
        {
            ResolvedMemoryPathText.Text = "Сейчас: " + AppSettings.ResolveMemoryPath(MemoryDbPathBox.Text ?? "");
        }
        catch
        {
            ResolvedMemoryPathText.Text = "Сейчас: путь не распознан";
        }
    }

    private void UpdateDirtyUi()
    {
        var dirty = _draft.IsDirty;

        ApplyButton.IsEnabled = dirty;
        DiscardButton.IsEnabled = dirty;

        DraftStateText.Text = dirty ? "ЕСТЬ ИЗМЕНЕНИЯ" : "ВСЁ СОХРАНЕНО";
        DraftStateText.Foreground = dirty ? (Brush)FindResource("AccentHoverBrush") : (Brush)FindResource("MutedBrush");
        DraftStatusDot.Fill = dirty ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("MutedBrush");
    }

    private void MarkEdited()
    {
        if (_loading) return;
        _closeArmed = false;
        UpdateDirtyUi();
    }

    private void RefreshOverview()
    {
        if (_options.GetOverview is not null)
        {
            try
            {
                var info = _options.GetOverview();
                OverviewModelText.Text = info.Model;
                OverviewMoodText.Text = info.Mood;
                OverviewMemoryText.Text = info.Memory;
                OverviewGuardText.Text = info.Guard;
                OverviewMicrophoneText.Text = info.Microphone;
                OverviewVisionText.Text = info.Vision;

                GuardStatusText.Text = string.Equals(info.Guard, "спокойна", StringComparison.OrdinalIgnoreCase)
                    ? "Сейчас Фам спокойна."
                    : $"Сейчас: {info.Guard}.";
            }
            catch
            {
                // сводка не должна ронять окно настроек
            }
        }

        ImageSource? preview = null;
        try { preview = _options.GetSpritePreview?.Invoke(); }
        catch { /* без предпросмотра тоже красиво */ }

        HeroSprite.Source = preview;
        AppearanceSprite.Source = preview;
        HeroSprite.Visibility = preview is null ? Visibility.Collapsed : Visibility.Visible;
        AppearanceSprite.Visibility = preview is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- обработчики контролов ----------

    private void OnSystemPromptChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _draft.Values.SystemPrompt = SystemPromptBox.Text;
        UpdatePromptMeta();
        MarkEdited();
    }

    private void OnResetPromptClick(object sender, RoutedEventArgs e)
    {
        if (string.Equals((SystemPromptBox.Text ?? "").Trim(), AppSettings.DefaultSystemPrompt.Trim(), StringComparison.Ordinal))
        {
            ShowNotice("Уже стоит заводской характер Фам.", NoticeKind.Info);
            return;
        }

        SystemPromptBox.Text = AppSettings.DefaultSystemPrompt;
        SystemPromptBox.CaretIndex = 0;
        SystemPromptBox.ScrollToHome();
        ShowNotice("Вернули заводской характер - не забудь нажать «Применить».", NoticeKind.Info);
    }

    private void OnTemperatureChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        var value = Math.Round(TemperatureSlider.Value / 0.05) * 0.05;
        _draft.Values.Temperature = Math.Round(Compat.Clamp(value, 0, 2), 2);
        TemperatureValue.Text = _draft.Values.Temperature.ToString("0.00", CultureInfo.InvariantCulture);
        MarkEdited();
    }

    private void OnMaxTokensChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _draft.Values.MaxTokens = (int)Math.Round(MaxTokensSlider.Value / 64) * 64;
        MaxTokensValue.Text = _draft.Values.MaxTokens.ToString(CultureInfo.InvariantCulture);
        MarkEdited();
    }

    private void OnSpriteScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _draft.Values.SpriteScale = Math.Round(SpriteScaleSlider.Value / 0.05) * 0.05;
        _draft.Values.SpriteScale = Math.Round(_draft.Values.SpriteScale, 2);
        SpriteScaleValue.Text = $"{Math.Round(SpriteScaleSlider.Value * 100):0} %";
        UpdateScalePreview();
        MarkEdited();
    }

    private void OnResetScaleClick(object sender, RoutedEventArgs e)
    {
        SpriteScaleSlider.Value = 0.8;
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        switch ((sender as FrameworkElement)?.Name)
        {
            case nameof(IdleChatterToggle): _draft.Values.IdleChatter = IdleChatterToggle.IsChecked == true; break;
            case nameof(ProactiveTalkToggle): _draft.Values.ProactiveTalk = ProactiveTalkToggle.IsChecked == true; break;
            case nameof(DanceToMusicToggle): _draft.Values.DanceToMusic = DanceToMusicToggle.IsChecked == true; break;
            case nameof(MemoryEnabledToggle): _draft.Values.MemoryEnabled = MemoryEnabledToggle.IsChecked == true; break;
            case nameof(MoodEnabledToggle): _draft.Values.MoodEnabled = MoodEnabledToggle.IsChecked == true; break;
            case nameof(ContextEnabledToggle): _draft.Values.ContextEnabled = ContextEnabledToggle.IsChecked == true; break;
            case nameof(ScreenVisionToggle):
                _draft.Values.ScreenVision = ScreenVisionToggle.IsChecked == true;
                UpdateScreenVisionUi();
                break;
            case nameof(WebSearchToggle): _draft.Values.WebSearch = WebSearchToggle.IsChecked == true; break;
            case nameof(WakeWordToggle): _draft.Values.WakeWord = WakeWordToggle.IsChecked == true; break;
            default: return;
        }

        MarkEdited();
    }

    private void OnTextSettingChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;

        switch ((sender as FrameworkElement)?.Name)
        {
            case nameof(BaseUrlBox): _draft.Values.BaseUrl = BaseUrlBox.Text; break;
            case nameof(OllamaUrlBox):
                _draft.Values.OllamaUrl = OllamaUrlBox.Text;
                // адрес сменился - заново проверяем, какие модели есть по новому адресу
                RefreshChatModelInstall();
                RefreshVisionModelInstall();
                break;
            case nameof(OllamaPathBox): _draft.Values.OllamaPath = OllamaPathBox.Text; break;
            case nameof(SpeechModelBox): _draft.Values.SpeechModel = SpeechModelBox.Text; break;
            case nameof(MemoryDbPathBox):
                _draft.Values.MemoryDbPath = MemoryDbPathBox.Text;
                UpdateMemoryPathPreview();
                break;
            default: return;
        }

        MarkEdited();
    }

    private void OnApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _draft.Values.ApiKey = ApiKeyBox.Password;
        MarkEdited();
    }

    private void OnProviderChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is not RadioButton button || button.IsChecked != true) return;

        _draft.Values.Provider = ReferenceEquals(button, ProviderCloud) ? "cloud" : "local";
        UpdateProviderUi();
        ReloadChatModelChoices(_draft.Values.Model ?? "");
        MarkEdited();
    }

    private void OnMicSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _draft.Values.MicrophoneDevice = (MicCombo.SelectedItem as MicOption)?.Value ?? "";
        MarkEdited();
    }

    private void OnRefreshMicClick(object sender, RoutedEventArgs e)
    {
        var selected = (MicCombo.SelectedItem as MicOption)?.Value ?? _draft.Values.MicrophoneDevice ?? "";
        ReloadMicOptions(selected);
        var found = _micOptions.Count - 1;
        ShowNotice(found > 0 ? $"Список микрофонов обновлён: доступно устройств - {found}." : "Микрофоны не найдены - остаётся автоматический выбор Windows.", found > 0 ? NoticeKind.Info : NoticeKind.Warning);
    }

    private async void OnTestMicClick(object sender, RoutedEventArgs e)
    {
        if (_testingMic) return;

        if (_options.TestMicrophone is null)
        {
            ShowNotice("Проверка микрофона сейчас недоступна.", NoticeKind.Warning);
            return;
        }

        _testingMic = true;
        var oldContent = TestMicButton.Content;
        TestMicButton.Content = "Проверяю… 3 с";
        TestMicButton.IsEnabled = false;

        try
        {
            var result = ((await _options.TestMicrophone()) ?? "").Trim();
            if (result.Length == 0) result = "Проверка завершена.";

            var bad = result.Contains("не слышит", StringComparison.OrdinalIgnoreCase) ||
                      result.Contains("не открылся", StringComparison.OrdinalIgnoreCase) ||
                      result.Contains("не удалась", StringComparison.OrdinalIgnoreCase) ||
                      result.Contains("занята", StringComparison.OrdinalIgnoreCase);

            ShowNotice(result, bad ? NoticeKind.Warning : NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice("Проверка микрофона не удалась: " + ex.Message, NoticeKind.Error);
        }
        finally
        {
            _testingMic = false;
            TestMicButton.Content = oldContent;
            TestMicButton.IsEnabled = true;
        }
    }

    private void OnBrowseSpeechClick(object sender, RoutedEventArgs e)
    {
        var current = (SpeechModelBox.Text ?? "").Trim();
        var full = current.Length == 0 ? "" : Path.IsPathRooted(current) ? current : Path.Combine(AppContext.BaseDirectory, current);

        var dialog = new OpenFileDialog
        {
            Title = "Модель Whisper для распознавания речи",
            Filter = "Модель Whisper (*.bin)|*.bin|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        try
        {
            if (full.Length > 0 && File.Exists(full))
            {
                dialog.InitialDirectory = Path.GetDirectoryName(full);
                dialog.FileName = Path.GetFileName(full);
            }
            else
            {
                var speechDir = Path.Combine(AppContext.BaseDirectory, "assets", "speech");
                if (Directory.Exists(speechDir)) dialog.InitialDirectory = speechDir;
            }
        }
        catch
        {
            // начальная папка необязательна
        }

        if (dialog.ShowDialog(this) == true)
        {
            SpeechModelBox.Text = dialog.FileName;
            ShowNotice("Модель Whisper выбрана. Она подхватится после перезапуска Фам.", NoticeKind.Info);
        }
    }

    private void OnBrowseOllamaClick(object sender, RoutedEventArgs e)
    {
        var current = (OllamaPathBox.Text ?? "").Trim();
        var dialog = new OpenFileDialog
        {
            Title = "Где лежит ollama.exe",
            Filter = "ollama.exe|ollama.exe|Программы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        try
        {
            if (current.Length > 0)
            {
                var expanded = Environment.ExpandEnvironmentVariables(current);
                var folder = Directory.Exists(expanded) ? expanded : Path.GetDirectoryName(expanded);
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                    dialog.InitialDirectory = folder;
            }
        }
        catch
        {
            // начальная папка необязательна
        }

        if (dialog.ShowDialog(this) == true)
        {
            OllamaPathBox.Text = dialog.FileName;
            ShowNotice("Путь к ollama.exe выбран. Он пригодится при следующем запуске Фам.", NoticeKind.Info);
        }
    }

    // ---------- голосовой запуск ----------

    private List<VoiceLaunchEntry> EnsureVoiceLaunchEntries()
    {
        _draft.Values.VoiceLaunchEntries ??= new List<VoiceLaunchEntry>();
        _draft.Values.VoiceLaunchEntries.RemoveAll(e => e is null);
        return _draft.Values.VoiceLaunchEntries;
    }

    private void ResetVoiceLaunchForm()
    {
        _editingVoiceLaunchIndex = -1;
        if (VoiceLaunchPhraseBox is null) return;

        var wasLoading = _loading;
        _loading = true;
        try
        {
            VoiceLaunchPhraseBox.Text = "";
            VoiceLaunchPathBox.Text = "";
            AddVoiceLaunchButton.Content = "Добавить команду";
            CancelVoiceLaunchEditButton.Visibility = Visibility.Collapsed;
            VoiceLaunchFormHint.Text = DefaultVoiceLaunchHint;
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void RefreshVoiceLaunchList()
    {
        if (VoiceLaunchListPanel is null) return;

        EnsureVoiceLaunchEntries();
        var entries = _draft.Values.VoiceLaunchEntries;
        VoiceLaunchListPanel.Children.Clear();
        VoiceLaunchEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VoiceLaunchCountText.Text = entries.Count == 0 ? "ПУСТО" : $"КОМАНД: {entries.Count}";

        for (var i = 0; i < entries.Count; i++)
        {
            var index = i;
            var entry = entries[index];
            var phrase = VoiceLauncher.CleanPhrase(entry.Phrase);
            var path = VoiceLauncher.CleanPath(entry.Path);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            texts.Children.Add(new TextBlock
            {
                Text = $"«{(phrase.Length > 0 ? phrase : "без фразы")}»",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentSoftBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            texts.Children.Add(new TextBlock
            {
                Text = path.Length > 0 ? path : "путь не указан",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Foreground = (Brush)FindResource("MutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0),
                ToolTip = path.Length > 0 ? path : null
            });

            var editButton = new Button
            {
                Style = (Style)FindResource("SmallButton"),
                Content = "Изменить",
                Tag = index,
                ToolTip = "Заполнить форму этой командой"
            };
            editButton.Click += OnEditVoiceLaunchClick;

            var deleteButton = new Button
            {
                Style = (Style)FindResource("SmallButton"),
                Content = "Удалить",
                Tag = index,
                Foreground = (Brush)FindResource("AccentSoftBrush"),
                Margin = new Thickness(6, 0, 0, 0)
            };
            deleteButton.Click += OnDeleteVoiceLaunchClick;

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(editButton);
            actions.Children.Add(deleteButton);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(texts, 0);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(texts);
            grid.Children.Add(actions);

            var editing = index == _editingVoiceLaunchIndex;
            VoiceLaunchListPanel.Children.Add(new Border
            {
                Background = editing ? Frozen(0x26, 0xFF, 0x33, 0x55) : Frozen(0x14, 0xFF, 0x80, 0x95),
                BorderBrush = editing ? (Brush)FindResource("AccentHoverBrush") : (Brush)FindResource("DividerBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Tag = index,
                Child = grid
            });
        }
    }

    private void UpdateVoiceLaunchFormHint()
    {
        if (VoiceLaunchFormHint is null) return;
        if (_editingVoiceLaunchIndex >= 0)
        {
            VoiceLaunchFormHint.Text = "Редактируешь команду из списка. Исправь фразу или путь и нажми «Сохранить».";
            return;
        }

        var raw = VoiceLaunchPathBox.Text ?? "";
        if (raw.Trim().Length == 0)
        {
            VoiceLaunchFormHint.Text = DefaultVoiceLaunchHint;
            return;
        }

        if (!VoiceLauncher.TryResolvePath(raw, out var fullPath, out var error))
        {
            VoiceLaunchFormHint.Text = error;
            return;
        }

        VoiceLaunchFormHint.Text = File.Exists(fullPath) || Directory.Exists(fullPath)
            ? "Файл найден: " + fullPath
            : "Файл пока не найден: " + fullPath;
    }

    private bool HasPendingVoiceLaunchForm() =>
        _editingVoiceLaunchIndex >= 0 ||
        (VoiceLaunchPhraseBox.Text ?? "").Trim().Length > 0 ||
        (VoiceLaunchPathBox.Text ?? "").Trim().Length > 0;

    private void OnVoiceLaunchFormChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        UpdateVoiceLaunchFormHint();
    }

    private void OnVoiceLaunchFormKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        TrySaveVoiceLaunchForm();
    }

    private void OnBrowseVoiceLaunchClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Файл или программа для голосового запуска",
            Filter = "Программы и ярлыки (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        try
        {
            if (VoiceLauncher.TryResolvePath(VoiceLaunchPathBox.Text, out var fullPath, out _))
            {
                var folder = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                {
                    dialog.InitialDirectory = folder;
                    var fileName = Path.GetFileName(fullPath);
                    if (!string.IsNullOrWhiteSpace(fileName)) dialog.FileName = fileName;
                }
            }
        }
        catch
        {
            // начальная папка необязательна
        }

        if (dialog.ShowDialog(this) == true)
            VoiceLaunchPathBox.Text = dialog.FileName;
    }

    private void OnAddVoiceLaunchClick(object sender, RoutedEventArgs e) => TrySaveVoiceLaunchForm();

    private bool TrySaveVoiceLaunchForm()
    {
        var phrase = VoiceLauncher.CleanPhrase(VoiceLaunchPhraseBox.Text);
        var entries = EnsureVoiceLaunchEntries();

        if (phrase.Length == 0)
        {
            ShowNotice("Напиши голосовую фразу - например, «открой доту».", NoticeKind.Warning);
            VoiceLaunchPhraseBox.Focus();
            return false;
        }

        if (VoiceLauncher.PhraseKey(phrase).Length == 0)
        {
            ShowNotice("Во фразе должны быть слова, кроме «фам» и «пожалуйста», - например, «открой доту».", NoticeKind.Warning);
            VoiceLaunchPhraseBox.Focus();
            return false;
        }

        if (!VoiceLauncher.TryResolvePath(VoiceLaunchPathBox.Text, out var fullPath, out var pathError))
        {
            ShowNotice("Путь не подходит: " + pathError, NoticeKind.Warning);
            VoiceLaunchPathBox.Focus();
            return false;
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            ShowNotice("Файл или программа не найдены: " + fullPath + ". Проверь путь.", NoticeKind.Warning);
            VoiceLaunchPathBox.Focus();
            return false;
        }

        var editing = _editingVoiceLaunchIndex >= 0 && _editingVoiceLaunchIndex < entries.Count;
        var key = VoiceLauncher.PhraseKey(phrase);
        for (var i = 0; i < entries.Count; i++)
        {
            if (editing && i == _editingVoiceLaunchIndex) continue;
            if (VoiceLauncher.PhraseKey(entries[i].Phrase) == key)
            {
                ShowNotice($"Фраза «{phrase}» уже занята - придумай другую или измени существующую команду.", NoticeKind.Warning);
                VoiceLaunchPhraseBox.Focus();
                return false;
            }
        }

        if (editing)
        {
            entries[_editingVoiceLaunchIndex].Phrase = phrase;
            entries[_editingVoiceLaunchIndex].Path = fullPath;
        }
        else
        {
            entries.Add(new VoiceLaunchEntry { Phrase = phrase, Path = fullPath });
        }

        ResetVoiceLaunchForm();
        RefreshVoiceLaunchList();
        MarkEdited();
        ShowNotice(editing
            ? $"Команда изменена: «{phrase}». Не забудь нажать «Применить»."
            : $"Команда добавлена: «{phrase}». Не забудь нажать «Применить».", NoticeKind.Info);
        return true;
    }

    private void OnEditVoiceLaunchClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not int index) return;
        var entries = EnsureVoiceLaunchEntries();
        if (index < 0 || index >= entries.Count) return;

        _editingVoiceLaunchIndex = index;

        var wasLoading = _loading;
        _loading = true;
        try
        {
            VoiceLaunchPhraseBox.Text = entries[index].Phrase ?? "";
            VoiceLaunchPathBox.Text = entries[index].Path ?? "";
            AddVoiceLaunchButton.Content = "Сохранить";
            CancelVoiceLaunchEditButton.Visibility = Visibility.Visible;
        }
        finally
        {
            _loading = wasLoading;
        }

        RefreshVoiceLaunchList();
        UpdateVoiceLaunchFormHint();
        ContentScroll.ScrollToTop();
        ShowNotice($"Меняешь команду «{VoiceLauncher.CleanPhrase(entries[index].Phrase)}». Исправь фразу или путь и нажми «Сохранить».", NoticeKind.Info);
    }

    private void OnCancelVoiceLaunchEditClick(object sender, RoutedEventArgs e)
    {
        ResetVoiceLaunchForm();
        RefreshVoiceLaunchList();
        ShowNotice("Изменение команды отменено.", NoticeKind.Info);
    }

    private void OnDeleteVoiceLaunchClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not int index) return;
        var entries = EnsureVoiceLaunchEntries();
        if (index < 0 || index >= entries.Count) return;

        var phrase = VoiceLauncher.CleanPhrase(entries[index].Phrase);
        entries.RemoveAt(index);

        if (_editingVoiceLaunchIndex == index)
            ResetVoiceLaunchForm();
        else if (_editingVoiceLaunchIndex > index)
            _editingVoiceLaunchIndex--;

        RefreshVoiceLaunchList();
        MarkEdited();
        ShowNotice($"Команда «{(phrase.Length > 0 ? phrase : "без фразы")}» убрана из списка. Не забудь нажать «Применить».", NoticeKind.Info);
    }

    private void OnAutostartChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        var wanted = AutostartToggle.IsChecked == true;
        Autostart.Set(wanted);
        var actual = Autostart.IsEnabled();

        _loading = true;
        try { AutostartToggle.IsChecked = actual; }
        finally { _loading = false; }

        ShowNotice(actual
            ? "Автозапуск с Windows включён."
            : wanted ? "Не получилось включить автозапуск - проверь права и реестр." : "Автозапуск с Windows выключен.",
            wanted == actual ? NoticeKind.Success : NoticeKind.Warning);
    }

    private void OnForgetClick(object sender, RoutedEventArgs e)
    {
        if (!_forgetArmed)
        {
            _forgetArmed = true;
            ForgetButton.Content = "Точно стереть? Нажми ещё раз";
            _forgetTimer.Stop();
            _forgetTimer.Start();
            ShowNotice("Повторное нажатие сотрёт все факты, историю и выжимку разговоров. Это нельзя отменить.", NoticeKind.Warning);
            return;
        }

        ResetForgetButton();

        string result;
        try
        {
            result = _options.ForgetAll?.Invoke() ?? "Память очищена.";
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось стереть память: " + ex.Message, NoticeKind.Error);
            return;
        }

        RefreshOverview();
        ShowNotice(result, result.Contains("занята", StringComparison.OrdinalIgnoreCase) ? NoticeKind.Warning : NoticeKind.Success);
    }

    private void ResetForgetButton()
    {
        _forgetTimer.Stop();
        _forgetArmed = false;
        if (ForgetButton is not null) ForgetButton.Content = "Забыть всё…";
    }

    private void OnResetPositionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _options.ResetPosition?.Invoke();
            ShowNotice("Фам вернулась в правый нижний угол экрана.", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось вернуть Фам на место: " + ex.Message, NoticeKind.Error);
        }
    }

    private void OnOpenJsonClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppSettings.FilePath,
                UseShellExecute = true
            });
            ShowNotice("Открываю settings.json в редакторе по умолчанию. Ручные правки применятся после перезапуска Фам.", NoticeKind.Info);
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось открыть settings.json: " + ex.Message, NoticeKind.Error);
        }
    }

    // ---------- применить / сбросить / закрыть ----------

    private void OnApplyClick(object sender, RoutedEventArgs e) => ApplyChanges();

    private void OnDiscardClick(object sender, RoutedEventArgs e) => DiscardChanges();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Применяет черновик: нормализует, проверяет, сохраняет и запускает живые эффекты
    /// через MainWindow. При ошибке открывает нужный раздел и показывает подсказку.
    /// </summary>
    public bool ApplyChanges()
    {
        if (HasPendingVoiceLaunchForm())
        {
            SelectSection("launch");
            ShowNotice(_editingVoiceLaunchIndex >= 0
                ? "Изменение команды ещё не сохранено в списке: нажми «Сохранить» или «Отмена», потом «Применить»."
                : "Новая команда ещё не добавлена в список: нажми «Добавить команду» или очисти поля, потом «Применить».", NoticeKind.Warning);
            return false;
        }

        if (!_draft.IsDirty)
        {
            ShowNotice("Всё уже сохранено - менять нечего.", NoticeKind.Info);
            return true;
        }

        _draft.Normalize();

        if (!_draft.Validate(out var error, out var sectionId))
        {
            SelectSection(sectionId);
            ShowNotice(error, NoticeKind.Error);
            return false;
        }

        // показываем нормализованные значения (без лишних пробелов, в границах ползунков)
        LoadUiFromDraft();

        string notice;
        try
        {
            notice = _options.Apply?.Invoke(_draft.Values.Clone()) ?? "Сохранено и применено.";
        }
        catch (Exception ex)
        {
            ShowNotice("Не удалось сохранить настройки: " + ex.Message, NoticeKind.Error);
            return false;
        }

        _draft.MarkSaved();
        _closeArmed = false;
        UpdateDirtyUi();
        RefreshOverview();
        var appliedNotice = string.IsNullOrWhiteSpace(notice) ? "Сохранено и применено." : notice;
        ShowNotice(appliedNotice, NoticeKind.Success);
        _ = NotifyMissingModelsAfterApplyAsync(appliedNotice);
        return true;
    }

    /// <summary>
    /// После «Применить»: если выбранной локальной модели нет в Ollama, предупреждаем и
    /// подсказываем кнопку «Скачать модель» под списком (сама загрузка - по нажатию кнопки).
    /// </summary>
    private async Task NotifyMissingModelsAfterApplyAsync(string appliedNotice)
    {
        try
        {
            var values = _draft.Values.Clone();
            var cloud = string.Equals(values.Provider, "cloud", StringComparison.OrdinalIgnoreCase);
            var chat = cloud ? "" : (values.Model ?? "").Trim();
            var vision = values.ScreenVision ? (values.VisionModel ?? "").Trim() : "";
            if (chat.Length == 0 && vision.Length == 0) return;

            var installed = await ModelDownloader.ListInstalledAsync(values.OllamaUrl);
            if (_windowClosed || installed is null) return;

            var missing = new List<string>();
            if (chat.Length > 0 && !ModelDownloader.IsInstalled(installed, chat))
                missing.Add($"«{chat}» (разговорная, раздел «Модель и сервер»)");
            if (vision.Length > 0 && !ModelDownloader.IsInstalled(installed, vision))
                missing.Add($"«{vision}» (зрячая, раздел «Экран и интернет»)");
            if (missing.Count == 0) return;

            // не перебиваем более свежее уведомление (например, о начале скачивания)
            if (NoticeText.Text != appliedNotice) return;

            var which = missing.Count == 1
                ? "Модель " + missing[0] + " ещё не скачана"
                : "Модели " + string.Join(" и ", missing) + " ещё не скачаны";
            ShowNotice($"{appliedNotice} {which} в Ollama - открой нужный раздел и нажми «Скачать модель» под списком.", NoticeKind.Warning);
        }
        catch
        {
            // подсказка не должна мешать применению настроек
        }
    }

    /// <summary>Откатывает неприменённые правки и возвращает контролы к сохранённым значениям.</summary>
    public void DiscardChanges()
    {
        if (!_draft.IsDirty)
        {
            ShowNotice("Нечего сбрасывать - всё уже сохранено.", NoticeKind.Info);
            return;
        }

        ResetForgetButton();
        _draft.Discard();
        LoadUiFromDraft();
        _closeArmed = false;
        UpdateDirtyUi();
        ShowNotice("Неприменённые изменения сброшены.", NoticeKind.Info);
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); }
        catch { /* перетаскивание не критично */ }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ApplyChanges();
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        var pulling = new List<string>();
        if (_chatSlot.Pulling && _chatSlot.PullModel.Length > 0) pulling.Add(_chatSlot.PullModel);
        if (_visionSlot.Pulling && _visionSlot.PullModel.Length > 0) pulling.Add(_visionSlot.PullModel);
        var dirty = _draft.IsDirty;
        if (pulling.Count == 0 && !dirty) return;

        if (!_closeArmed)
        {
            // не блокируем модальным MessageBox: просто предупреждаем и ждём повторного закрытия
            e.Cancel = true;
            _closeArmed = true;
            if (pulling.Count > 0)
            {
                var names = string.Join(", ", pulling.Select(m => $"«{m}»"));
                var tail = dirty
                    ? " Несохранённые правки тоже пропадут. Закрой окно ещё раз, чтобы всё равно выйти: скачивание остановится, но уже загруженное Ollama сохранит."
                    : " Если закрыть окно, скачивание остановится, но уже загруженное Ollama сохранит и докачает при следующей попытке. Закрой окно ещё раз, чтобы остановить загрузку, или нажми «Отменить».";
                ShowNotice($"Идёт скачивание модели {names}.{tail}", NoticeKind.Warning);
                return;
            }

            ShowNotice("Не сохранено: нажми «Применить», «Сбросить» или закрой ещё раз, чтобы выйти без сохранения.", NoticeKind.Warning);
            return;
        }

        // второе закрытие подряд - выходим (без сохранения; незавершённое скачивание отменится в Closed)
        _allowClose = true;
    }

    // ---------- уведомления ----------

    private void ShowNotice(string text, NoticeKind kind)
    {
        if (NoticeBar is null || NoticeText is null) return;

        NoticeText.Text = text;
        switch (kind)
        {
            case NoticeKind.Success:
                NoticeBar.Background = SuccessBackground;
                NoticeBar.BorderBrush = SuccessBorder;
                NoticeText.Foreground = SuccessText;
                break;
            case NoticeKind.Warning:
                NoticeBar.Background = WarningBackground;
                NoticeBar.BorderBrush = WarningBorder;
                NoticeText.Foreground = WarningText;
                break;
            case NoticeKind.Error:
                NoticeBar.Background = ErrorBackground;
                NoticeBar.BorderBrush = ErrorBorder;
                NoticeText.Foreground = ErrorText;
                break;
            default:
                NoticeBar.Background = InfoBackground;
                NoticeBar.BorderBrush = InfoBorder;
                NoticeText.Foreground = InfoText;
                break;
        }

        NoticeBar.Visibility = Visibility.Visible;

        _noticeTimer.Stop();
        _noticeTimer.Interval = kind == NoticeKind.Error ? TimeSpan.FromSeconds(11) : TimeSpan.FromSeconds(6);
        _noticeTimer.Start();
    }

    private static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
