using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Companion.Core;

namespace Companion;

public partial class MainWindow : Window
{
    private const int BubbleRowHeight = 140;

    private const int WmNcHitTest = 0x0084;
    private const int WmHotkey = 0x0312;
    private const int HtClient = 1;
    private const int HtTransparent = -1;

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    private const int HotkeyId = 0xC0DE;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkQ = 0x51;

    /// <summary>Пауза, после которой считаем, что человек закончил говорить.</summary>
    private static readonly TimeSpan SilenceToStop = TimeSpan.FromSeconds(1.1);

    private static readonly TimeSpan MinUtterance = TimeSpan.FromSeconds(0.5);

    /// <summary>Если в микрофон ничего не попало, ждём не дольше этого.</summary>
    private static readonly TimeSpan MaxSilence = TimeSpan.FromSeconds(6);

    private static readonly TimeSpan MaxUtterance = TimeSpan.FromSeconds(25);

    /// <summary>Жёсткий предел ожидания прогретой зрячей модели: лучше честно сказать, чем висеть в «Гляжу…» минутами.</summary>
    private static readonly TimeSpan VisionTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Первая загрузка зрячей модели с диска HDD занимает больше минуты (иногда до ~3,5 мин) - ждём с запасом.</summary>
    private static readonly TimeSpan VisionColdTimeout = TimeSpan.FromMinutes(6);

    /// <summary>Сколько секунд после ответа она принимает продолжение разговора без слова «фам».
    /// Окно открывается заново после каждого ответа, пока милый не скажет «стоп»/«хватит»/«остановись».</summary>
    private const double FollowUpWindowSeconds = DialogueCommands.FollowUpSeconds;

    /// <summary>Сколько секунд после её собственного вопроса в простое можно ответить голосом без слова «фам».</summary>
    private const double ProactiveFollowUpSeconds = DialogueCommands.ProactiveSeconds;

    /// <summary>Пауза после ответа, прежде чем снова включить «ухо» (чтобы не слушать собственную озвучку).</summary>
    private const int ReplyBarkResumeDelayMs = 1500;

    /// <summary>Дольше этого не ждём окончания её реплики перед возвратом к прослушиванию.</summary>
    private const double BarkWaitLimitSeconds = 8.0;

    /// <summary>Минимальная пауза между болтовнёй и её вопросом, чтобы не говорить два раза подряд.</summary>
    private const double IdleSpeechGapSeconds = 75.0;

    private const int RecentProactiveLimit = 8;

    /// <summary>Пауза между прогулками при высоком настроении: от 2 до 3,5 минут.</summary>
    private const double WalkCooldownMinSeconds = 120;
    private const int WalkCooldownSpreadSeconds = 90;

    private readonly AppSettings _settings;
    private readonly LlmClient _llm;
    private readonly BarkService _barks;
    private readonly SpriteAnimator _animator;
    private readonly SpeechService _speech;
    private readonly MicrophoneRecorder _mic = new();
    private readonly WakeWordListener _wake = new();
    private readonly MusicDetector _music = new();
    private readonly MediaSessionWatcher _media = new();
    private readonly MemoryStore _memory;
    private readonly MoodState _mood;
    private readonly ContextWatcher _context;
    private readonly SystemComputerHost _computer;
    private readonly System32Guard _system32 = new();

    private readonly List<ChatMessage> _history = new();
    private readonly DispatcherTimer _bubbleTimer = new();
    private readonly DispatcherTimer _listenTimer = new();
    private readonly DispatcherTimer _idleTimer = new();
    private readonly DispatcherTimer _chatterTimer = new();
    private readonly DispatcherTimer _proactiveTimer = new();
    private readonly Queue<string> _recentProactive = new();
    private DateTime _lastIdleSpeechUtc = DateTime.MinValue;
    private readonly DispatcherTimer _danceTimer = new();
    private readonly DispatcherTimer _walkTimer = new();
    private readonly System.Diagnostics.Stopwatch _walkWatch = new();
    private readonly DispatcherTimer _moodTimer = new();
    private readonly DispatcherTimer _contextTimer = new();
    private readonly DispatcherTimer _checkersTimer = new();
    private readonly DispatcherTimer _musicProfileTimer = new();
    private readonly List<ChatterLine> _chatter;
    private readonly Random _random = new();
    private bool _summarizing;
    private Task? _visionPreloadTask;
    private string _lastMoodLogged = "";

    private DateTime _followUpFrom = DateTime.MinValue;
    private DateTime _followUpUntil = DateTime.MinValue;
    private int _followUpEpoch;
    private string _lastVibeCategory = "";
    private double _lastLoggedBpm;
    private bool _vibeMoodApplied;
    private DateTime _musicStartedUtc = DateTime.MinValue;
    private string _lastTrackKey = "";
    private string _lastMediaStateKey = "";
    private string _lastReactedTrackKey = "";

    private readonly SpriteAnimator.CanvasSize _canvas;

    private byte[] _mask = Array.Empty<byte>();
    private int _maskWidth;
    private int _maskHeight;

    private Point _pressPoint;
    private bool _dragging;
    private bool _moved;
    private bool _busy;
    private bool _listening;
    private bool _wakeChecking;
    private bool _micTesting;
    private DateTime _lastMicSilentNoticeUtc = DateTime.MinValue;
    private bool _dancing;
    private string? _currentDancePhase;
    private readonly List<string> _danceBag = new();

    private bool _walking;
    private int _facing = 1;
    private double _walkHomeLeft;
    private double _walkPauseSeconds;
    private int _walkLegIndex;
    private List<HappyWalk.Leg> _walkRoute = new();
    private DateTime _nextWalkUtc = DateTime.MinValue;

    // шашки в браузере: встроенный локальный сервер, наблюдатель партии и «робот» с мышкой
    private CheckersServer? _checkers;
    private CancellationTokenSource? _checkersCts;
    private bool _checkersBusy;
    private bool _checkersClosing;
    private int _checkersSeenGame = -1;
    private int _checkersSeenVersion;
    private int _checkersSeenPly;
    private int _checkersSeenStatus = -1;
    private DateTime _checkersHerTurnSinceUtc = DateTime.MinValue;
    private DateTime _checkersNextRobotTryUtc = DateTime.MinValue;
    private int _checkersRobotFailures;
    private DateTime _checkersLastFailureNoticeUtc = DateTime.MinValue;

    // театральное окно «удаления System32» с таймером (файлы не трогаются)
    private System32TimerWindow? _system32Window;

    // окно настроек Фам в стиле CapriCore (одно на приложение; правки копятся в черновике)
    private SettingsWindow? _settingsWindow;

    private IntPtr _handle;

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        _memory = new MemoryStore(AppSettings.ResolveMemoryPath(_settings.MemoryDbPath));
        var notesPath = Path.Combine(
            Path.GetDirectoryName(AppSettings.ResolveMemoryPath(_settings.MemoryDbPath)) ??
                Path.Combine(AppContext.BaseDirectory, "data"),
            "notes.txt");
        _computer = new SystemComputerHost(notesPath, OnComputerNotification, TakeComputerScreenshotAsync);
        _mood = MoodState.Load(_memory);
        _context = new ContextWatcher { WeatherEnabled = _settings.UseWeather };
        _llm = new LlmClient(_settings);
        _barks = new BarkService(Path.Combine(AppContext.BaseDirectory, "assets", "barks"));
        _animator = new SpriteAnimator(Path.Combine(AppContext.BaseDirectory, "assets", "character"));
        _speech = new SpeechService(
            Path.Combine(AppContext.BaseDirectory, _settings.SpeechModel));
        _wake.PhraseReady += OnWakePhrase;
        _wake.SilentInput += OnWakeSilentInput;
        _music.MusicChanged += OnMusicChanged;
        _music.Ignore = () => _barks.IsPlaying || _busy || _listening;
        _music.HasKnownTrackPlaying = () =>
        {
            var current = _media.Current;
            return current is not null && current.IsPlaying && current.HasTrack && current.IsTrustedMusicApp;
        };
        _media.TrackChanged += OnMediaTrackChanged;

        if (_settings.MemoryEnabled)
            foreach (var message in _memory.LoadRecentMessages(16))
                _history.Add(message);

        StateLog($"запуск: {_mood.ShortState()}; память: {(_memory.IsAvailable ? _memory.FilePath : "недоступна - " + _memory.Error)}");
        StateLog($"микрофон: {AudioInput.Describe(_settings.MicrophoneDevice)} (устройство {AudioInput.Resolve(_settings.MicrophoneDevice)})");

        Root.RowDefinitions[0].Height = new GridLength(BubbleRowHeight);

        _canvas = _animator.Canvas;
        ApplyScale(_settings.SpriteScale);

        _animator.FrameChanged += OnFrameChanged;
        _animator.Refresh();

        _bubbleTimer.Interval = TimeSpan.FromSeconds(14);
        _bubbleTimer.Tick += (_, _) =>
        {
            _bubbleTimer.Stop();
            Bubble.Visibility = Visibility.Collapsed;
        };

        _listenTimer.Interval = TimeSpan.FromMilliseconds(80);
        _listenTimer.Tick += OnListenTick;

        _idleTimer.Tick += OnIdleTick;
        ScheduleIdleVariation();

        _chatter = ChatterLine.Load(Path.Combine(AppContext.BaseDirectory, "assets", "barks", "chatter.json"));
        _chatterTimer.Tick += OnChatterTick;
        ScheduleChatter();

        _proactiveTimer.Tick += OnProactiveTick;
        ScheduleProactive();

        _danceTimer.Tick += OnDancePhaseTick;

        _walkTimer.Interval = TimeSpan.FromMilliseconds(33);
        _walkTimer.Tick += OnWalkTick;

        _musicProfileTimer.Interval = TimeSpan.FromSeconds(2);
        _musicProfileTimer.Tick += OnMusicProfileTick;
        _musicProfileTimer.Start();

        _moodTimer.Interval = TimeSpan.FromMinutes(1);
        _moodTimer.Tick += OnMoodTick;
        _moodTimer.Start();

        _contextTimer.Interval = TimeSpan.FromSeconds(5);
        _contextTimer.Tick += (_, _) => _context.Refresh();
        _contextTimer.Start();
        _context.Refresh();

        _checkersTimer.Interval = TimeSpan.FromMilliseconds(350);
        _checkersTimer.Tick += (_, _) => OnCheckersTick();
        _checkersTimer.Start();

        BuildContextMenu();
        RestorePosition();

        Loaded += (_, _) =>
        {
            _animator.Play("click"); // здоровается поклоном при запуске
            _barks.Play("click");
            ShowBubble("О~ вот и ты, милый. Я уж заждалась у стойки~");

            // даём «здравствуй» отзвучать, потом уже держим ухо востро
            _ = ResumeWakeAfterAsync(1200);

            // ловим музыку с устройства вывода и сведения о треке из медиа-центра Windows
            UpdateMusicListener();
            _media.Refresh();
        };

        if (_animator.UsingPlaceholder)
            ShowBubble("Ассетов нет - показываю заглушку. Правый клик → «Написать».");

        // модель грузим сразу: иначе первая фраза будет ждать несколько секунд
        _ = PrepareSpeechAsync();

        // при запуске поднимаем локальную Ollama, если её сервер ещё не отвечает, а затем прогреваем
        // зрячую модель: тогда первый взгляд на экран отвечает за секунды, а не ждёт загрузки модели
        _ = StartLocalModelsAsync();
    }

    // ---------- анимация и геометрия ----------

    private void OnFrameChanged(BitmapSource image, byte[] mask, int maskWidth, int maskHeight)
    {
        Sprite.Source = image;
        _mask = mask;
        _maskWidth = maskWidth;
        _maskHeight = maskHeight;
    }

    /// <summary>Масштабирует персонажа, удерживая нижний правый угол на месте.</summary>
    private void ApplyScale(double scale)
    {
        scale = Compat.Clamp(scale, 0.3, 2.0);
        _settings.SpriteScale = scale;

        var bottom = Top + Height;
        var right = Left + Width;

        Width = Math.Round(_canvas.Width * scale);
        Height = Math.Round(_canvas.Height * scale) + BubbleRowHeight;
        Sprite.Width = _canvas.Width * scale;
        Sprite.Height = _canvas.Height * scale;

        if (double.IsNaN(bottom) || double.IsNaN(right)) return;

        Left = right - Width;
        Top = bottom - Height;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        StopWalking(returnHome: true, restorePose: true);
        ApplyScale(_settings.SpriteScale + (e.Delta > 0 ? 0.05 : -0.05));
        e.Handled = true;
    }

    // ---------- меню ----------

    private void BuildContextMenu()
    {
        // В меню только действия; все переключатели живут в окне настроек,
        // а пункты, которым нужна настройка, открывают её нужный раздел.
        var menu = new ContextMenu();

        var listen = new MenuItem { Header = "Говорить (Ctrl+Alt+Q)" };
        listen.Click += (_, _) => ToggleListening();
        menu.Items.Add(listen);

        var talk = new MenuItem { Header = "Написать…" };
        talk.Click += (_, _) => OpenInput();
        menu.Items.Add(talk);

        menu.Items.Add(new Separator());

        var look = new MenuItem { Header = "Что на экране? (посмотреть и подсказать)" };
        look.Click += (_, _) =>
        {
            if (_busy || _listening) return;
            if (!_settings.ScreenVision)
            {
                ShowBubble("Смотреть на экран выключено, милый. Включи «Видеть экран» в настройках - в разделе «Экран и интернет».");
                OpenSettings("screen", "screen-vision");
                return;
            }

            _ = RunAsync("Посмотри на экран и коротко скажи, что происходит и что делать");
        };
        menu.Items.Add(look);

        // текущее настроение видно сразу в меню, а по клику - подробности в облачке;
        // если настроение выключено в настройках, клик открывает его переключатель
        var moodStatus = new MenuItem { Header = "Настроение: …" };
        moodStatus.Click += (_, _) =>
        {
            if (_busy || _listening) return;
            if (!_settings.MoodEnabled)
            {
                ShowBubble(LocalCommands.DescribeMood(null));
                OpenSettings("memory", "mood");
                return;
            }

            ShowBubble(LocalCommands.DescribeMood(_mood));
        };
        menu.Opened += (_, _) =>
        {
            moodStatus.Header = _settings.MoodEnabled
                ? $"Настроение: {_mood.MoodLabel} ({_mood.Mood:+0.00;-0.00;0.00})"
                : "Настроение: выключено";
        };
        menu.Items.Add(moodStatus);

        menu.Items.Add(new Separator());

        var whatRemember = new MenuItem { Header = "Что ты обо мне знаешь?" };
        whatRemember.Click += (_, _) =>
        {
            if (!_busy && !_listening) _ = RunAsync("Что ты обо мне знаешь?");
        };
        menu.Items.Add(whatRemember);

        var forget = new MenuItem { Header = "Забыть всё…" };
        forget.Click += (_, _) =>
        {
            if (_busy || _listening) return;

            var answer = MessageBox.Show(
                this,
                "Стереть все факты о тебе, историю и выжимку разговоров?",
                "Femme Soule",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes) return;
            ForgetAllMemory("меню");
        };
        menu.Items.Add(forget);

        menu.Items.Add(new Separator());

        var settings = new MenuItem { Header = "Настройки" };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);

        menu.Items.Add(new Separator());

        var exit = new MenuItem { Header = "Выход" };
        exit.Click += (_, _) => Close();
        menu.Items.Add(exit);

        ContextMenu = menu;
    }

    // ---------- микрофон: выбор устройства и проверка ----------

    private void ApplyMicDevice()
    {
        var number = AudioInput.Resolve(_settings.MicrophoneDevice);
        _mic.DeviceNumber = number;
        _wake.DeviceNumber = number;
    }

    /// <summary>Трёхсекундная проверка: говорит ли выбранный микрофон и не выключен ли он.</summary>
    private async Task<string> TestMicrophoneAsync()
    {
        if (_busy || _listening || _micTesting) return "Фам сейчас занята - попробуй проверить микрофон чуть позже.";

        _micTesting = true;
        var result = "";

        try
        {
            _wake.Stop();
            ApplyMicDevice();

            if (!_mic.Start())
            {
                result = $"Микрофон не открылся: {_mic.Error}";
            }
            else
            {
                ShowBubble("Проверяю микрофон - скажите что-нибудь…");
                await Task.Delay(3500);

                var speechSeconds = _mic.LoudSeconds;
                var avg = _mic.AverageRms;
                var max = _mic.MaxRms;
                var peak = _mic.Peak;
                _mic.Stop();

                var name = AudioInput.Describe(_settings.MicrophoneDevice);
                var stats = $"средний RMS {avg:0.00000}, максимум {max:0.00000}, пик {peak:0.000}";

                if (peak < 0.001f && max < 0.0005f)
                {
                    WakeLog($"проверка микрофона «{name}»: {stats} - сигнала почти нет");
                    result = $"Микрофон почти не слышит: {stats}. Проверьте кнопку mute, разъём и устройство ввода в Windows.";
                }
                else
                {
                    WakeLog($"проверка микрофона «{name}»: {stats}, речь {speechSeconds:0.0} с");
                    result = $"Микрофон слышит: максимум {max:0.000}, пик {peak:0.000}. Устройство: {name}.";
                }
            }
        }
        catch (Exception ex)
        {
            WakeLog($"проверка микрофона не удалась: {ex.Message}");
            result = $"Проверка микрофона не удалась: {ex.Message}";
        }
        finally
        {
            _mic.Stop();
            _micTesting = false;
        }

        ShowBubble(result);
        _ = ResumeWakeAfterAsync(600);
        return result;
    }

    /// <summary>
    /// Открывает окно настроек (или поднимает уже открытое). Если передан раздел,
    /// показывает его и при необходимости подсвечивает нужную строку - так меню
    /// и окно настроек работают как одно целое.
    /// </summary>
    private void OpenSettings(string? sectionId = null, string? highlightSettingId = null)
    {
        _barks.Play("settings");

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            if (!string.IsNullOrEmpty(sectionId) || !string.IsNullOrEmpty(highlightSettingId))
                _settingsWindow.ShowSetting(sectionId ?? _settingsWindow.CurrentSectionId, highlightSettingId);
            return;
        }

        var window = new SettingsWindow(_settings, new SettingsWindowOptions
        {
            Apply = ApplySettingsFromWindow,
            TestMicrophone = TestMicrophoneAsync,
            ForgetAll = ForgetAllMemoryFromSettings,
            ResetPosition = ResetCompanionPosition,
            GetOverview = BuildSettingsOverview,
            GetSpritePreview = () => Sprite.Source
        }, sectionId ?? "overview");

        // владелец должен быть уже показан, иначе WPF не даст его назначить
        if (IsVisible) window.Owner = this;

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, window)) _settingsWindow = null;
        };

        _settingsWindow = window;
        window.Show();
        window.Activate();
        if (!string.IsNullOrEmpty(highlightSettingId))
            window.ShowSetting(sectionId ?? window.CurrentSectionId, highlightSettingId);
        StateLog("открыто окно настроек");
    }

    /// <summary>Закрывает окно настроек при выходе из Companion, не спрашивая про черновик.</summary>
    private void CloseSettingsWindow()
    {
        var window = _settingsWindow;
        _settingsWindow = null;
        if (window is null) return;

        try { window.CloseFromOwner(); }
        catch { /* окно уже могло закрыться */ }
    }

    /// <summary>
    /// Применяет черновик из окна настроек: копирует значения в живой AppSettings,
    /// сохраняет settings.json и запускает живые эффекты только для изменившихся полей.
    /// </summary>
    private string ApplySettingsFromWindow(AppSettings draft)
    {
        var before = _settings.Clone();

        _settings.CopyFrom(draft);
        _settings.Save();
        ApplySettingsSideEffects(before);
        StateLog("настройки применены из окна");

        var restart = new List<string>();
        if (!string.Equals(before.SpeechModel, _settings.SpeechModel, StringComparison.OrdinalIgnoreCase))
            restart.Add("модель Whisper");
        if (!string.Equals(before.MemoryDbPath, _settings.MemoryDbPath, StringComparison.OrdinalIgnoreCase))
            restart.Add("путь к памяти");
        if (!string.Equals(before.OllamaPath, _settings.OllamaPath, StringComparison.OrdinalIgnoreCase))
            restart.Add("путь к ollama.exe");

        return restart.Count == 0
            ? "Сохранено и применено - Фам уже слушается, милый."
            : $"Сохранено и применено. После перезапуска Фам подхватит: {string.Join(", ", restart)}.";
    }

    /// <summary>Живые эффекты после применения настроек: микрофон, танец, взгляд на экран, масштаб и т.п.</summary>
    private void ApplySettingsSideEffects(AppSettings before)
    {
        if (Math.Abs(before.SpriteScale - _settings.SpriteScale) > 0.0001)
            ApplyScale(_settings.SpriteScale);

        var micChanged = !string.Equals(before.MicrophoneDevice, _settings.MicrophoneDevice, StringComparison.Ordinal);
        if (micChanged)
        {
            ApplyMicDevice();
            WakeLog($"микрофон из настроек: {AudioInput.Describe(_settings.MicrophoneDevice)} (устройство {_mic.DeviceNumber})");
        }

        if (micChanged || before.WakeWord != _settings.WakeWord)
        {
            if (!_busy && !_listening && !_micTesting)
            {
                _wake.Stop();
                UpdateWake();
            }
            else
            {
                ApplyMicDevice();
            }
        }

        if (before.IdleChatter != _settings.IdleChatter)
            ScheduleChatter();

        if (before.ProactiveTalk != _settings.ProactiveTalk)
        {
            ScheduleProactive();
            StateLog($"сама заводит разговор: {(_settings.ProactiveTalk ? "включено" : "выключено")}");
        }

        if (before.DanceToMusic != _settings.DanceToMusic)
            UpdateMusicListener();

        if (before.MemoryEnabled != _settings.MemoryEnabled)
            StateLog($"память: {(_settings.MemoryEnabled ? "включена" : "выключена")}");

        if (before.MoodEnabled != _settings.MoodEnabled)
        {
            if (_settings.MoodEnabled)
            {
                _mood.Update(DateTime.Now, _music.IsMusic);
                _mood.Save(_memory);
            }

            StateLog($"настроение: {(_settings.MoodEnabled ? "включено" : "выключено")}");
        }

        if (before.ContextEnabled != _settings.ContextEnabled)
        {
            if (_settings.ContextEnabled) _context.Refresh();
            StateLog($"контекст: {(_settings.ContextEnabled ? "включён" : "выключен")}");
        }

        var visionModelChanged = !string.Equals(before.VisionModel, _settings.VisionModel, StringComparison.OrdinalIgnoreCase);
        if (before.ScreenVision != _settings.ScreenVision)
        {
            StateLog($"взгляд на экран: {(_settings.ScreenVision ? "включён" : "выключен")}");
            if (_settings.ScreenVision && !string.IsNullOrWhiteSpace(_settings.VisionModel))
            {
                if (visionModelChanged) _visionPreloadTask = null;
                _ = StartVisionPreload();
            }
            else if (!_settings.ScreenVision && !string.IsNullOrWhiteSpace(_settings.VisionModel))
            {
                _ = _llm.UnloadModelAsync(_settings.VisionModel);
            }
        }
        else if (visionModelChanged)
        {
            if (!string.IsNullOrWhiteSpace(before.VisionModel) &&
                !string.Equals(before.VisionModel, _settings.Model, StringComparison.OrdinalIgnoreCase))
                _ = _llm.UnloadModelAsync(before.VisionModel);

            if (_settings.ScreenVision && !string.IsNullOrWhiteSpace(_settings.VisionModel))
            {
                _visionPreloadTask = null;
                _ = StartVisionPreload();
            }
        }

        if (before.WebSearch != _settings.WebSearch)
            StateLog($"поиск в интернете: {(_settings.WebSearch ? "включён" : "выключен")}");

        if (!string.Equals(before.Model, _settings.Model, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(before.BaseUrl, _settings.BaseUrl, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(before.Provider, _settings.Provider, StringComparison.OrdinalIgnoreCase))
            StateLog($"модель: {_settings.Model} @ {_settings.BaseUrl} ({_settings.Provider})");
    }

    /// <summary>Сводка для раздела «Обзор» в окне настроек.</summary>
    private SettingsOverviewInfo BuildSettingsOverview()
    {
        var facts = _settings.MemoryEnabled && _memory.IsAvailable ? _memory.GetFacts(500).Count : 0;
        var memory = !_settings.MemoryEnabled
            ? "выключена"
            : _memory.IsAvailable ? $"включена · фактов: {facts}" : "недоступна";

        var mood = _settings.MoodEnabled
            ? $"{_mood.MoodLabel} ({_mood.Mood:+0.00;-0.00;0.00})"
            : "выключено";

        var guard = _system32.IsActive ? "таймер идёт - извинись!" : "спокойна";

        var vision = _settings.ScreenVision
            ? $"вкл · {_settings.VisionModel}"
            : "выкл";

        return new SettingsOverviewInfo(
            Model: _settings.Model,
            Mood: mood,
            Memory: memory,
            Guard: guard,
            Microphone: AudioInput.Describe(_settings.MicrophoneDevice),
            Vision: vision);
    }

    /// <summary>Стирает факты, историю и выжимку - общий путь для меню и окна настроек.</summary>
    private void ForgetAllMemory(string source)
    {
        _memory.ClearAll();
        _history.Clear();
        StateLog($"память очищена ({source})");
        ShowBubble(LocalCommands.ClearMemoryReply);
    }

    /// <summary>Стирает память и историю по кнопке из окна настроек (подтверждение - в самом окне).</summary>
    private string ForgetAllMemoryFromSettings()
    {
        if (_busy || _listening)
            return "Фам сейчас занята - попробуй стереть память чуть позже.";

        ForgetAllMemory("меню настроек");
        return "Память очищена: Фам больше ничего о тебе не помнит.";
    }

    /// <summary>Возвращает Фам в правый нижний угол рабочего стола и запоминает позицию.</summary>
    private void ResetCompanionPosition()
    {
        StopWalking(returnHome: true, restorePose: true);

        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 40;
        Top = area.Bottom - Height;
        PersistPosition();
        StateLog("Фам возвращена в правый нижний угол экрана");
    }

    // ---------- окно ----------

    private void RestorePosition()
    {
        var area = SystemParameters.WorkArea;

        if (_settings.WindowLeft is double left && _settings.WindowTop is double top)
        {
            // Позиция могла остаться от другого разрешения или уехать за край:
            // держим на экране хотя бы полосу с облачком и головой персонажа.
            Left = Compat.Clamp(left, area.Left - Width + 120, area.Right - 120);
            Top = Compat.Clamp(top, area.Top, area.Bottom - 220);
            return;
        }

        Left = area.Right - Width - 40;
        Top = area.Bottom - Height;
    }

    private void PersistPosition()
    {
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        _settings.Save();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_handle)?.AddHook(WndProc);

        var style = GetWindowLong(_handle, GwlExStyle);
        SetWindowLong(_handle, GwlExStyle, style | WsExToolWindow);

        RegisterHotKey(_handle, HotkeyId, ModControl | ModAlt, VkQ);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            ToggleListening();
            return IntPtr.Zero;
        }

        if (msg != WmNcHitTest) return IntPtr.Zero;

        handled = true;
        return (IntPtr)HitTestScreen(lParam);
    }

    /// <summary>
    /// Клик-сквозь: прозрачные пиксели пропускают мышь к окнам под нами,
    /// непрозрачные - забирают. Иначе окно перекрыло бы весь угол экрана.
    /// </summary>
    private int HitTestScreen(IntPtr lParam)
    {
        var packed = lParam.ToInt64();
        var screenPoint = new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
        var local = PointFromScreen(screenPoint);

        if (local.Y < BubbleRowHeight)
            return BubbleContains(local) ? HtClient : HtTransparent;

        if (_mask.Length == 0) return HtClient;

        var scale = _settings.SpriteScale <= 0 ? 1 : _settings.SpriteScale;

        // экранные DIP -> пиксели холста -> блоки маски 2x2
        var x = local.X / scale;
        if (_facing < 0) x = _canvas.Width - x; // спрайт развёрнут зеркально
        var y = (local.Y - BubbleRowHeight) / scale;

        var mx = (int)(x / 2);
        var my = (int)(y / 2);

        if (mx < 0 || my < 0 || mx >= _maskWidth || my >= _maskHeight) return HtTransparent;

        return _mask[my * _maskWidth + mx] > 20 ? HtClient : HtTransparent;
    }

    private bool BubbleContains(Point local)
    {
        if (Bubble.Visibility != Visibility.Visible || Bubble.ActualWidth <= 0) return false;

        try
        {
            var origin = Bubble.TranslatePoint(new Point(0, 0), this);
            return new Rect(origin, new Size(Bubble.ActualWidth, Bubble.ActualHeight)).Contains(local);
        }
        catch
        {
            return false;
        }
    }

    // ---------- мышь ----------

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OpenInput();
            return;
        }

        _pressPoint = e.GetPosition(this);
        _dragging = true;
        _moved = false;
        CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;

        var delta = e.GetPosition(this) - _pressPoint;

        if (!_moved && (Math.Abs(delta.X) > 4 || Math.Abs(delta.Y) > 4))
        {
            _moved = true;
            _dancing = false;
            _danceTimer.Stop();

            // если её схватили посреди прогулки - остаётся там, где поймали, и дальше её тащат
            StopWalking(returnHome: false, restorePose: false);

            // тащат за шкирку - она упирается, сползает и возмущается (клип drag из Standby_C07)
            _animator.Play("drag");
        }

        if (!_moved) return;

        Left += delta.X;
        Top += delta.Y;
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;

        _dragging = false;
        ReleaseMouseCapture();

        if (_moved)
        {
            // отпустили - возвращаемся в обычную позу (если пока тащили, её не позвали слушать;
            // если музыка всё ещё играет - продолжает танцевать)
            if (_animator.CurrentClip.Equals("drag", StringComparison.OrdinalIgnoreCase))
            {
                if (_listening)
                {
                    _animator.Play("listen");
                }
                else
                {
                    PlayRest();
                }
            }

            PersistPosition();
            return;
        }

        ToggleListening();
    }

    // ---------- простой ----------

    private void ScheduleIdleVariation()
    {
        _idleTimer.Stop();
        _idleTimer.Interval = TimeSpan.FromSeconds(25 + _random.Next(25));
        _idleTimer.Start();
    }

    /// <summary>Раз в полминуты меняет позу, чтобы она не выглядела статуей.</summary>
    private void OnIdleTick(object? sender, EventArgs e)
    {
        ScheduleIdleVariation();

        // пока Фам ждёт извинений, она не устраивает весёлых смен поз и прогулок
        if (_system32.IsActive)
        {
            if (_system32.IsCountdownActive && !_busy && !_listening && !_dragging)
                _animator.Play("idle_grumpy");
            return;
        }

        if (_walking) return;

        // настроение на подъёме - она отправляется гулять по экрану
        if (TryStartHappyWalk()) return;

        if (_busy || _listening || _dancing || _music.IsMusic) return;
        if (!_animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase)) return;

        var variants = _animator.IdleVariants;
        if (variants.Count <= 1) return;

        // если ей скучно, она иногда начинает переминаться и оглядываться (клип shuffle)
        if (_settings.MoodEnabled && _mood.Boredom >= 0.55 && _random.NextDouble() < 0.25)
        {
            _animator.Play("shuffle");
            return;
        }

        var next = variants[_random.Next(variants.Count)];

        // настроение подсказывает позу: довольна - улыбается, не в духе - хмурится,
        // скучно - скучает, сонная - прикрывает глаза
        var preferred = _settings.MoodEnabled ? _mood.IdlePreference : "";
        if (preferred.Length > 0)
        {
            var favorite = ResolvePreferredIdle(variants, preferred);
            if (favorite is not null && _random.NextDouble() < 0.7) next = favorite;
        }

        // не два раза подряд одна и та же
        if (next.Equals(_animator.CurrentClip, StringComparison.OrdinalIgnoreCase) && variants.Count > 1)
        {
            var choices = variants.Where(v => !v.Equals(_animator.CurrentClip, StringComparison.OrdinalIgnoreCase)).ToList();
            next = choices[_random.Next(choices.Count)];
        }

        _animator.Play(next);
    }

    /// <summary>Ищет предпочтительную позу среди idle-вариантов; если её нет - запасную.</summary>
    private static string? ResolvePreferredIdle(IReadOnlyList<string> variants, string preferred)
    {
        var found = variants.FirstOrDefault(v => v.Equals(preferred, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found;

        // в манифесте может не оказаться новой позы - тогда используем старую
        if (preferred.Equals("idle_sleepy", StringComparison.OrdinalIgnoreCase))
            return variants.FirstOrDefault(v => v.Equals("idle_blink", StringComparison.OrdinalIgnoreCase));

        return null;
    }

    /// <summary>Раз в 3-6 минут она сама роняет фразу из игры - с переводом в облачке.</summary>
    private void ScheduleChatter()
    {
        _chatterTimer.Stop();

        if (!_settings.IdleChatter) return;

        var seconds = 180.0 + _random.Next(180);
        if (_settings.MoodEnabled) seconds *= _mood.ChatterFactor();

        _chatterTimer.Interval = TimeSpan.FromSeconds(Compat.Clamp(seconds, 90, 900));
        _chatterTimer.Start();
    }

    private void OnChatterTick(object? sender, EventArgs e)
    {
        ScheduleChatter();

        if (!_settings.IdleChatter || _busy || _listening || _system32.IsActive) return;
        if (_dancing || _walking || _music.IsMusic || _barks.IsPlaying) return;
        if (DateTime.UtcNow - _lastIdleSpeechUtc < TimeSpan.FromSeconds(IdleSpeechGapSeconds)) return;
        if (_chatter.Count == 0) return;
        if (!_animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase)) return;

        var played = _barks.Play("chatter");
        if (played is null) return;

        var name = Path.GetFileName(played);
        var line = _chatter.FirstOrDefault(x => string.Equals(x.File, name, StringComparison.OrdinalIgnoreCase))
                   ?? _chatter[_random.Next(_chatter.Count)];

        ShowBubble(line.Ru);
        _animator.Play(PickChatterClip(line));
        _ = ReturnToIdleAsync();
        _lastIdleSpeechUtc = DateTime.UtcNow;

        if (_settings.MoodEnabled)
        {
            _mood.OnChatter();
            _mood.Save(_memory);
            StateLog($"болтовня: {line.Ru} | {_mood.ShortState()}");
            _ = CheckIgnoredChatterAsync(_mood.LastInteractionUtc);
        }
    }

    // ---------- она сама начинает разговор ----------

    /// <summary>Раз в 2,5-5 минут (с поправкой на настроение) она сама заговаривает о чём-нибудь.</summary>
    private void ScheduleProactive()
    {
        _proactiveTimer.Stop();

        if (!_settings.ProactiveTalk) return;

        var factor = _settings.MoodEnabled ? _mood.ChatterFactor() : 1.0;
        _proactiveTimer.Interval = TimeSpan.FromSeconds(ProactiveTalk.DelaySeconds(_random, factor));
        _proactiveTimer.Start();
    }

    private void OnProactiveTick(object? sender, EventArgs e)
    {
        ScheduleProactive();

        if (!_settings.ProactiveTalk || _busy || _listening || _system32.IsActive) return;
        if (_dancing || _walking || _music.IsMusic || _barks.IsPlaying) return;
        if (!_animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase)) return;
        if (DateTime.UtcNow - _lastIdleSpeechUtc < TimeSpan.FromSeconds(IdleSpeechGapSeconds)) return;

        TryProactiveTalk();
    }

    /// <summary>
    /// Фам сама заводит разговор в простое: спрашивает о милом, подмечает активное окно,
    /// погоду, время суток и настроение, вспоминает факты из памяти. Реплика звучит голосом
    /// из игры, показывается в облачке и попадает в историю, чтобы следующий ответ был к месту.
    /// Возвращает true, если реплика прозвучала (удобно для livetest).
    /// </summary>
    private bool TryProactiveTalk()
    {
        if (!_settings.ProactiveTalk || _busy || _listening || _dancing || _walking || _music.IsMusic || _system32.IsActive) return false;
        if (!_animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase)) return false;

        string app = "";
        var weather = "";
        var idle = 0.0;

        if (_settings.ContextEnabled)
        {
            _context.Refresh();
            app = _context.ActiveApp;
            weather = _context.Weather ?? "";
            idle = _context.IdleSeconds;
        }

        var facts = _settings.MemoryEnabled ? _memory.GetFacts(20) : new List<string>();
        var moodOn = _settings.MoodEnabled;

        var ctx = new ProactiveContext
        {
            Now = DateTime.Now,
            MoodEnabled = moodOn,
            Mood = moodOn ? _mood.Mood : 0,
            Energy = moodOn ? _mood.Energy : 0.5,
            Boredom = moodOn ? _mood.Boredom : 0,
            MemoryEnabled = _settings.MemoryEnabled,
            ContextEnabled = _settings.ContextEnabled,
            ActiveApp = app,
            IdleSeconds = idle,
            Weather = weather,
            Facts = facts
        };

        var line = ProactiveTalk.Pick(ctx, _random, _recentProactive);
        if (string.IsNullOrWhiteSpace(line.Text)) return false;

        _barks.Play("chatter");
        ShowBubble(line.Text);
        _animator.Play(string.IsNullOrWhiteSpace(line.Clip) ? "talk" : line.Clip);
        _ = ReturnToIdleAsync();

        _lastIdleSpeechUtc = DateTime.UtcNow;
        _recentProactive.Enqueue(line.Text);
        while (_recentProactive.Count > RecentProactiveLimit) _recentProactive.Dequeue();

        // её вопрос остаётся в истории: следующий ответ милого модель увидит вместе с ним
        _history.Add(new ChatMessage("assistant", line.Text));
        TrimHistory();
        if (_settings.MemoryEnabled) _memory.AddMessage("assistant", line.Text);

        if (moodOn)
        {
            _mood.OnChatter();
            _mood.Save(_memory);
            StateLog($"сама завела разговор ({line.Kind}): {line.Text} | {_mood.ShortState()}");
            _ = CheckIgnoredChatterAsync(_mood.LastInteractionUtc);
        }
        else
        {
            StateLog($"сама завела разговор ({line.Kind}): {line.Text}");
        }

        // после вопроса можно ответить голосом без «фам», если она не в музыке и милый за компьютером;
        // пока звучит её реплика, «ухо» не держим - иначе Whisper услышит её саму
        if (_settings.WakeWord)
        {
            ClearFollowUp();
            _wake.Stop();

            if (line.IsQuestion && !_music.IsMusic && idle < 600)
                _ = ArmFollowUpAsync(0, ProactiveFollowUpSeconds, $"спросила сама: «{Shorten(line.Text, 80)}»");
            else
                _ = ResumeWakeAfterAsync(0);
        }

        return true;
    }

    /// <summary>Подбирает клип под смысл реплики болтовни: про выпивку - с бокалом, победные - с «V».</summary>
    private string PickChatterClip(ChatterLine line)
    {
        var text = (line.Jp + " " + line.Ru).ToLowerInvariant();

        if (Regex.IsMatch(text, "乾杯|чокн|тост"))
            return "cheers";

        if (Regex.IsMatch(text, "飲|お酒|ボトル|глот|выпь|бутылк|пьёш|пьеш|пью|стакан|бокал|алкогол"))
            return _random.NextDouble() < 0.5 ? "cheers" : "drink";

        if (Regex.IsMatch(text, "勝|やった|побед|ура|выигра"))
            return "victory";

        return "talk";
    }

    /// <summary>Если на её реплику в простое так и не отозвались - она это чувствует.</summary>
    private async Task CheckIgnoredChatterAsync(DateTime interactionBefore)
    {
        await Task.Delay(TimeSpan.FromSeconds(90));

        if (!_settings.MoodEnabled) return;
        if (_mood.LastInteractionUtc != interactionBefore) return; // отозвался - всё хорошо
        if (_busy || _listening) return;

        _mood.OnChatterIgnored();
        _mood.Save(_memory);
        StateLog("болтовню проигнорировали: " + _mood.ShortState());
    }

    /// <summary>Раз в минуту: суточный дрейф настроения, накопление скуки, сохранение состояния.</summary>
    private void OnMoodTick(object? sender, EventArgs e)
    {
        _mood.Update(DateTime.Now, _music.IsMusic);
        if (_settings.MoodEnabled) _mood.Save(_memory);

        var label = $"{_mood.MoodLabel}|{_mood.EnergyLabel}|{_mood.BoredomLabel}";
        if (label != _lastMoodLogged)
        {
            _lastMoodLogged = label;
            StateLog($"настроение: {_mood.ShortState()}; {_context.ShortState()}");
        }
    }

    // ---------- прогулка при высоком настроении ----------

    /// <summary>
    /// Если она свободна, а настроение на подъёме - отправляется гулять: до правого края экрана,
    /// до левого и обратно, после чего возвращается на прежнее место.
    /// </summary>
    private bool TryStartHappyWalk()
    {
        var canWalk =
            !_busy && !_listening && !_dragging && !_dancing && !_music.IsMusic &&
            !_barks.IsPlaying && !_system32.IsActive &&
            _animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase) &&
            _animator.HasClip("walk") &&
            DateTime.UtcNow >= _nextWalkUtc;

        if (!HappyWalk.ShouldStart(_mood.Mood, _settings.MoodEnabled, _settings.WalkWhenHappy, canWalk))
            return false;

        var area = SystemParameters.WorkArea;
        _walkRoute = HappyWalk.BuildRoute(Left, area.Right - Width, area.Left);
        if (_walkRoute.Count == 0) return false;

        _walkHomeLeft = Left;
        _walkLegIndex = 0;
        _walking = true;

        _animator.Play("walk");
        StartWalkLeg();
        StateLog($"настроение на подъёме ({_mood.Mood:+0.00;-0.00}) - иду гулять по экрану");
        return true;
    }

    private void StartWalkLeg()
    {
        var leg = _walkRoute[_walkLegIndex];
        Left = leg.From;
        SetFacing(FacingForLeg(leg));
        _walkPauseSeconds = 0;
        _walkWatch.Restart();
        _walkTimer.Start();
    }

    /// <summary>Кадр прогулки: двигает окно вдоль текущего отрезка маршрута.</summary>
    private void OnWalkTick(object? sender, EventArgs e)
    {
        if (!_walking)
        {
            _walkTimer.Stop();
            return;
        }

        // разговор, запись, танец или перетаскивание важнее прогулки
        if (_busy || _listening || _dragging || _dancing || WantsDance)
        {
            StopWalking(returnHome: !_dragging, restorePose: !_busy && !_listening && !_dragging);
            return;
        }

        // на развороте у края она на мгновение замирает, потом идёт обратно
        var elapsed = _walkWatch.Elapsed.TotalSeconds - _walkPauseSeconds;
        if (elapsed < 0) return;

        var leg = _walkRoute[_walkLegIndex];
        var duration = leg.DurationSeconds(HappyWalk.Speed);

        if (elapsed < duration)
        {
            Left = leg.LeftAt(elapsed, HappyWalk.Speed);
            return;
        }

        Left = leg.To;
        _walkLegIndex++;

        if (_walkLegIndex >= _walkRoute.Count)
        {
            FinishWalk();
            return;
        }

        // дошли до края - разворачиваемся, переводим дух и идём дальше
        SetFacing(FacingForLeg(_walkRoute[_walkLegIndex]));
        _walkPauseSeconds = HappyWalk.TurnPauseSeconds;
        _walkWatch.Restart();
    }

    private void FinishWalk()
    {
        _walking = false;
        _walkTimer.Stop();
        _walkWatch.Reset();
        _walkPauseSeconds = 0;
        Left = _walkHomeLeft;
        SetFacing(1);
        _nextWalkUtc = DateTime.UtcNow.AddSeconds(WalkCooldownMinSeconds + _random.Next(WalkCooldownSpreadSeconds));
        PlayRest();
        StateLog("прогулка закончена - вернулась на место");
    }

    /// <summary>Прерывает прогулку (разговор, музыка, колесо мыши); по желанию возвращает на прежнее место.</summary>
    private void StopWalking(bool returnHome, bool restorePose)
    {
        if (!_walking) return;

        _walking = false;
        _walkTimer.Stop();
        _walkWatch.Reset();
        _walkPauseSeconds = 0;

        if (returnHome) Left = _walkHomeLeft;
        SetFacing(1);
        _nextWalkUtc = DateTime.UtcNow.AddSeconds(WalkCooldownMinSeconds + _random.Next(WalkCooldownSpreadSeconds));

        if (restorePose && _animator.CurrentClip.Equals("walk", StringComparison.OrdinalIgnoreCase))
            PlayRest();
    }

    /// <summary>
    /// Исходный кадр Standby_C01 смотрит влево: идя налево, она остаётся как есть,
    /// а идя направо - зеркально разворачивается.
    /// </summary>
    private static int FacingForLeg(HappyWalk.Leg leg) => leg.Direction < 0 ? 1 : -1;

    /// <summary>Поворот спрайта: +1 - как есть, −1 - зеркально.</summary>
    private void SetFacing(int facing)
    {
        facing = facing < 0 ? -1 : 1;
        if (_facing == facing) return;

        _facing = facing;
        Sprite.RenderTransform = new ScaleTransform(facing, 1);
    }

    // ---------- разговор ----------

    private void ToggleListening()
    {
        if (_listening)
        {
            _ = FinishListeningAsync();
            return;
        }

        StartListening();
    }

    /// <summary>Начать запись вопроса: по клику, по горячей клавише или после слова «фам».</summary>
    private void StartListening()
    {
        if (_busy || _listening || _micTesting) return;

        StopWalking(returnHome: true, restorePose: false);
        _dancing = false;
        _danceTimer.Stop();

        // пока пишем вопрос, фоновый слушатель молчит - микрофон уже занят записью;
        // новое обращение открывает и новое окно продолжения после ответа
        ClearFollowUp();
        _wake.Stop();
        ApplyMicDevice();

        if (!_mic.Start())
        {
            ShowBubble($"Микрофон не открылся: {_mic.Error}");
            UpdateWake();
            return;
        }

        _listening = true;
        _animator.Play("listen");
        _listenTimer.Start();
        _barks.Play("listen");
        ShowBubble("Слушаю, милый…");
        WakeLog("слушаю вопрос");
    }

    // ---------- слово-обращение «фам» ----------

    /// <summary>Слушатель отдаёт короткие фразы с аудио-потока; распознаём и проверяем, не позвали ли её.</summary>
    private void OnWakePhrase(float[] samples)
    {
        if (!_settings.WakeWord) return;

        Dispatcher.BeginInvoke(() => _ = CheckWakePhraseAsync(samples));
    }

    private async Task CheckWakePhraseAsync(float[] samples)
    {
        if (_wakeChecking || _busy || _listening) return;

        _wakeChecking = true;
        var heardAtUtc = DateTime.UtcNow;

        try
        {
            var seconds = WakeRecognizer.Seconds(samples);
            var peak = WakeRecognizer.Peak(samples);
            if (peak < 0.005f) return;

            // окно продолжения проверяем по началу фразы: человек мог заговорить
            // за секунду до конца окна, а Whisper и модель отвечают уже после него
            var followUp = IsFollowUpPhrase(seconds, heardAtUtc);

            // Whisper теряет одиночное короткое слово без «воздуха» после него;
            // WakeRecognizer сам добавляет тишину и для коротких фраз пробует второй вариант обрамления
            // в окне продолжения «фам» уже не ждут: короткие реплики распознаём за один проход
            var text = TranscriptFilter.StripMarks(await WakeRecognizer.TranscribeAsync(
                _speech, samples, retryShort: !followUp)).Trim();
            var stamp = $"{seconds:0.0} с, пик {peak:0.00}";
            var hasWakeWord = WakeWord.TrySplit(text, out var request);

            // «стоп», «хватит», «остановись», «фам, пока» - конец разговора;
            // без «фам» слушаем только внутри открытого окна диалога, чтобы не реагировать
            // на случайное «остановись» в игре или разговоре с кем-то другим.
            // Пока идёт «таймер System32», «стоп» не отменяет требование извиниться -
            // реплика уходит в RunAsync, и Фам снова просит извинение.
            if (!_system32.IsCountdownActive && DialogueCommands.IsStop(text) && (hasWakeWord || (followUp && !_music.IsMusic)))
            {
                ClearFollowUp();
                _wake.Stop();
                WakeLog($"просьба остановиться ({stamp}): «{text}»");
                StopDialogue("голос");
                return;
            }

            if (hasWakeWord)
            {
                var hasQuestion = request.Count(char.IsLetter) >= 2;
                ClearFollowUp();
                WakeLog($"позвала: «{text}» ({stamp})" + (hasQuestion ? $" - вопрос сразу: «{request}»" : ""));

                if (!_busy && !_listening)
                {
                    _wake.Stop();

                    // «Фам, как дела?» - уже готовый вопрос, отвечаем сразу;
                    // просто «Фам» - включаем запись и ждём вопрос
                    if (hasQuestion)
                        _ = RunAsync(request, voice: true);
                    else
                        StartListening();
                }
            }
            else if (TranscriptFilter.LooksLikeHallucination(text))
            {
                // шум, музыка или тишина: Whisper «услышал» субтитры - не считаем это речью
                if (!string.IsNullOrWhiteSpace(text)) WakeLog($"шум ({stamp}): «{text}»");
            }
            else if (followUp && !_music.IsMusic && seconds >= 0.35 && text.Count(char.IsLetter) >= 2)
            {
                // только что ответила - можно продолжить вопрос без повторного «фам»
                ClearFollowUp();
                WakeLog($"продолжение ({stamp}): «{text}»");
                _wake.Stop();
                _ = RunAsync(text, voice: true);
            }
            else
            {
                WakeLog($"мимо ({stamp}): «{text}»");
            }
        }
        catch (Exception ex)
        {
            WakeLog($"сбой: {ex.Message}");
        }
        finally
        {
            _wakeChecking = false;
        }
    }

    /// <summary>Сейчас открыто окно «живого диалога»: после её ответа можно говорить без «фам».</summary>
    private bool IsFollowUpActive =>
        _settings.WakeWord && _followUpUntil != DateTime.MinValue &&
        DateTime.UtcNow >= _followUpFrom && DateTime.UtcNow < _followUpUntil;

    /// <summary>
    /// Попала ли фраза в окно продолжения: важно, когда человек начал говорить, а не когда
    /// Whisper закончил распознавание. В начало записи входит ~0,4 с тишины, поэтому
    /// заговорившему сразу после ответа даём небольшую фору.
    /// </summary>
    private bool IsFollowUpPhrase(double seconds, DateTime phraseHeardAtUtc)
    {
        if (!_settings.WakeWord) return false;
        return DialogueCommands.WindowCoversPhrase(_followUpFrom, _followUpUntil, seconds, phraseHeardAtUtc);
    }

    private void ClearFollowUp()
    {
        _followUpEpoch++;
        _followUpFrom = DateTime.MinValue;
        _followUpUntil = DateTime.MinValue;
    }

    /// <summary>Милый попросил остановиться: закрываем окно диалога и возвращаемся к слову «фам».</summary>
    private void StopDialogue(string source)
    {
        ClearFollowUp();
        _wake.Stop();

        ShowBubble(DialogueCommands.StopReply);
        _animator.Play("approve");
        _barks.Play("click");
        StateLog("диалог окончен по команде «стоп»");
        WakeLog($"диалог окончен ({source})");

        _ = ReturnToIdleAsync();
        _ = ResumeWakeAfterAsync(1200);
    }

    /// <summary>Слушатель заметил, что за 15 с вход почти не менялся - предупреждаем о выключенном/неверном микрофоне.</summary>
    private void OnWakeSilentInput(float maxRms, float noiseFloor)
    {
        var now = DateTime.UtcNow;
        if (now - _lastMicSilentNoticeUtc < TimeSpan.FromMinutes(10)) return;
        _lastMicSilentNoticeUtc = now;

        Dispatcher.BeginInvoke(() =>
        {
            if (_busy || _listening || _micTesting) return;

            WakeLog($"микрофон почти не слышит: максимум {maxRms:0.00000} за 15 с, шумовой пол {noiseFloor:0.00000} - проверьте кнопку mute, разъём и устройство ввода");
            ShowBubble("Микрофон почти не слышит. Проверьте, не выключен ли он, и устройство ввода: правый клик → «Микрофон».");
        });
    }

    /// <summary>Включает или выключает фоновое прослушивание по текущему состоянию.</summary>
    private void UpdateWake()
    {
        if (_settings.WakeWord && !_busy && !_listening && !_micTesting)
        {
            ApplyMicDevice();
            var wasRunning = _wake.IsRunning;

            if (!_wake.Start())
                WakeLog($"микрофон не открылся: {_wake.Error}");
            else if (!wasRunning)
                WakeLog(IsFollowUpActive ? "слушаю фон (диалог: можно продолжать без «фам»)" : "слушаю фон");
        }
        else
        {
            _wake.Stop();
            if (!_settings.WakeWord) ClearFollowUp();
        }
    }

    /// <summary>Короткий журнал прослушивания рядом с exe: видно, что она услышала и почему сработала.</summary>
    private static void WakeLog(string message)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "wake.log");
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 200_000) File.Delete(path);

            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // журнал не должен ломать прослушивание
        }
    }

    /// <summary>Ждём, пока её озвучка отзвучит, чтобы не принять её за реплику милого.</summary>
    private async Task WaitBarkEndAsync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (_barks.IsPlaying && sw.Elapsed.TotalSeconds < BarkWaitLimitSeconds)
            await Task.Delay(100);
    }

    /// <summary>Возврат «уха» после ответа: даём её голосу и колонкам отзвучать.</summary>
    private async Task ResumeWakeAfterAsync(int delayMs)
    {
        if (delayMs > 0) await Task.Delay(delayMs);
        await WaitBarkEndAsync();

        if (_busy || _listening || _dragging) return;

        UpdateWake();
    }

    /// <summary>
    /// Открывает окно продолжения разговора без слова «фам» после её ответа или вопроса.
    /// Ждёт окончания её озвучки, затем 8 секунд (или 12 после вопроса в простое) слушает
    /// продолжение; после следующего ответа окно открывается заново, пока милый не скажет «стоп».
    /// </summary>
    private async Task ArmFollowUpAsync(int delayMs, double seconds, string reason)
    {
        var epoch = ++_followUpEpoch;
        _followUpFrom = DateTime.MinValue;
        _followUpUntil = DateTime.MinValue;

        if (delayMs > 0) await Task.Delay(delayMs);
        await WaitBarkEndAsync();

        if (epoch != _followUpEpoch || !_settings.WakeWord) return;

        if (_busy || _listening || _dragging || _micTesting)
        {
            // она занята другим сценарием - тот сам вернёт «ухо», когда освободится
            return;
        }

        if (_music.IsMusic)
        {
            WakeLog("диалог: заиграла музыка - слушаю только «фам»");
            UpdateWake();
            return;
        }

        _followUpFrom = DateTime.UtcNow;
        _followUpUntil = _followUpFrom.AddSeconds(seconds);
        UpdateWake();
        WakeLog($"{reason}: можно продолжать без «фам» {seconds:0} с");
    }

    private void OnListenTick(object? sender, EventArgs e)
    {
        if (!_listening) return;

        var bars = new string('•', 1 + (int)(_mic.Level * 12));
        BubbleText.Text = $"Слушаю {bars}";

        var seconds = _mic.Seconds;

        // конец фразы: была речь и потом секунда тишины
        var finished = _mic.HasSpeech && _mic.QuietSeconds > SilenceToStop.TotalSeconds;

        // в микрофон так ничего и не попало - не держим её в «Слушаю» вечно
        var silent = !_mic.HasSpeech && seconds > MaxSilence.TotalSeconds;

        if (finished || silent || seconds > MaxUtterance.TotalSeconds)
            _ = FinishListeningAsync();
    }

    private async Task FinishListeningAsync()
    {
        if (!_listening) return;

        _listening = false;
        _listenTimer.Stop();

        var hadSpeech = _mic.HasSpeech;
        var maxRms = _mic.MaxRms;
        var peak = _mic.Peak;
        var avgRms = _mic.AverageRms;
        var samples = _mic.Stop();

        if (TimeSpan.FromSeconds((double)samples.Length / 16000) < MinUtterance)
        {
            WakeLog("слишком коротко - не расслышала");
            PlayRest();
            ShowBubble("Слишком коротко, милый. Скажи ещё разок~");
            if (_settings.WakeWord)
                _ = ArmFollowUpAsync(600, FollowUpWindowSeconds, "не расслышала");
            else
                _ = ResumeWakeAfterAsync(600);
            return;
        }

        // в микрофон не попало ни речи, ни вообще сигнала: это не «не расслышала», а молчащий вход
        if (!hadSpeech && peak < 0.001f && maxRms < 0.0005f)
        {
            WakeLog($"в микрофон не попало речи: средний RMS {avgRms:0.00000}, максимум {maxRms:0.00000}, пик {peak:0.000} - похоже, микрофон молчит");
            PlayRest();
            ShowBubble("Микрофон почти не слышит. Проверьте, не выключен ли он, и устройство ввода: правый клик → «Микрофон».");
            _ = ResumeWakeAfterAsync(600);
            return;
        }

        _busy = true;
        var answered = false;
        var retryDialogue = false;

        try
        {
            ShowBubble("Секундочку, милый…");
            _animator.Play("think");

            var text = TranscriptFilter.StripMarks(await _speech.TranscribeAsync(samples)).Trim();

            if (string.IsNullOrWhiteSpace(text) || TranscriptFilter.LooksLikeHallucination(text))
            {
                if (!string.IsNullOrWhiteSpace(text)) WakeLog($"похоже на шум: «{text}»");
                else WakeLog("речь не распознана");
                PlayRest();
                ShowBubble(_speech.Error is null ? "Не расслышала, милый. Повтори ещё разок~" : $"Ой… речь не работает, милый: {_speech.Error}");
                retryDialogue = _speech.Error is null;
                return;
            }

            // показываем, что именно услышали: сразу видно, если распознало мимо
            WakeLog($"вопрос: «{text}»");
            ShowBubble($"«{text}»");
            await Task.Delay(700);

            answered = true;
            await RunAsync(text, voice: true);
        }
        catch (Exception ex)
        {
            PlayRest();
            ShowBubble($"Сбой распознавания: {ex.Message}");
        }
        finally
        {
            _busy = false;

            // после ответа RunAsync сам открывает окно продолжения; если не расслышала -
            // даём повторить без слова «фам», пока не закончится короткое окно диалога
            if (!answered)
            {
                if (retryDialogue && _settings.WakeWord)
                    _ = ArmFollowUpAsync(600, FollowUpWindowSeconds, "не расслышала");
                else
                    _ = ResumeWakeAfterAsync(800);
            }
        }
    }

    private void OpenInput()
    {
        if (_busy) return;

        var input = new InputWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Left + Math.Max(0, (Width - 380) / 2),
            Top = Top + 40
        };

        var accepted = input.ShowDialog() == true;
        var text = input.Text;

        if (accepted && !string.IsNullOrWhiteSpace(text))
            _ = RunAsync(text!, voice: false);
    }

    /// <summary>Полный цикл: вопрос -> (память/локальная команда или модель) -> ответ в облачке.</summary>
    /// <param name="voice">Реплика пришла голосом: после ответа открывается окно для продолжения без «фам».</param>
    private async Task RunAsync(string userText, bool voice = false)
    {
        // Сильные грубые оскорбления в адрес Фам обрабатываются без модели:
        // угроза «удалить System32» → окно с 30-секундным таймером → извинение.
        // Файлы при этом не трогаются: это чистая бутафория.
        var guardAction = _system32.OnUserMessage(userText);
        if (guardAction != System32GuardAction.None)
        {
            HandleSystem32GuardAction(userText, guardAction, voice);
            return;
        }

        if (DialogueCommands.IsStop(userText))
        {
            StopDialogue(voice ? "голос" : "текст");
            return;
        }

        _busy = true;
        StopWalking(returnHome: true, restorePose: false);
        _dancing = false;
        _danceTimer.Stop();
        ClearFollowUp();
        _wake.Stop();

        var clearedAll = false;
        var localHandled = false;
        var screenLook = false;
        var modelFailed = false;

        try
        {
            _animator.Play("think");
            ShowBubble("Мм…");

            if (_settings.MoodEnabled)
            {
                _mood.OnUserMessage(userText);
                _mood.Save(_memory);
                StateLog($"реплика: «{Shorten(userText, 120)}» | {_mood.ShortState()}");
            }

            if (_settings.MemoryEnabled &&
                MemoryPatterns.TryExtractFact(userText, out var autoFact) && _memory.AddFact(autoFact))
                StateLog($"запомнила автоматически: {autoFact}");

            _history.Add(new ChatMessage("user", userText));
            TrimHistory();

            string reply;

            // шашки: старт партии и объявление сторон понимаются сразу, без языковой модели
            if (TryHandleCheckersCommand(userText, out var checkersReply))
            {
                reply = checkersReply;
                localHandled = true;
                WakeLog($"локальный ответ (шашки): {reply}");
            }
            // голосовой запуск: фразы и пути из настроек (раздел «Голосовой запуск») - раньше встроенных команд
            else if (VoiceLauncher.TryFindMatch(_settings.VoiceLaunchEntries, userText, out var voiceLaunch))
            {
                reply = await VoiceLauncher.ExecuteAsync(voiceLaunch, _computer.OpenPathAsync);
                localHandled = true;
                WakeLog($"голосовой запуск «{voiceLaunch.Phrase}»: {reply}");
            }
            // команды компьютеру: «сделай громче», «открой блокнот», «поставь таймер…» - без модели
            else if (ComputerCommands.TryParse(userText, DateTime.Now, out var computerCommand))
            {
                reply = await ComputerCommands.ExecuteAsync(computerCommand, _computer, DateTime.Now);
                localHandled = true;
                WakeLog($"команда компьютеру ({computerCommand.Kind}): {reply}");
            }
            else if (LocalCommands.TryHandle(userText, _memory, _settings.MemoryEnabled, DateTime.Now, out var localReply, out clearedAll,
                    _media.Current, _music.IsMusic ? _music.Profile : null, _settings.MoodEnabled ? _mood : null))
            {
                reply = localReply;
                localHandled = true;
                WakeLog($"локальный ответ: {reply}");

                if (clearedAll)
                {
                    _history.Clear();
                    StateLog("память очищена командой");
                }
            }
            else
            {
                _context.Refresh();

                var wantsSearch = WebSearch.IsSearchRequest(userText);
                // «какая погода?» без города - не в поиск: погоду за окном она уже знает из обстановки
                if (wantsSearch)
                {
                    var askedQuery = WebSearch.ExtractQuery(userText);
                    if (WebSearch.IsWeatherQuery(askedQuery) && WebSearch.ExtractCity(askedQuery).Length == 0)
                        wantsSearch = false;
                }

                var screenLookWanted = _settings.ScreenVision &&
                    ScreenVision.WantsScreenLook(userText, _context.ActiveApp, _context.ActiveTitle);
                var explicitWeb = wantsSearch && WebSearch.HasExplicitWebWords(userText);

                // просьба поискать («посмотри в интернете…», «загугли…») главнее взгляда на экран,
                // хотя в ней и звучит «посмотри»; если же реплика про экран или игру («подскажи,
                // что делать», «что там?»), а явной отсылки к интернету нет - смотрит на экран
                if (wantsSearch && (!screenLookWanted || explicitWeb))
                {
                    var query = WebSearch.ExtractQuery(userText);
                    if (!_settings.WebSearch)
                    {
                        reply = WebSearch.DisabledReply;
                        localHandled = true;
                        WakeLog($"поиск в интернете выключен: {reply}");
                    }
                    else if (query.Length == 0)
                    {
                        reply = WebSearch.EmptyQueryReply;
                        localHandled = true;
                        WakeLog("поиск в интернете: пустой запрос");
                    }
                    else
                    {
                        ShowBubble("Гляну в интернете, милый…");
                        var searchSw = System.Diagnostics.Stopwatch.StartNew();
                        var outcome = await WebSearch.SearchAsync(query);
                        searchSw.Stop();

                        if (outcome.Status == WebSearch.SearchStatus.Ok)
                        {
                            StateLog($"поиск: «{Shorten(query, 120)}» - {outcome.Results.Count} рез. за {searchSw.Elapsed.TotalSeconds:0.0} с ({WebSearch.DescribeResults(outcome.Results)})");

                            // выдержки из выдачи - отдельным системным сообщением после реплики милого:
                            // так маленькая модель опирается на них, а не на свои догадки. Память ужимается,
                            // а история берётся по остатку бюджета контекста, чтобы характер не обрезался.
                            var messages = PromptBudget.BuildMessages(
                                BuildSystemPrompt(compact: true), _history, WebSearch.BuildPrompt(query, outcome.Results));

                            reply = ReplyStyle.Clean(await _llm.ChatAsync(messages));
                            modelFailed = IsLlmFailure(reply);
                            WakeLog(modelFailed
                                ? $"поиск «{Shorten(query, 80)}» ({outcome.Results.Count} рез.): модель не справилась: {reply}"
                                : $"поиск «{Shorten(query, 80)}» ({outcome.Results.Count} рез.): ответ: {reply}");
                        }
                        else
                        {
                            var failed = outcome.Status == WebSearch.SearchStatus.Failed;
                            reply = failed ? WebSearch.NetworkFailureReply : WebSearch.NothingFoundReply;
                            localHandled = true;
                            StateLog($"поиск: «{Shorten(query, 120)}» - {(failed ? "не удался" : "ничего не нашла")} за {searchSw.Elapsed.TotalSeconds:0.0} с" +
                                     (outcome.Detail.Length > 0 ? $" ({outcome.Detail})" : ""));
                            WakeLog($"поиск «{Shorten(query, 80)}»: {reply}");
                        }
                    }
                }
                else if (screenLookWanted)
                {
                    screenLook = true;
                    reply = ReplyStyle.Clean(await LookAtScreenAsync(userText));
                    modelFailed = IsLlmFailure(reply);
                    WakeLog(modelFailed ? $"зрячая модель не справилась: {reply}" : $"ответ по экрану: {reply}");
                }
                else
                {
                    var messages = PromptBudget.BuildMessages(BuildSystemPrompt(), _history);

                    reply = ReplyStyle.Clean(await _llm.ChatAsync(messages));
                    modelFailed = IsLlmFailure(reply);
                    WakeLog(modelFailed ? $"модель не справилась: {reply}" : $"ответ: {reply}");

                    // честное «не знаю» на общий вопрос по фактам: сама заглядывает в интернет
                    // и отвечает уже по выдержкам; если поиск не удался - остаётся честный ответ
                    if (!modelFailed && _settings.WebSearch && WebSearch.ShouldSearchAfterReply(userText, reply))
                    {
                        var query = WebSearch.ExtractQuery(userText);
                        ShowBubble("Секунду, милый, гляну в интернете…");
                        var fallbackSw = System.Diagnostics.Stopwatch.StartNew();
                        var outcome = await WebSearch.SearchAsync(query);
                        fallbackSw.Stop();

                        if (outcome.Status == WebSearch.SearchStatus.Ok)
                        {
                            StateLog($"поиск после «не знаю»: «{Shorten(query, 120)}» - {outcome.Results.Count} рез. за {fallbackSw.Elapsed.TotalSeconds:0.0} с ({WebSearch.DescribeResults(outcome.Results)})");
                            var searchMessages = PromptBudget.BuildMessages(
                                BuildSystemPrompt(compact: true), _history, WebSearch.BuildPrompt(query, outcome.Results));
                            var searched = ReplyStyle.Clean(await _llm.ChatAsync(searchMessages));
                            if (IsLlmFailure(searched))
                            {
                                WakeLog($"поиск после «не знаю» «{Shorten(query, 80)}» ({outcome.Results.Count} рез.): модель не справилась: {searched}");
                            }
                            else
                            {
                                reply = searched;
                                WakeLog($"поиск после «не знаю» «{Shorten(query, 80)}» ({outcome.Results.Count} рез.): ответ: {searched}");
                            }
                        }
                        else
                        {
                            var failed = outcome.Status == WebSearch.SearchStatus.Failed;
                            StateLog($"поиск после «не знаю»: «{Shorten(query, 120)}» - {(failed ? "не удался" : "ничего не нашла")} за {fallbackSw.Elapsed.TotalSeconds:0.0} с" +
                                     (outcome.Detail.Length > 0 ? $" ({outcome.Detail})" : ""));
                        }
                    }
                }
            }

            // сырую ошибку сервера ([404] model not found и подобные) показываем понятной фразой Фам
            if (modelFailed)
                reply = ModelErrors.ExplainReplyFailure(reply, _settings.Model, _settings.Provider);

            if (!clearedAll)
            {
                // неудачный ответ модели (нет связи, таймаут, ошибка) не кладём в историю и память:
                // иначе Фам потом сама вспоминает «модель не отвечает» и повторяет это в разговоре
                if (modelFailed)
                {
                    RollbackPendingUserTurn(userText);
                }
                else
                {
                    _history.Add(new ChatMessage("assistant", reply));
                    TrimHistory();

                    if (_settings.MemoryEnabled)
                    {
                        _memory.AddMessage("user", userText);
                        _memory.AddMessage("assistant", reply);
                    }
                }
            }

            if (_settings.MoodEnabled && !modelFailed)
            {
                _mood.OnAssistantReply();
                _mood.Save(_memory);
            }

            ShowBubble(reply);

            // ответ пришёл - оживаем: клип под смысл ответа и короткая голосовая фраза из игры;
            // если модель не справилась - её мутит (puke) и звучит ворчливая реплика
            if (modelFailed)
            {
                _animator.Play("puke");
                _barks.Play("error");
            }
            else
            {
                _animator.Play(PickReplyClip(userText, reply, localHandled || screenLook));
                _barks.Play("answer");
            }
        }
        catch (Exception ex)
        {
            RollbackPendingUserTurn(userText);
            _animator.Play("puke");
            _barks.Play("error");
            ShowBubble($"Модель не ответила: {ex.Message}");
            WakeLog($"ошибка модели: {ex.Message}");
        }
        finally
        {
            _busy = false;

            // после голосового ответа окно продолжения без «фам» открывается заново;
            // после текстового - просто возвращаем «ухо» к слову «фам».
            // Окно ждёт окончания её озвучки, чтобы не принять её за реплику милого.
            if (voice && _settings.WakeWord)
                _ = ArmFollowUpAsync(ReplyBarkResumeDelayMs, FollowUpWindowSeconds, "ответила");
            else
                _ = ResumeWakeAfterAsync(ReplyBarkResumeDelayMs);

            // она ещё «договаривает»: через несколько секунд возвращается в спокойную позу
            _ = ReturnToIdleAsync();
            _ = SummarizeMemoryAsync();
        }
    }

    /// <summary>
    /// Реакция на сильное оскорбление или извинение: без языковой модели, без файловых операций.
    /// Угроза и таймер - только облачко, анимация, звук и бутафорское окно.
    /// </summary>
    private void HandleSystem32GuardAction(string userText, System32GuardAction action, bool voice)
    {
        _busy = true;
        StopWalking(returnHome: true, restorePose: false);
        _dancing = false;
        _danceTimer.Stop();
        ClearFollowUp();
        _wake.Stop();

        try
        {
            _history.Add(new ChatMessage("user", userText));
            TrimHistory();

            if (_settings.MoodEnabled)
            {
                _mood.OnUserMessage(userText);
                _mood.Save(_memory);
            }

            string reply;
            switch (action)
            {
                case System32GuardAction.Threat:
                    reply = System32Guard.ThreatReply;
                    _animator.Play("idle_grumpy");
                    _barks.Play("error");
                    break;

                case System32GuardAction.StartCountdown:
                    reply = System32Guard.CountdownReply;
                    _animator.Play("idle_grumpy");
                    OpenSystem32TimerWindow();
                    _barks.Play("error");
                    break;

                case System32GuardAction.Forgiven:
                    reply = System32Guard.ForgivenReply;
                    CloseSystem32TimerWindow();
                    _animator.Play("approve");
                    _barks.Play("answer");
                    break;

                default:
                    reply = _system32.Stage == System32GuardStage.Expired
                        ? System32Guard.ExpiredNagReply
                        : System32Guard.CountdownNagReply;
                    _animator.Play("idle_grumpy");
                    _barks.Play("error");
                    break;
            }

            _history.Add(new ChatMessage("assistant", reply));
            TrimHistory();

            if (_settings.MemoryEnabled)
            {
                _memory.AddMessage("user", userText);
                _memory.AddMessage("assistant", reply);
            }

            if (_settings.MoodEnabled)
            {
                _mood.OnAssistantReply();
                _mood.Save(_memory);
            }

            ShowBubble(reply);
            StateLog($"System32-эскалация ({action}, стадия {_system32.Stage}): «{Shorten(userText, 100)}» → {reply}");
            WakeLog($"System32 ({action}): {reply}");
        }
        catch (Exception ex)
        {
            _animator.Play("puke");
            _barks.Play("error");
            ShowBubble($"Ой… что-то пошло не так с охраной System32: {ex.Message}");
            StateLog($"System32-эскалация: ошибка {ex.Message}");
        }
        finally
        {
            _busy = false;

            if (voice && _settings.WakeWord)
                _ = ArmFollowUpAsync(ReplyBarkResumeDelayMs, FollowUpWindowSeconds, "ответила");
            else
                _ = ResumeWakeAfterAsync(ReplyBarkResumeDelayMs);

            _ = ReturnToIdleAsync();
        }
    }

    /// <summary>Открывает бутафорское окно с обратным отсчётом и полем для извинения.</summary>
    private void OpenSystem32TimerWindow()
    {
        CloseSystem32TimerWindow();

        var window = new System32TimerWindow(System32Guard.CountdownSeconds);
        var area = SystemParameters.WorkArea;
        window.Left = area.Left + Math.Max(0, (area.Width - window.Width) / 2);
        window.Top = area.Top + Math.Max(0, (area.Height - window.Height) / 2);

        window.Expired += OnSystem32TimerExpired;
        window.ApologySubmitted += OnSystem32ApologySubmitted;
        window.ClosedByUser += OnSystem32TimerClosedByUser;

        _system32Window = window;
        window.Show();
        window.Activate();
        StateLog($"System32: открыто окно таймера на {System32Guard.CountdownSeconds} с (файлы не трогаются)");
    }

    /// <summary>Закрывает окно таймера со стороны основного окна, не поднимая событий пользователя.</summary>
    private void CloseSystem32TimerWindow()
    {
        var window = _system32Window;
        _system32Window = null;
        if (window is null) return;

        window.Expired -= OnSystem32TimerExpired;
        window.ApologySubmitted -= OnSystem32ApologySubmitted;
        window.ClosedByUser -= OnSystem32TimerClosedByUser;

        try { window.CloseFromOwner(); }
        catch { /* окно уже могло закрыться */ }
    }

    /// <summary>Таймер дошёл до нуля: файлы, конечно, целы, но Фам всё ещё просит извиниться.</summary>
    private void OnSystem32TimerExpired()
    {
        if (!_system32.OnCountdownExpired()) return;

        _wake.Stop();
        ClearFollowUp();

        ShowBubble(System32Guard.ExpiredReply);
        _animator.Play("idle_grumpy");
        _barks.Play("error");

        StateLog("System32: таймер истёк - ничего не удалено (бутафория), Фам всё ещё ждёт извинений");
        WakeLog("System32: таймер истёк, файлы не тронуты - ждём извинение");

        if (_settings.WakeWord)
            _ = ArmFollowUpAsync(ReplyBarkResumeDelayMs, FollowUpWindowSeconds, "таймер System32 истёк");
        else
            _ = ResumeWakeAfterAsync(ReplyBarkResumeDelayMs);

        _ = ReturnToIdleAsync();
    }

    /// <summary>Милый нажал «Извиниться» в окне таймера: передаём текст в обычный разбор реплики.</summary>
    private void OnSystem32ApologySubmitted(string text)
    {
        if (_busy || _listening) return;
        if (!_system32.IsCountdownActive) return;
        if (!System32Guard.IsApology(text) || System32Guard.IsSevereInsult(text)) return;

        _ = RunAsync(text, voice: false);
    }

    /// <summary>Окно таймера закрыли после окончания отсчёта, не извинившись: таймер уже не идёт, обида сбрасывается.</summary>
    private void OnSystem32TimerClosedByUser()
    {
        var window = _system32Window;
        _system32Window = null;
        if (window is not null)
        {
            window.Expired -= OnSystem32TimerExpired;
            window.ApologySubmitted -= OnSystem32ApologySubmitted;
            window.ClosedByUser -= OnSystem32TimerClosedByUser;
        }

        if (!_system32.IsActive) return;

        _system32.Reset();
        _wake.Stop();
        ClearFollowUp();

        ShowBubble(System32Guard.CancelledReply);
        _animator.Play("idle_bored");
        _barks.Play("error");

        StateLog("System32: окно таймера закрыто без извинений - отсчёт отменён, файлы не тронуты");
        WakeLog("System32: окно закрыто крестиком, ожидание сброшено");

        _ = ReturnToIdleAsync();
        _ = ResumeWakeAfterAsync(ReplyBarkResumeDelayMs);
    }

    /// <summary>Клип под смысл ответа: удачная память - «V», забывание - довольный жест, выпивка - бокал, иначе разговор.</summary>
    private string PickReplyClip(string userText, string reply, bool localHandled)
    {
        if (localHandled)
        {
            if (reply.StartsWith("Запомнила", StringComparison.OrdinalIgnoreCase) ||
                reply.StartsWith("Это я и так помню", StringComparison.OrdinalIgnoreCase))
                return "victory";

            if (reply.StartsWith("Забыла", StringComparison.OrdinalIgnoreCase) ||
                reply.Contains("всё забыла", StringComparison.OrdinalIgnoreCase))
                return "approve";

            return "talk";
        }

        var text = userText.ToLowerInvariant();
        if (Regex.IsMatch(text, @"выпьем|выпить|тост|чокн|бутылк|налей|налью|шампанск|коньяк|виски|вин[ао]\b|пив[ао]\b"))
            return _random.NextDouble() < 0.5 ? "cheers" : "drink";

        if (Regex.IsMatch(text, @"ура|побед|получилось|сдал[аи]?\b|выиграл|успех|готово"))
            return "victory";

        return "talk";
    }

    /// <summary>
    /// При запуске: если локальная Ollama не отвечает (например, после перезагрузки её сервер ещё
    /// не поднялся), пробует запустить ollama.exe из OllamaPath/PATH, затем греет зрячую модель.
    /// </summary>
    private async Task StartLocalModelsAsync()
    {
        var available = await OllamaLauncher.EnsureRunningAsync(_llm, _settings, StateLog);
        if (available && _settings.ScreenVision && !string.IsNullOrWhiteSpace(_settings.VisionModel))
            await StartVisionPreload();
    }

    /// <summary>Готовит Whisper в фоне и пишет в state.log, какой рантайм загрузился (Cpu или CpuNoAvx).</summary>
    private async Task PrepareSpeechAsync()
    {
        var ok = await _speech.PrepareAsync().ConfigureAwait(false);
        StateLog(ok
            ? $"речь: Whisper готова (рантайм {_speech.RuntimeName})"
            : $"речь: Whisper не запустилась - {_speech.Error}");
    }

    /// <summary>Фоновый прогрев зрячей модели; повторный вызов не запускает второй параллельный прогрев.</summary>
    private Task StartVisionPreload()
    {
        if (_visionPreloadTask is { IsCompleted: false }) return _visionPreloadTask;
        _visionPreloadTask = PreloadVisionAsync();
        return _visionPreloadTask;
    }

    /// <summary>Убирает из истории только что добавленную реплику милого, если ответ модели не удался.</summary>
    private void RollbackPendingUserTurn(string userText)
    {
        if (_history.Count > 0 &&
            _history[^1].Role == "user" &&
            _history[^1].Content == userText)
            _history.RemoveAt(_history.Count - 1);
    }

    /// <summary>Прогрев зрячей модели в фоне при запуске (не блокирует окно и голос).</summary>
    private async Task PreloadVisionAsync()
    {
        var model = _settings.VisionModel;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = await _llm.PreloadVisionModelAsync(model);
        sw.Stop();
        if (ok) StateLog($"экран: модель {model} прогрета за {sw.Elapsed.TotalSeconds:0.0} с");
        else StateLog($"экран: модель {model} не прогрелась (Ollama недоступна или модели нет)");
    }

    /// <summary>
    /// Снимок экрана (без самой Фам) → зрячая модель в локальной Ollama → короткий ответ-подсказка.
    /// Окно на время снимка прячется, чтобы она не попала в кадр; скриншот никуда не сохраняется.
    /// Перед запросом освобождается видеопамять от текстовой модели, чтобы зрячая считалась на GPU даже в игре.
    /// </summary>
    private async Task<string> LookAtScreenAsync(string userText)
    {
        if (string.IsNullOrWhiteSpace(_settings.VisionModel))
            return "У меня не выбрана зрячая модель, милый: впиши VisionModel в settings.json (например, qwen3-vl:8b-instruct).";

        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        ScreenShot shot;
        long shotMs;
        try
        {
            _context.Refresh();
            var wasVisible = Visibility;
            Visibility = Visibility.Hidden;
            try
            {
                await Task.Delay(120); // даём окну исчезнуть с экрана
                var captureSw = System.Diagnostics.Stopwatch.StartNew();
                shot = ScreenCapture.CaptureJpeg(maxWidth: 1280, jpegQuality: 75);
                captureSw.Stop();
                shotMs = captureSw.ElapsedMilliseconds;
            }
            finally
            {
                Visibility = wasVisible;
            }
        }
        catch (Exception ex)
        {
            StateLog($"экран: снимок не удался: {ex.Message}");
            return $"Не получилось глянуть на экран, милый: {ex.Message}";
        }

        ShowBubble("Гляжу на экран, милый…");
        StateLog($"экран: снимок {shot.Width}×{shot.Height} (исходный {shot.SourceWidth}×{shot.SourceHeight}), {shot.Jpeg.Length / 1024} КБ за {shotMs} мс");

        // В игре текстовая и зрячая модели вместе не помещаются в видеопамять: Ollama уводит часть
        // расчётов на процессор, и ответ ждётся минутами. Выгружаем текстовую - следующее обычное
        // сообщение само загрузит её обратно (около секунды-двух).
        if (!string.IsNullOrWhiteSpace(_settings.Model) &&
            !string.Equals(_settings.Model, _settings.VisionModel, StringComparison.OrdinalIgnoreCase))
            await _llm.UnloadModelAsync(_settings.Model);

        var prompt = ScreenVision.BuildPrompt(userText, _context.ActiveApp, _context.ActiveTitle);
        // Если зрячая модель ещё грузится с диска (например, фоновый прогрев после запуска),
        // сначала дожидаемся его: иначе запрос встаёт в очередь Ollama и 30 секунд таймаута
        // истекают ещё до начала ответа. Прогретой модели по-прежнему даём только 30 секунд.
        var visionLoaded = await _llm.IsModelLoadedAsync(_settings.VisionModel);
        if (!visionLoaded && _visionPreloadTask is { IsCompleted: false } preload)
        {
            ShowBubble("Секунду, милый, зрячая модель ещё грузится с диска…");
            StateLog($"экран: {_settings.VisionModel} ещё загружается, жду окончания прогрева");
            await preload;
            visionLoaded = await _llm.IsModelLoadedAsync(_settings.VisionModel);
        }

        var timeout = visionLoaded ? VisionTimeout : VisionColdTimeout;
        if (!visionLoaded)
        {
            ShowBubble("Секунду, милый, зрячая модель грузится с диска…");
            StateLog($"экран: {_settings.VisionModel} не загружена - жду холодную загрузку до {timeout.TotalMinutes:0} мин");
        }

        var sw = new System.Diagnostics.Stopwatch();
        sw.Start();
        using var cts = new CancellationTokenSource(timeout);
        var reply = await _llm.ChatWithImageAsync(prompt, shot.Jpeg, _settings.VisionModel, cts.Token);
        sw.Stop();
        StateLog($"экран: {_settings.VisionModel} ответила за {sw.Elapsed.TotalSeconds:0.0} с ({(visionLoaded ? "прогретая" : "холодная")}, всего {totalSw.Elapsed.TotalSeconds:0.0} с): {Shorten(reply, 160)}");

        if (reply.StartsWith("[404]", StringComparison.Ordinal) || reply.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return $"Я пока слепая, милый: в Ollama нет зрячей модели «{_settings.VisionModel}». Открой настройки, раздел «Экран и интернет»: под списком есть кнопка «Скачать модель» - или скачай вручную: ollama pull {_settings.VisionModel}";

        if (reply.StartsWith("[400]", StringComparison.Ordinal))
            return $"Я пока не вижу картинок, милый: модель «{_settings.VisionModel}» их не понимает. Нужна зрячая, например qwen3-vl:8b-instruct: ollama pull qwen3-vl:8b-instruct";

        if (reply.StartsWith("Модель не ответила", StringComparison.Ordinal))
            return $"Модель не ответила вовремя: не успела разглядеть экран, милый. Попробуй ещё разок.";

        return reply;
    }

    /// <summary>
    /// Явная команда «скриншот»: прячет окно Фам, снимает весь рабочий стол и кладёт JPEG
    /// в «Изображения\FemmeSoule». Обычные взгляды на экран по-прежнему нигде не сохраняются.
    /// </summary>
    private async Task<ComputerOutcome> TakeComputerScreenshotAsync()
    {
        ScreenShot shot;
        var wasVisible = Visibility;
        Visibility = Visibility.Hidden;
        try
        {
            await Task.Delay(140); // даём окну исчезнуть с экрана
            shot = ScreenCapture.CaptureJpeg(maxWidth: 4096, jpegQuality: 92);
        }
        catch (Exception ex)
        {
            StateLog($"скриншот: не удался: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не удалось снять экран");
        }
        finally
        {
            Visibility = wasVisible;
        }

        try
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrWhiteSpace(pictures)) pictures = Path.Combine(AppContext.BaseDirectory, "Screenshots");
            var folder = Path.Combine(pictures, "FemmeSoule");
            Directory.CreateDirectory(folder);

            var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var path = Path.Combine(folder, $"screenshot_{stamp}.jpg");
            for (var i = 2; File.Exists(path); i++)
                path = Path.Combine(folder, $"screenshot_{stamp}_{i}.jpg");

            await Compat.WriteAllBytesAsync(path, shot.Jpeg);
            StateLog($"скриншот: {shot.Width}×{shot.Height} (экран {shot.SourceWidth}×{shot.SourceHeight}), {shot.Jpeg.Length / 1024} КБ → {path}");
            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            StateLog($"скриншот: не удалось сохранить: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не получилось сохранить файл");
        }
    }

    /// <summary>Сработал таймер или напоминание: показываем облачко, когда она не занята ответом.</summary>
    private void OnComputerNotification(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnComputerNotification(message)));
            return;
        }

        if (_busy || _listening || _barks.IsPlaying)
        {
            var tries = 0;
            var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            retry.Tick += (_, _) =>
            {
                if (++tries < 45 && (_busy || _listening || _barks.IsPlaying)) return;
                retry.Stop();
                ShowComputerNotification(message);
            };
            retry.Start();
            return;
        }

        ShowComputerNotification(message);
    }

    private void ShowComputerNotification(string message)
    {
        ShowBubble(message);
        _animator.Play("talk");
        _barks.Play("answer");
        StateLog($"напоминание: {message}");
        _ = ReturnToIdleAsync();
    }

    /// <summary>
    /// Системный промпт: характер + память + настроение + обстановка за компьютером и музыка.
    /// compact - для ответа с выдержками из интернета: память короче, чтобы всё уместилось в окно модели.
    /// </summary>
    private string BuildSystemPrompt(bool compact = false)
    {
        var sb = new StringBuilder(_settings.SystemPrompt.Trim());

        if (_settings.MemoryEnabled)
        {
            var memory = _memory.BuildPromptSection(compact ? 8 : 20, compact ? 450 : 900);
            if (memory.Length > 0) sb.Append("\n\n").Append(memory);
        }

        if (_settings.MoodEnabled)
            sb.Append("\n\n").Append(_mood.BuildPromptSection());

        if (_settings.ContextEnabled)
        {
            var context = _context.BuildPromptSection();
            if (context.Length > 0) sb.Append("\n\n").Append(context);

            sb.Append("\n\n").Append(BuildMusicPrompt());
        }

        // маленькая модель лучше держит тон, если главное о характере напомнить в самом конце
        if (string.Equals(_settings.SystemPrompt.Trim(), AppSettings.DefaultSystemPrompt, StringComparison.Ordinal))
            sb.Append("\n\n").Append(AppSettings.PersonaReminder);

        return sb.ToString();
    }

    /// <summary>
    /// Что она знает о музыке прямо сейчас: название трека из медиа-центра Windows
    /// (если плеер его отдаёт) и характер звука - темп, энергия, бас.
    /// </summary>
    private string BuildMusicPrompt()
    {
        var sb = new StringBuilder();
        var playing = _music.IsMusic;
        var media = _media.Current;
        var hasTrack = media is not null && media.HasTrack && media.IsPlaying;

        if (hasTrack)
        {
            sb.Append($"- На устройстве играет музыка: {media!.Display}");
            if (media.App.Length > 0) sb.Append($" (источник: {media.App})");
            sb.AppendLine(".");
        }

        if (playing)
        {
            var profile = _music.Profile;
            if (!hasTrack)
                sb.AppendLine("- На устройстве играет музыка.");

            if (profile.HasBeat)
                sb.AppendLine($"- Характер музыки: {profile.Character}, темп около {profile.Bpm:0} BPM ({profile.TempoLabel}), энергия {profile.Energy * 100:0}%, бас {profile.BassRatio * 100:0}%.");
            else if (profile.Energy > 0.03)
                sb.AppendLine($"- Характер музыки: {profile.Character}; чёткий ритм пока не уловлен, энергия {profile.Energy * 100:0}%, бас {profile.BassRatio * 100:0}%.");

            if (hasTrack)
                sb.AppendLine("- Ты слышишь этот трек, отплясываешь под него свой «пьяный танец» и можешь назвать его, если спросят (не выдумывай другие названия).");
            else
                sb.AppendLine("- Название трека Windows не показывает: не выдумывай его; если спросят - честно скажи, что слышишь музыку, но названия не видно. Ты реагируешь на её темп и настроение.");
        }
        else
        {
            sb.AppendLine("- Музыка на устройстве сейчас не играет.");
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Когда реплик накопилось много, старые уходят в краткую выжимку через ту же
    /// модель, а из базы удаляются: память не растёт бесконечно.
    /// </summary>
    private async Task SummarizeMemoryAsync()
    {
        if (!_settings.MemoryEnabled || !_memory.IsAvailable || _summarizing) return;

        var (ids, dialog) = _memory.TakeOldMessagesForSummary(16, 24);
        if (ids.Count < 8) return;

        _summarizing = true;

        try
        {
            var existing = _memory.GetSummary();

            var prompt = new StringBuilder();
            prompt.AppendLine("Ты ведёшь краткую долговременную память о разговорах компаньона с пользователем.");
            prompt.AppendLine("Обнови выжимку: 3-6 коротких предложений по-русски. Сохрани устойчивые факты о пользователе (имя, привычки, вкусы, важные события, над чем работает), но не пересказывай каждую реплику.");
            prompt.AppendLine("Пиши только обновлённую выжимку, без вступлений и markdown.");
            if (!string.IsNullOrWhiteSpace(existing))
                prompt.AppendLine("Уже записано: " + Shorten(existing.Trim(), 800));
            prompt.AppendLine("Новый фрагмент диалога:");
            prompt.AppendLine(dialog);

            var summary = await _llm.ChatAsync(new[]
            {
                new ChatMessage("system", "Ты аккуратный архивариус разговоров. Отвечаешь только текстом выжимки."),
                new ChatMessage("user", prompt.ToString())
            }, 0.2, 320);

            if (IsLlmFailure(summary)) return;

            summary = summary.Trim();
            if (summary.Length == 0) return;
            if (summary.Length > 900) summary = summary[..900].TrimEnd() + "…";

            _memory.SetSummary(summary);
            _memory.DeleteMessages(ids);
            StateLog($"выжимка обновлена ({ids.Count} реплик): {Shorten(summary, 160)}");
        }
        catch (Exception ex)
        {
            StateLog($"выжимка не удалась: {ex.Message}");
        }
        finally
        {
            _summarizing = false;
        }
    }

    private static bool IsLlmFailure(string text) =>
        string.IsNullOrWhiteSpace(text) ||
        text.StartsWith("[", StringComparison.Ordinal) ||
        text.StartsWith("Модель не ответила", StringComparison.Ordinal) ||
        text.StartsWith("Нет связи с моделью", StringComparison.Ordinal);

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    /// <summary>Возврат в простой после ответа - с паузой, чтобы поза «говорит» успела прожить.</summary>
    private async Task ReturnToIdleAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(6));

        if (_busy || _listening) return;
        if (_dragging && _animator.CurrentClip.Equals("drag", StringComparison.OrdinalIgnoreCase)) return;

        ReturnToRest();
    }

    // ---------- музыка и танец ----------

    /// <summary>Играет ли сейчас музыка (по мнению слушателя устройства вывода).</summary>
    private bool WantsDance => _settings.DanceToMusic && _music.IsMusic;

    private void OnMusicChanged(bool playing)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_settings.DanceToMusic) return;

            if (playing)
            {
                _lastVibeCategory = "";
                _lastLoggedBpm = 0;
                _vibeMoodApplied = false;
                _musicStartedUtc = DateTime.UtcNow;
                _danceBag.Clear();
                _media.Refresh();

                if (_settings.MoodEnabled)
                {
                    _mood.OnMusicStarted();
                    _mood.Save(_memory);
                    StateLog("музыка заиграла: " + _mood.ShortState());
                }

                StartDancing();

                var current = _media.Current;
                if (current is { HasTrack: true, IsPlaying: true }) TryReactToTrack(current);
            }
            else
            {
                StopDancing();
            }
        });
    }

    private void StartDancing()
    {
        // если она сейчас говорит, пишет вопрос, её тащат или она ждёт извинений - не до танцев
        if (_busy || _listening || _dragging || _system32.IsActive) return;
        if (IsDanceClip(_animator.CurrentClip)) return;

        StopWalking(returnHome: true, restorePose: false);
        _dancing = true;
        var current = _media.Current;
        MusicLog("танцую" + (current is { HasTrack: true, IsPlaying: true } ? $" под {current.Display}" : ""));
        StartDancePhase();
    }

    private void StopDancing()
    {
        _dancing = false;
        _danceTimer.Stop();
        _lastVibeCategory = "";

        if (!IsDanceClip(_animator.CurrentClip)) return;
        if (_busy || _listening || _dragging) return;

        _currentDancePhase = null;
        _animator.Play(_system32.IsCountdownActive ? "idle_grumpy" : "idle");
        MusicLog("музыка стихла - отдыхаю");
    }

    private static bool IsDanceClip(string clip) =>
        clip.StartsWith("dance", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ставит очередную позу танца: быстрый трек - активные позы и смена по тактам,
    /// спокойный - плавнее и длиннее. Одна и та же поза не повторяется подряд,
    /// а внутри интервала (6-10 с) её клип крутится своим циклом.
    /// </summary>
    private void StartDancePhase()
    {
        var profile = _music.Profile;

        var phase = MusicDance.Pick(_danceBag, _currentDancePhase, profile, _random);
        _currentDancePhase = phase;
        _animator.Play(phase);

        var seconds = MusicDance.PhaseSeconds(profile, _random);

        _danceTimer.Stop();
        _danceTimer.Interval = TimeSpan.FromSeconds(seconds);
        _danceTimer.Start();

        var detail = profile.HasBeat
            ? $" (~{profile.Bpm:0} BPM, {profile.TempoLabel}, {(profile.IsFast ? "активнее" : profile.IsSlow ? "плавнее" : "ровно")})"
            : profile.Energy > 0.03 ? $" ({profile.Character})" : "";
        MusicLog($"поза {phase}, {seconds:0.0} с{detail}");
    }

    /// <summary>Раз в 2 секунды оценивает характер музыки: темп, энергию, бас.</summary>
    private void OnMusicProfileTick(object? sender, EventArgs e)
    {
        if (!_music.IsMusic) return;

        var mediaNow = _media.Current;
        if (mediaNow is { HasTrack: true, IsPlaying: true }) TryReactToTrack(mediaNow);

        var profile = _music.Profile;
        if (profile.Energy < 0.02 && !profile.HasBeat) return;

        var category = profile.IsFast ? "fast" : profile.IsSlow ? "slow" : "mid";
        var firstInfo = _lastVibeCategory.Length == 0;
        var categoryChanged = category != _lastVibeCategory;
        var bpmLearned = profile.HasBeat && Math.Abs(profile.Bpm - _lastLoggedBpm) >= 12;

        if (firstInfo || categoryChanged || bpmLearned)
        {
            _lastVibeCategory = category;
            if (profile.HasBeat) _lastLoggedBpm = profile.Bpm;

            MusicLog($"характер: {profile.Describe()}");

            if (firstInfo || categoryChanged)
                _danceBag.Clear(); // следующий выбор позы - уже под новый характер

            if (_settings.MoodEnabled && (firstInfo || categoryChanged))
                StateLog("музыка: " + profile.Describe() + " | " + _mood.ShortState());
        }

        // настроение подстраивается один раз на трек: когда пойман ритм или прошло 12 с
        if (!_vibeMoodApplied && (profile.HasBeat || (DateTime.UtcNow - _musicStartedUtc).TotalSeconds >= 12))
        {
            _vibeMoodApplied = true;

            if (_settings.MoodEnabled)
            {
                _mood.OnMusicVibe(profile);
                _mood.Save(_memory);
            }
        }
    }

    // ---------- что играет (медиа-центр Windows) ----------

    private void OnMediaTrackChanged(MediaInfo? info)
    {
        Dispatcher.BeginInvoke(() => HandleMediaChanged(info));
    }

    private void HandleMediaChanged(MediaInfo? info)
    {
        var stateKey = info is null ? "" : info.TrackKey + "|" + (info.IsPlaying ? "1" : "0");
        if (stateKey == _lastMediaStateKey) return;
        _lastMediaStateKey = stateKey;

        if (info is null || !info.HasTrack) return;

        if (!info.IsPlaying)
        {
            if (info.TrackKey == _lastTrackKey)
                MusicLog($"пауза: {info.Display}");
            return;
        }

        var newTrack = info.TrackKey != _lastTrackKey;
        _lastTrackKey = info.TrackKey;

        if (newTrack)
        {
            MusicLog($"трек: {info.Display}{(info.App.Length > 0 ? $" ({info.App})" : "")}");

            if (_settings.DanceToMusic)
            {
                // новый трек в доверенном плеере - темп и характер считаем заново;
                // браузерные ролики не сбрасывают анализ: звук идёт непрерывно, окно 10 с само обновится
                if (info.IsTrustedMusicApp) _music.ResetAnalysis();
                _lastVibeCategory = "";
                _lastLoggedBpm = 0;
                _vibeMoodApplied = false;
                _musicStartedUtc = DateTime.UtcNow;
                _danceBag.Clear();
            }

            if (_settings.MoodEnabled)
            {
                _mood.OnMusicTrackChanged();
                _mood.Save(_memory);
            }
        }

        TryReactToTrack(info);
    }

    /// <summary>Короткая живая реакция на новый трек - облачком, пока она танцует.</summary>
    private void TryReactToTrack(MediaInfo info)
    {
        if (!_music.IsMusic || !info.IsPlaying || !info.HasTrack) return;
        if (_busy || _listening || _dragging) return;
        if (info.TrackKey == _lastReactedTrackKey) return;

        _lastReactedTrackKey = info.TrackKey;
        ShowBubble(TrackBubble(info));
    }

    private string TrackBubble(MediaInfo info)
    {
        var variants = new[]
        {
            $"О~ {info.Display}. Ты знаешь, чем порадовать демона, милый~",
            $"{info.Display}? Хм… пусть будет. Под это я даже станцую, милый.",
            $"Слышу {info.Display}. Наливай… то есть делай погромче, милый!",
            $"{info.Display}. Так и быть, потанцую под твой вкус, милый~",
            $"Мм~ {info.Display}. Неплохой выбор, почти как хороший шот."
        };
        return variants[_random.Next(variants.Length)];
    }

    private void OnDancePhaseTick(object? sender, EventArgs e)
    {
        // пока её позвали, она говорит или её тащат - позу не меняем
        if (!_dancing || _busy || _listening || _dragging || !WantsDance)
        {
            _danceTimer.Stop();
            return;
        }

        if (!IsDanceClip(_animator.CurrentClip)) return;

        StartDancePhase();
    }

    /// <summary>Поза для простоя: танец, если играет музыка, иначе обычная.</summary>
    private void PlayRest()
    {
        // пока открыт таймер System32, она стоит в злой позе и не танцует
        if (_system32.IsCountdownActive)
        {
            _dancing = false;
            _danceTimer.Stop();
            _currentDancePhase = null;
            _animator.Play("idle_grumpy");
            return;
        }

        if (_walking) return; // прогулка сама вернёт её в обычную позу, когда закончит

        var dance = WantsDance;
        _dancing = dance;

        if (dance)
        {
            if (IsDanceClip(_animator.CurrentClip) && _danceTimer.IsEnabled) return;

            _currentDancePhase = null;
            StartDancePhase();
            return;
        }

        _danceTimer.Stop();
        _currentDancePhase = null;

        // любую idle-позу (idle_smile, idle_calm, …) оставляем как есть, чтобы она не менялась на глазах
        if (!_animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase))
            _animator.Play("idle");
    }

    private void ReturnToRest()
    {
        if (_busy || _listening || _dragging || _walking) return;

        if (_system32.IsCountdownActive)
        {
            _dancing = false;
            _danceTimer.Stop();
            _currentDancePhase = null;
            _animator.Play("idle_grumpy");
            return;
        }

        var dance = WantsDance;

        if (dance)
        {
            if (IsDanceClip(_animator.CurrentClip) && _danceTimer.IsEnabled)
            {
                _dancing = true;
                return;
            }

            PlayRest();
            return;
        }

        _danceTimer.Stop();

        if (_animator.CurrentClip.StartsWith("idle", StringComparison.OrdinalIgnoreCase))
        {
            _dancing = false;
            return;
        }

        PlayRest();
    }

    /// <summary>Включает или выключает прослушивание звука устройства по настройке.</summary>
    private void UpdateMusicListener()
    {
        if (!_settings.DanceToMusic)
        {
            _music.Stop();
            _dancing = false;
            _danceTimer.Stop();
            _currentDancePhase = null;

            if (IsDanceClip(_animator.CurrentClip))
                _animator.Play("idle");

            return;
        }

        if (!_music.Start())
        {
            MusicLog($"звук устройства не поймался: {_music.Error}");
            return;
        }

        MusicLog("слушаю, что играет на устройстве");
    }

    /// <summary>Короткий журнал танцев рядом с exe: видно, когда и почему она пустилась в пляс.</summary>
    private static void MusicLog(string message)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "music.log");
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 200_000) File.Delete(path);

            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // журнал не должен ломать прослушивание
        }
    }

    /// <summary>Короткий журнал настроения и контекста рядом с exe - видно, что она чувствует и замечает.</summary>
    private static void StateLog(string message)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "state.log");
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 200_000) File.Delete(path);

            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // журнал не должен ломать приложение
        }
    }

    private void TrimHistory()
    {
        const int limit = 20;
        if (_history.Count > limit)
            _history.RemoveRange(0, _history.Count - limit);
    }

    // ---------- шашки в браузере: голосовые команды, наблюдатель партии, «робот» с мышкой ----------

    private static string CheckersColorRu(CheckersColor color) => color == CheckersColor.White ? "белых" : "чёрных";

    private CheckersServer EnsureCheckersServer()
    {
        if (_checkers is not null) return _checkers;

        _checkersCts = new CancellationTokenSource();
        var server = new CheckersServer
        {
            Log = message =>
            {
                try
                {
                    _ = Dispatcher.InvokeAsync(() => StateLog(message));
                }
                catch
                {
                    // окно уже закрывается
                }
            }
        };

        _checkers = server;
        SyncCheckersWatcher(server.GetView());
        StateLog($"шашки: локальный сервер {server.BaseUrl} (только 127.0.0.1)");
        return server;
    }

    private bool LaunchCheckersBrowser(CheckersServer server)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = server.PageUrl,
                UseShellExecute = true
            });
            StateLog("шашки: открываю страницу в браузере по умолчанию");
            return true;
        }
        catch (Exception ex)
        {
            StateLog($"шашки: браузер не открылся: {ex.Message}");
            return false;
        }
    }

    private void ResetCheckersRobotSchedule()
    {
        _checkersHerTurnSinceUtc = DateTime.MinValue;
        _checkersNextRobotTryUtc = DateTime.MinValue;
        _checkersRobotFailures = 0;
        _checkersLastFailureNoticeUtc = DateTime.MinValue;
    }

    /// <summary>Запомнить текущее состояние партии как уже озвученное, чтобы наблюдатель не повторял его.</summary>
    private void SyncCheckersWatcher(CheckersView view)
    {
        _checkersSeenGame = view.GameNumber;
        _checkersSeenVersion = view.Version;
        _checkersSeenPly = view.Ply;
        _checkersSeenStatus = (int)view.Status;
        ResetCheckersRobotSchedule();
    }

    /// <summary>
    /// Голосовые/текстовые команды шашек: объявление сторон («я за белых, ты за чёрных»)
    /// и просьба сыграть («давай сыграем в шашки»). Возвращает true, если реплика её.
    /// </summary>
    private bool TryHandleCheckersCommand(string userText, out string reply)
    {
        reply = "";

        try
        {
            if (CheckersCommands.TryParseSides(userText, out var sides))
            {
                if (sides.Conflict)
                {
                    reply = CheckersCommands.ConflictReply;
                    StateLog($"шашки: конфликт сторон в «{Shorten(userText, 100)}» - не меняю партию");
                    return true;
                }

                if (sides.Human is not { } human || sides.Her is not { } her) return false;

                var server = EnsureCheckersServer();
                var window = CheckersInput.FindWindowByTitle(CheckersRobot.WindowTitlePart);
                var needLaunch = window == IntPtr.Zero || !server.HasPage;
                var launched = false;
                if (needLaunch)
                    launched = LaunchCheckersBrowser(server);
                else
                    CheckersInput.BringToFront(window);

                var assigned = server.AssignHumanColor(human);
                var view = server.GetView();
                SyncCheckersWatcher(view);

                if (!assigned)
                {
                    var currentWindow = CheckersInput.FindWindowByTitle(CheckersRobot.WindowTitlePart);
                    if (currentWindow != IntPtr.Zero) CheckersInput.BringToFront(currentWindow);
                    reply = CheckersCommands.SidesAlreadyReply(view.HumanColor ?? human, view.HerColor ?? her);
                    StateLog($"шашки: стороны уже заданы (милый за {CheckersColorRu(view.HumanColor ?? human)}, Фам за {CheckersColorRu(view.HerColor ?? her)}), партия №{view.GameNumber} идёт");
                }
                else if (needLaunch && !launched)
                {
                    reply = CheckersCommands.SidesStoredNoBrowserReply(human, her);
                    StateLog($"шашки: стороны запомнены (милый за {CheckersColorRu(human)}, Фам за {CheckersColorRu(her)}), но браузер не открылся");
                }
                else
                {
                    reply = CheckersCommands.SidesConfirmedReply(human, her, opened: needLaunch);
                    StateLog($"шашки: новая партия №{view.GameNumber} - милый за {CheckersColorRu(human)}, Фам за {CheckersColorRu(her)}, ход {(view.Turn == human ? "милого" : "Фам")}");
                }

                return true;
            }

            if (CheckersCommands.IsStartRequest(userText))
            {
                var server = EnsureCheckersServer();
                var window = CheckersInput.FindWindowByTitle(CheckersRobot.WindowTitlePart);
                var needLaunch = window == IntPtr.Zero || !server.HasPage;
                var launched = false;
                if (needLaunch)
                    launched = LaunchCheckersBrowser(server);
                else
                    CheckersInput.BringToFront(window);

                if (needLaunch && !launched)
                {
                    reply = CheckersCommands.BrowserOpenFailedReply;
                    StateLog("шашки: старт не удался - браузер не открылся");
                    return true;
                }

                var view = server.GetView();
                if (!view.SidesSet)
                {
                    reply = needLaunch ? CheckersCommands.StartReply : CheckersCommands.WaitingSidesReply;
                    StateLog("шашки: страница открыта, жду объявления сторон");
                }
                else if (view.Ongoing)
                {
                    reply = view.Turn == view.HumanColor
                        ? CheckersCommands.AlreadyOpenHumanTurnReply
                        : CheckersCommands.AlreadyOpenHerTurnReply;
                    StateLog($"шашки: партия №{view.GameNumber} уже идёт (милый за {CheckersColorRu(view.HumanColor!.Value)}, Фам за {CheckersColorRu(view.HerColor!.Value)})");
                }
                else
                {
                    server.Reset();
                    view = server.GetView();
                    reply = CheckersCommands.NewGameReply(view.HumanColor!.Value, view.HerColor!.Value);
                    StateLog($"шашки: новая партия №{view.GameNumber} после команды сыграть ещё");
                }

                SyncCheckersWatcher(view);
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            StateLog($"шашки: ошибка команды: {ex.Message}");
            reply = $"Не получилось с шашками, милый: {ex.Message}";
            return true;
        }
    }

    /// <summary>Наблюдает за партией: озвучивает ходы и итог, а в её очередь запускает «робота» с мышкой.</summary>
    private void OnCheckersTick()
    {
        if (_checkers is null || _checkersClosing) return;

        CheckersView view;
        try
        {
            view = _checkers.GetView();
        }
        catch
        {
            return;
        }

        if (_checkersSeenGame != view.GameNumber)
        {
            var first = _checkersSeenGame == -1;
            SyncCheckersWatcher(view);

            if (!first)
            {
                StateLog($"шашки: новая партия №{view.GameNumber}" +
                         (view.SidesSet ? $" - милый за {CheckersColorRu(view.HumanColor!.Value)}, Фам за {CheckersColorRu(view.HerColor!.Value)}" : ", стороны ещё не объявлены"));
                if (view.Ongoing && view.SidesSet && !_busy && !_listening)
                {
                    ShowBubble(CheckersCommands.NewGameReply(view.HumanColor!.Value, view.HerColor!.Value));
                    _animator.Play("approve");
                    _barks.Play("click");
                }
            }
        }
        else
        {
            if ((int)view.Status != _checkersSeenStatus)
            {
                var previous = _checkersSeenStatus;
                _checkersSeenStatus = (int)view.Status;
                if (previous == (int)CheckersStatus.Playing)
                    AnnounceCheckersResult(view);
            }

            if (view.Ply > _checkersSeenPly)
            {
                _checkersSeenPly = view.Ply;
                _checkersSeenVersion = view.Version;
                ResetCheckersRobotSchedule();

                // сходил милый - «Мой ход» и раздумье запустит блок ниже, когда начнётся её очередь;
                // сходила она (сама или роботом) - очередь милого
                if (view.Ongoing && !_busy && !_listening &&
                    view.Turn != view.HerColor && view.LastMoveText.Length > 0)
                {
                    ShowBubble($"Мой ход: {view.LastMoveText}. Твой ход, милый~");
                    _animator.Play("approve");
                    _barks.Play("click");
                }
            }

            _checkersSeenVersion = view.Version;
        }

        var now = DateTime.UtcNow;
        var herTurn = view.Ongoing && view.SidesSet && view.Turn == view.HerColor;

        if (!herTurn)
        {
            // не её очередь или партия не идёт - сбрасываем ожидание и попытки робота
            _checkersHerTurnSinceUtc = DateTime.MinValue;
            _checkersNextRobotTryUtc = DateTime.MinValue;
            _checkersRobotFailures = 0;
            return;
        }

        // пока она занята разговором или сам робот ещё думает - просто ждём
        if (_checkersBusy || _busy || _listening) return;

        if (_checkersHerTurnSinceUtc == DateTime.MinValue)
        {
            _checkersHerTurnSinceUtc = now;

            // если партия только началась, реплика о сторонах уже всё сказала - не перебиваем её
            if (view.LastMoveText.Length > 0)
            {
                ShowBubble("Мой ход, милый~");
                _animator.Play("think");
                _barks.Play("click");
            }

            StateLog($"шашки: её ход (Фам за {CheckersColorRu(view.HerColor!.Value)}, ход №{view.Ply / 2 + 1})");
        }

        if (_checkersRobotFailures < 3 &&
            now >= _checkersNextRobotTryUtc &&
            now - _checkersHerTurnSinceUtc >= TimeSpan.FromMilliseconds(600))
        {
            _ = RunCheckersRobotTurnAsync(view);
        }
    }

    private void AnnounceCheckersResult(CheckersView view)
    {
        switch (view.Status)
        {
            case CheckersStatus.HumanWon:
                ShowBubble(CheckersCommands.HumanWinBubble);
                _animator.Play("victory");
                _barks.Play("answer");
                StateLog($"шашки: партия №{view.GameNumber} окончена - победил милый");
                break;

            case CheckersStatus.HerWon:
                ShowBubble(CheckersCommands.HerWinBubble);
                _animator.Play("victory");
                _barks.Play("answer");
                StateLog($"шашки: партия №{view.GameNumber} окончена - победила Фам");
                break;

            case CheckersStatus.Draw:
                ShowBubble(CheckersCommands.DrawBubble);
                _animator.Play("approve");
                _barks.Play("click");
                StateLog($"шашки: партия №{view.GameNumber} окончена - ничья");
                break;
        }
    }

    private async Task RunCheckersRobotTurnAsync(CheckersView scheduled)
    {
        var server = _checkers;
        if (server is null || _checkersBusy || _checkersClosing) return;

        _checkersBusy = true;
        var ct = _checkersCts?.Token ?? CancellationToken.None;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var robot = new CheckersRobot(server, _handle, message =>
            {
                try
                {
                    _ = Dispatcher.InvokeAsync(() => StateLog(message));
                }
                catch
                {
                    // окно уже закрывается
                }
            });

            var result = await Task.Run(() => robot.PlayTurn(ct), ct);
            sw.Stop();

            if (_checkersClosing) return;

            switch (result.Outcome)
            {
                case CheckersTurnOutcome.Moved:
                    _checkersRobotFailures = 0;
                    _checkersHerTurnSinceUtc = DateTime.MinValue;
                    _checkersNextRobotTryUtc = DateTime.MinValue;
                    StateLog($"шашки: {result.Detail} (за {sw.Elapsed.TotalSeconds:0.0} с)");
                    break;

                case CheckersTurnOutcome.GameChanged:
                    _checkersNextRobotTryUtc = DateTime.UtcNow.AddMilliseconds(250);
                    StateLog($"шашки: ход отложен - {result.Detail}");
                    break;

                case CheckersTurnOutcome.Cancelled:
                    break;

                default:
                    RegisterCheckersRobotFailure(result);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // приложение закрывается
        }
        catch (Exception ex)
        {
            RegisterCheckersRobotFailure(new CheckersTurnResult(CheckersTurnOutcome.Error, _checkers?.GetView(), "", ex.Message));
        }
        finally
        {
            _checkersBusy = false;
        }
    }

    private void RegisterCheckersRobotFailure(CheckersTurnResult result)
    {
        _checkersRobotFailures++;
        _checkersNextRobotTryUtc = DateTime.UtcNow.AddMilliseconds(Math.Min(4500, 1300 * _checkersRobotFailures));
        StateLog($"шашки: ход мышкой не удался ({result.Outcome}, попытка {_checkersRobotFailures}): {result.Detail}");

        if (DateTime.UtcNow - _checkersLastFailureNoticeUtc < TimeSpan.FromSeconds(12)) return;
        _checkersLastFailureNoticeUtc = DateTime.UtcNow;

        ShowBubble(result.Outcome == CheckersTurnOutcome.NoWindow
            ? CheckersCommands.NoWindowBubble
            : CheckersCommands.MoveErrorBubble);
        _animator.Play("puke");
        _barks.Play("error");
    }

    private void ShowBubble(string text)
    {
        BubbleText.Text = text;
        Bubble.Visibility = Visibility.Visible;

        _bubbleTimer.Stop();
        _bubbleTimer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_handle != IntPtr.Zero)
            UnregisterHotKey(_handle, HotkeyId);

        // бутафорское окно таймера и окно настроек не должны оставаться висеть после выхода
        CloseSystem32TimerWindow();
        CloseSettingsWindow();

        _checkersClosing = true;
        _checkersTimer.Stop();
        try { _checkersCts?.Cancel(); } catch { /* уже отменено */ }
        _checkers?.Dispose();
        _checkersCts?.Dispose();
        _computer.Dispose();

        StopWalking(returnHome: true, restorePose: false);
        PersistPosition();
        _danceTimer.Stop();
        _walkTimer.Stop();
        _chatterTimer.Stop();
        _proactiveTimer.Stop();
        _moodTimer.Stop();
        _contextTimer.Stop();
        _musicProfileTimer.Stop();
        _music.MusicChanged -= OnMusicChanged;
        _media.TrackChanged -= OnMediaTrackChanged;
        _media.Dispose();
        _animator.Stop();
        _mic.Dispose();
        _wake.Dispose();
        _music.Dispose();
        _speech.Dispose();

        try
        {
            _mood.Update(DateTime.Now, _music.IsMusic);
            _mood.Save(_memory);
        }
        catch
        {
            // состояние не должно мешать закрытию
        }

        _context.Dispose();
        _memory.Dispose();
        base.OnClosed(e);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
