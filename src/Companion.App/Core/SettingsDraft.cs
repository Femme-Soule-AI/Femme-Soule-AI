using System.IO;

namespace Companion.Core;

/// <summary>Раздел окна настроек: id, группа, заголовок и подпись под заголовком.</summary>
public sealed record SettingsSectionInfo(string Id, string GroupId, string Title, string Subtitle);

/// <summary>Группа разделов в левом меню (как группы CapriCore: Фам, Поведение, Голос, Система).</summary>
public sealed record SettingsGroupInfo(string Id, string Label, IReadOnlyList<SettingsSectionInfo> Sections);

/// <summary>Строка поиска по настройкам: id строки в окне, раздел, название и ключевые слова.</summary>
public sealed record SettingsSearchEntry(string Id, string SectionId, string Title, string Description, string Keywords);

/// <summary>Короткая сводка для раздела «Обзор»: что сейчас происходит у Фам.</summary>
public sealed record SettingsOverviewInfo(string Model, string Mood, string Memory, string Guard, string Microphone, string Vision);

/// <summary>
/// Каталог разделов и настроек для окна настроек Фам. Чистые данные и поиск без WPF -
/// окно строит по ним навигацию, а тесты проверяют полноту и поиск.
/// </summary>
public static class SettingsCatalog
{
    public static readonly SettingsSectionInfo Overview = new(
        "overview", "fam", "Обзор",
        "Кто ты, милый, и как поживает Фам прямо сейчас.");

    public static readonly SettingsSectionInfo Character = new(
        "character", "fam", "Характер и речь",
        "Системный промпт, тон и длина ответов. Всё это уходит в модель при каждом разговоре.");

    public static readonly SettingsSectionInfo Appearance = new(
        "appearance", "fam", "Внешность",
        "Размер Фам на рабочем столе и то, что всегда включено.");

    public static readonly SettingsSectionInfo Communication = new(
        "communication", "behavior", "Общение",
        "Когда Фам говорит сама, танцует и начинает разговор.");

    public static readonly SettingsSectionInfo Memory = new(
        "memory", "behavior", "Память и контекст",
        "Что Фам помнит между запусками и что замечает вокруг.");

    public static readonly SettingsSectionInfo Screen = new(
        "screen", "behavior", "Экран и интернет",
        "Взгляд на экран по просьбе и поиск фактов в сети.");

    public static readonly SettingsSectionInfo Microphone = new(
        "mic", "voice", "Слух и микрофон",
        "Как Фам слышит своё имя и твой голос.");

    public static readonly SettingsSectionInfo VoiceLaunch = new(
        "launch", "voice", "Голосовой запуск",
        "Фразы, по которым Фам открывает твои файлы и программы.");

    public static readonly SettingsSectionInfo Model = new(
        "model", "system", "Модель и сервер",
        "Локальная Ollama или облачный OpenAI-совместимый API - Фам подстроится.");

    public static readonly SettingsSectionInfo System = new(
        "system", "system", "Запуск и система",
        "Автозапуск, окно Фам и служебная информация.");

    /// <summary>Порядок разделов в окне и нумерация «РАЗДЕЛ 01…».</summary>
    public static readonly IReadOnlyList<SettingsSectionInfo> Sections = new[]
    {
        Overview, Character, Appearance, Communication, Memory, Screen, Microphone, VoiceLaunch, Model, System
    };

    public static readonly IReadOnlyList<SettingsGroupInfo> Groups = new[]
    {
        new SettingsGroupInfo("fam", "ФАМ", new[] { Overview, Character, Appearance }),
        new SettingsGroupInfo("behavior", "ПОВЕДЕНИЕ", new[] { Communication, Memory, Screen }),
        new SettingsGroupInfo("voice", "ГОЛОС", new[] { Microphone, VoiceLaunch }),
        new SettingsGroupInfo("system", "СИСТЕМА", new[] { Model, System })
    };

    public static readonly IReadOnlyList<SettingsSearchEntry> SearchEntries = new[]
    {
        new SettingsSearchEntry("prompt", "character", "Системный промпт",
            "Характер, манера речи и правила Фам", "характер промпт system prompt персонаж текст речь сброс заводской"),
        new SettingsSearchEntry("temperature", "character", "Температура",
            "Смелость и разнообразие ответов", "температура temperature креативность тон генерация"),
        new SettingsSearchEntry("max-tokens", "character", "Лимит токенов",
            "Максимальная длина ответа модели", "токены max tokens длина ответа лимит"),

        new SettingsSearchEntry("provider", "model", "Провайдер",
            "Локальная Ollama или облачный API", "провайдер provider локально облако ollama api openai модель"),
        new SettingsSearchEntry("base-url", "model", "Адрес сервера",
            "Base URL для чата с моделью", "адрес сервер url base подключение endpoint"),
        new SettingsSearchEntry("api-key", "model", "API-ключ",
            "Ключ доступа к облачному провайдеру", "ключ api key токен авторизация облако пароль"),
        new SettingsSearchEntry("model", "model", "Модель для разговора",
            "Имя языковой модели", "модель model llm qwen chat разговор ollama выбор список требования железо видеопамять описание назначение"),
        new SettingsSearchEntry("ollama-url", "model", "Адрес Ollama",
            "Локальный сервер для зрячей модели", "ollama адрес url локально сервер зрение модель"),
        new SettingsSearchEntry("ollama-path", "model", "Путь к ollama.exe",
            "Автозапуск локальной Ollama", "ollama путь exe автозапуск сервер файл модель"),

        new SettingsSearchEntry("sprite-scale", "appearance", "Масштаб Фам",
            "Размер персонажа на рабочем столе", "масштаб размер sprite scale внешность персонаж увеличить уменьшить"),

        new SettingsSearchEntry("idle-chatter", "communication", "Болтать о простом",
            "Короткие реплики в простое", "болтовня болтать idle chatter фразы простой инициатива"),
        new SettingsSearchEntry("proactive", "communication", "Сама заводит разговор",
            "Вопросы и реплики по своей инициативе", "инициатива проактивность разговор вопросы сама"),
        new SettingsSearchEntry("dance", "communication", "Танцевать под музыку",
            "Танец, когда играет музыка", "танец танцевать музыка dance пляс"),

        new SettingsSearchEntry("memory-enabled", "memory", "Помнить обо мне",
            "Факты и история разговоров", "память помнить факты история разговоры memory"),
        new SettingsSearchEntry("memory-db", "memory", "Файл памяти",
            "Путь к базе SQLite", "база данных файл памяти sqlite memory.db путь"),
        new SettingsSearchEntry("forget-all", "memory", "Забыть всё",
            "Стереть факты и историю разговоров", "забыть стереть очистить память историю сброс"),
        new SettingsSearchEntry("mood", "memory", "Настроение",
            "Тон ответов, позы и частота болтовни", "настроение энергия скука эмоции mood"),
        new SettingsSearchEntry("context", "memory", "Видеть контекст",
            "Активное окно, время, простой и музыка", "контекст окно время простой музыка обстановка"),

        new SettingsSearchEntry("screen-vision", "screen", "Видеть экран",
            "Скриншоты по просьбе для подсказки", "экран скриншот зрение смотреть screen vision подсказка"),
        new SettingsSearchEntry("vision-model", "screen", "Зрячая модель",
            "Модель Ollama для разбора скриншотов", "зрячая модель vision скриншот qwen3-vl ollama выбор список требования железо видеопамять описание назначение"),
        new SettingsSearchEntry("web-search", "screen", "Искать в интернете",
            "DuckDuckGo и Википедия для фактов", "интернет поиск web duckduckgo википедия факты новости"),

        new SettingsSearchEntry("microphone", "mic", "Микрофон",
            "Устройство ввода для голоса", "микрофон устройство ввода звук audio input запись"),
        new SettingsSearchEntry("mic-test", "mic", "Проверить микрофон",
            "Трёхсекундная проверка сигнала", "проверка микрофона тест сигнал уровень"),
        new SettingsSearchEntry("wake-word", "mic", "Слушать «фам»",
            "Фоновое прослушивание имени", "слушать фам wake word слово активация голос"),
        new SettingsSearchEntry("speech-model", "mic", "Модель Whisper",
            "Файл распознавания речи", "whisper модель речь распознавание speech bin"),

        new SettingsSearchEntry("voice-launch", "launch", "Голосовой запуск",
            "Фразы и пути к файлам и программам", "голосовой запуск открыть файл программу фраза путь реестр команд игра exe ярлык документ"),
        new SettingsSearchEntry("voice-launch-add", "launch", "Добавить команду",
            "Новая фраза и путь к файлу", "добавить команду фраза путь файл программа обзор голосовой запуск"),

        new SettingsSearchEntry("autostart", "system", "Запускать с Windows",
            "Автозагрузка при входе в систему", "автозапуск windows автозагрузка старт"),
        new SettingsSearchEntry("reset-position", "system", "Вернуть Фам на место",
            "Правый нижний угол экрана", "окно позиция положение вернуть экран угол"),
        new SettingsSearchEntry("system32", "system", "Охрана System32",
            "Угроза удаления System32 и таймер на 30 секунд", "system32 охрана таймер извинение угроза обида"),
        new SettingsSearchEntry("open-json", "system", "Открыть settings.json",
            "Файл настроек в редакторе", "settings.json файл открыть редактор json конфиг")
    };

    /// <summary>Номер раздела для подписи «РАЗДЕЛ 03 // …» (с единицы).</summary>
    public static int NumberOf(string sectionId)
    {
        for (var i = 0; i < Sections.Count; i++)
            if (Sections[i].Id == sectionId) return i + 1;
        return 0;
    }

    public static SettingsSectionInfo? FindSection(string? sectionId) =>
        Sections.FirstOrDefault(s => s.Id == sectionId);

    public static SettingsGroupInfo? FindGroup(string? groupId) =>
        Groups.FirstOrDefault(g => g.Id == groupId);

    /// <summary>
    /// Поиск по настройкам: запрос режется на слова, регистр и «ё» не важны,
    /// каждое слово должно найтись в названии, описании или ключевых словах настройки.
    /// </summary>
    public static IReadOnlyList<SettingsSearchEntry> Search(string? query)
    {
        var words = (query ?? "")
            .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .Where(w => w.Length > 0)
            .Distinct()
            .ToArray();

        if (words.Length == 0) return Array.Empty<SettingsSearchEntry>();

        var results = new List<SettingsSearchEntry>();
        foreach (var entry in SearchEntries)
        {
            // ищем только по самой настройке, без названия раздела: иначе запрос «контекст»
            // вытаскивал бы всю память целиком, а не одну строку «Видеть контекст»
            var haystack = Normalize($"{entry.Title} {entry.Description} {entry.Keywords}");

            if (words.All(word => haystack.Contains(word, StringComparison.Ordinal)))
                results.Add(entry);
        }

        return results;
    }

    private static string Normalize(string value) =>
        value.Replace('ё', 'е').Replace('Ё', 'Е').ToLowerInvariant();
}

/// <summary>
/// Черновик окна настроек: правки копятся здесь и применяются к живому AppSettings только
/// по кнопке «Применить». Умеет проверять изменения, откатываться и проверять ввод.
/// </summary>
public sealed class SettingsDraft
{
    private readonly AppSettings _original;

    public SettingsDraft(AppSettings current)
    {
        _original = current.Clone();
        Values = current.Clone();
    }

    /// <summary>Значения, которые сейчас показывает окно (ещё не применены).</summary>
    public AppSettings Values { get; }

    /// <summary>Есть ли несохранённые отличия от применённых настроек.</summary>
    public bool IsDirty => !SettingsValues.Equal(_original, Values);

    /// <summary>Откатить черновик к последним применённым значениям.</summary>
    public void Discard() => Values.CopyFrom(_original);

    /// <summary>Запомнить текущий черновик как применённый (после успешного сохранения).</summary>
    public void MarkSaved() => _original.CopyFrom(Values);

    /// <summary>Приводит значения к безопасным границам и убирает лишние пробелы по краям.</summary>
    public void Normalize()
    {
        Values.Provider = string.Equals(Values.Provider?.Trim(), "cloud", StringComparison.OrdinalIgnoreCase)
            ? "cloud"
            : "local";
        Values.BaseUrl = (Values.BaseUrl ?? "").Trim();
        Values.ApiKey = (Values.ApiKey ?? "").Trim();
        Values.Model = (Values.Model ?? "").Trim();
        Values.VisionModel = (Values.VisionModel ?? "").Trim();
        Values.OllamaUrl = (Values.OllamaUrl ?? "").Trim();
        Values.OllamaPath = (Values.OllamaPath ?? "").Trim();
        Values.SpeechModel = (Values.SpeechModel ?? "").Trim();
        Values.MemoryDbPath = (Values.MemoryDbPath ?? "").Trim();
        Values.MicrophoneDevice = (Values.MicrophoneDevice ?? "").Trim();
        Values.Temperature = Math.Round(Compat.Clamp(Values.Temperature, 0, 2), 2);
        Values.MaxTokens = Compat.Clamp(Values.MaxTokens, 64, 4096);
        Values.SpriteScale = Math.Round(Compat.Clamp(Values.SpriteScale, 0.3, 2.0), 2);
        // SystemPrompt не обрезаем: авторские отступы и переносы важны, проверяем только пустоту.

        // голосовой запуск: чистим пробелы и кавычки, пустые строки выбрасываем
        var entries = Values.VoiceLaunchEntries;
        if (entries is null)
        {
            Values.VoiceLaunchEntries = new List<VoiceLaunchEntry>();
        }
        else
        {
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                var entry = entries[i];
                if (entry is null)
                {
                    entries.RemoveAt(i);
                    continue;
                }

                entry.Phrase = VoiceLauncher.CleanPhrase(entry.Phrase);
                entry.Path = VoiceLauncher.CleanPath(entry.Path);
                if (entry.Phrase.Length == 0 && entry.Path.Length == 0)
                    entries.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Проверяет черновик перед применением. При ошибке возвращает понятный текст и раздел,
    /// который нужно открыть, чтобы милый сразу увидел, что исправить.
    /// </summary>
    public bool Validate(out string error, out string sectionId)
    {
        error = "";
        sectionId = "";

        if (string.IsNullOrWhiteSpace(Values.SystemPrompt))
        {
            error = "Характер не может быть пустым: напиши, какая Фам, или нажми «Вернуть заводской».";
            sectionId = "character";
            return false;
        }

        if (!IsHttpUrl(Values.BaseUrl))
        {
            error = "Адрес сервера должен быть полной ссылкой http:// или https:// - например, http://localhost:11434/v1.";
            sectionId = "model";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Values.Model))
        {
            error = "Укажи модель для разговора - например, qwen2.5:3b-instruct.";
            sectionId = "model";
            return false;
        }

        if (!IsHttpUrl(Values.OllamaUrl))
        {
            error = "Адрес Ollama должен быть полной ссылкой http:// или https:// - например, http://127.0.0.1:11434.";
            sectionId = "model";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Values.SpeechModel))
        {
            error = "Укажи путь к модели распознавания речи (файл *.bin).";
            sectionId = "mic";
            return false;
        }

        if (Values.ScreenVision && string.IsNullOrWhiteSpace(Values.VisionModel))
        {
            error = "Для взгляда на экран нужна зрячая модель (например, qwen3-vl:8b-instruct) - или выключи «Видеть экран».";
            sectionId = "screen";
            return false;
        }

        // голосовой запуск: у каждой команды должна быть фраза, уникальная и с понятным путём
        var entries = Values.VoiceLaunchEntries ?? new List<VoiceLaunchEntry>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry is null) continue;

            var phrase = VoiceLauncher.CleanPhrase(entry.Phrase);
            if (phrase.Length == 0)
            {
                error = $"Голосовой запуск: у команды №{i + 1} не указана голосовая фраза. Впиши, что сказать, например «открой доту», или удали строку.";
                sectionId = "launch";
                return false;
            }

            var key = VoiceLauncher.PhraseKey(phrase);
            if (key.Length == 0)
            {
                error = $"Голосовой запуск: фраза «{phrase}» состоит только из обращения - добавь действие, например «открой доту».";
                sectionId = "launch";
                return false;
            }

            for (var j = 0; j < i; j++)
            {
                if (entries[j] is not null && VoiceLauncher.PhraseKey(entries[j].Phrase) == key)
                {
                    error = $"Голосовой запуск: фраза «{phrase}» указана дважды - оставь один вариант.";
                    sectionId = "launch";
                    return false;
                }
            }

            if (!VoiceLauncher.TryResolvePath(entry.Path, out var fullPath, out var pathError))
            {
                error = $"Голосовой запуск: для фразы «{phrase}» {pathError}";
                sectionId = "launch";
                return false;
            }

            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                error = $"Голосовой запуск: для фразы «{phrase}» файл не найден - {fullPath}. Проверь путь или удали строку.";
                sectionId = "launch";
                return false;
            }
        }

        return true;
    }

    public static bool IsHttpUrl(string? value) =>
        Uri.TryCreate((value ?? "").Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrWhiteSpace(uri.Host);
}

/// <summary>Сравнение пользовательских настроек (позицию окна ведёт MainWindow, её не сравниваем).</summary>
public static class SettingsValues
{
    public static bool Equal(AppSettings a, AppSettings b) =>
        a.Provider == b.Provider &&
        a.BaseUrl == b.BaseUrl &&
        a.ApiKey == b.ApiKey &&
        a.Model == b.Model &&
        Math.Abs(a.Temperature - b.Temperature) < 0.0001 &&
        a.MaxTokens == b.MaxTokens &&
        a.ScreenVision == b.ScreenVision &&
        a.VisionModel == b.VisionModel &&
        a.OllamaUrl == b.OllamaUrl &&
        a.OllamaPath == b.OllamaPath &&
        a.SystemPrompt == b.SystemPrompt &&
        Math.Abs(a.SpriteScale - b.SpriteScale) < 0.0001 &&
        a.SpeechModel == b.SpeechModel &&
        a.IdleChatter == b.IdleChatter &&
        a.ProactiveTalk == b.ProactiveTalk &&
        a.WakeWord == b.WakeWord &&
        a.MicrophoneDevice == b.MicrophoneDevice &&
        a.DanceToMusic == b.DanceToMusic &&
        a.MemoryEnabled == b.MemoryEnabled &&
        a.MoodEnabled == b.MoodEnabled &&
        a.ContextEnabled == b.ContextEnabled &&
        a.WebSearch == b.WebSearch &&
        a.MemoryDbPath == b.MemoryDbPath &&
        VoiceLaunchEqual(a.VoiceLaunchEntries, b.VoiceLaunchEntries);

    private static bool VoiceLaunchEqual(List<VoiceLaunchEntry>? a, List<VoiceLaunchEntry>? b)
    {
        var left = a ?? new List<VoiceLaunchEntry>();
        var right = b ?? new List<VoiceLaunchEntry>();
        if (left.Count != right.Count) return false;

        for (var i = 0; i < left.Count; i++)
        {
            var x = left[i];
            var y = right[i];
            if (ReferenceEquals(x, y)) continue;
            if (x is null || y is null) return false;
            if (!string.Equals(x.Phrase, y.Phrase, StringComparison.Ordinal)) return false;
            if (!string.Equals(x.Path, y.Path, StringComparison.Ordinal)) return false;
        }

        return true;
    }
}
