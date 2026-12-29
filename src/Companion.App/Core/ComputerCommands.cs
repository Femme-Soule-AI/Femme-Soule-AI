using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>Что именно попросил сделать милый на компьютере.</summary>
public enum ComputerCommandKind
{
    OpenApp,
    OpenUrl,

    /// <summary>«Включи видео на ютубе» без названия - случайный обзор алкоголя.</summary>
    RandomYoutubeVideo,
    VolumeUp,
    VolumeDown,
    SetVolume,
    Mute,
    Unmute,
    MediaPlay,
    MediaPause,
    MediaNext,
    MediaPrev,
    ShowDesktop,
    Screenshot,
    NoteAdd,
    NotesRead,
    Reminder,
    Timer,

    /// <summary>Несколько команд в одной фразе: «открой ютуб и включи музыку».</summary>
    Sequence
}

/// <summary>Кнопка управления текущим медиаплеером в медиа-центре Windows.</summary>
public enum MediaControl
{
    Play,
    Pause,
    Next,
    Previous
}

/// <summary>Чем закончилось действие на компьютере.</summary>
public enum ComputerOutcomeStatus
{
    Done,
    Already,
    Nothing,
    Failed
}

/// <summary>Результат действия: что вышло и короткая подробность (проценты громкости, ошибка).</summary>
public sealed record ComputerOutcome(ComputerOutcomeStatus Status, string Detail = "");

/// <summary>Разобранная команда компьютеру. Текст и числа - если они нужны конкретному действию.</summary>
public sealed record ComputerCommand(ComputerCommandKind Kind)
{
    /// <summary>Ключ приложения, адрес сайта, текст заметки или напоминания.</summary>
    public string Text { get; init; } = "";

    /// <summary>Абсолютная громкость в процентах (для SetVolume).</summary>
    public int Number { get; init; }

    /// <summary>Через сколько сработать таймеру или напоминанию.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Время срабатывания для «напомни в 18:30» (для «через…» - null).</summary>
    public DateTime? At { get; init; }

    /// <summary>Шаги составной команды (для Sequence); выполняются по порядку.</summary>
    public IReadOnlyList<ComputerCommand> Steps { get; init; } = Array.Empty<ComputerCommand>();
}

/// <summary>Реальное выполнение команд на компьютере (в тестах подменяется фальшивым хостом).</summary>
public interface IComputerHost
{
    Task<ComputerOutcome> OpenAppAsync(string appKey);
    Task<ComputerOutcome> OpenUrlAsync(string url);
    Task<ComputerOutcome> OpenRandomYoutubeVideoAsync(string topic);
    Task<ComputerOutcome> AdjustVolumeAsync(int deltaPercent);
    Task<ComputerOutcome> SetVolumeAsync(int percent);
    Task<ComputerOutcome> SetMutedAsync(bool muted);
    Task<ComputerOutcome> MediaAsync(MediaControl control);
    Task<ComputerOutcome> ShowDesktopAsync();
    Task<ComputerOutcome> TakeScreenshotAsync();
    Task<ComputerOutcome> AddNoteAsync(string text);
    Task<ComputerOutcome> ReadNotesAsync();
    Task<ComputerOutcome> ScheduleReminderAsync(ComputerCommand command, DateTime now);
}

/// <summary>
/// Голосовые и текстовые команды компьютеру: открыть приложение или сайт, громкость,
/// пауза и переключение трека, свернуть окна, скриншот, заметки, таймер и напоминания.
/// Понимаются сама, без языковой модели. Опасные действия (выключение ПК, закрытие
/// программ, удаление файлов) сюда намеренно не входят.
/// </summary>
public static class ComputerCommands
{
    private const RegexOptions Rx =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private const int VolumeStep = 10;

    /// <summary>Приложения, которые она умеет открывать: ключ → как назвать в ответе.</summary>
    private static readonly Dictionary<string, string> AppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad"] = "блокнот",
        ["calc"] = "калькулятор",
        ["explorer"] = "проводник",
        ["paint"] = "Paint",
        ["word"] = "Word",
        ["excel"] = "Excel",
        ["browser"] = "браузер",
        ["settings"] = "настройки",
        ["taskmgr"] = "диспетчер задач",
        ["steam"] = "Steam"
    };

    /// <summary>Как милый называет приложения (голосом или текстом) → ключ приложения.</summary>
    private static readonly Dictionary<string, string> AppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["блокнот"] = "notepad",
        ["блокнотик"] = "notepad",
        ["notepad"] = "notepad",
        ["ноутпад"] = "notepad",
        ["калькулятор"] = "calc",
        ["calculator"] = "calc",
        ["кальк"] = "calc",
        ["проводник"] = "explorer",
        ["эксплорер"] = "explorer",
        ["explorer"] = "explorer",
        ["мои файлы"] = "explorer",
        ["мой компьютер"] = "explorer",
        ["этот компьютер"] = "explorer",
        ["paint"] = "paint",
        ["паинт"] = "paint",
        ["пеинт"] = "paint",
        ["пейнт"] = "paint",
        ["графический редактор"] = "paint",
        ["word"] = "word",
        ["ворд"] = "word",
        ["microsoft word"] = "word",
        ["excel"] = "excel",
        ["эксель"] = "excel",
        ["microsoft excel"] = "excel",
        ["браузер"] = "browser",
        ["browser"] = "browser",
        ["интернет-браузер"] = "browser",
        ["яндекс браузер"] = "browser",
        ["yandex browser"] = "browser",
        ["настройки"] = "settings",
        ["параметры"] = "settings",
        ["настройки windows"] = "settings",
        ["параметры windows"] = "settings",
        ["диспетчер задач"] = "taskmgr",
        ["taskmgr"] = "taskmgr",
        ["task manager"] = "taskmgr",
        ["steam"] = "steam",
        ["стим"] = "steam",
        ["stim"] = "steam",
        ["стим-клиент"] = "steam",
        ["steam client"] = "steam"
    };

    /// <summary>Популярные сайты, которые можно назвать без домена.</summary>
    private static readonly Dictionary<string, string> SiteAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ютуб"] = "https://www.youtube.com",
        ["youtube"] = "https://www.youtube.com",
        ["youtube.com"] = "https://www.youtube.com",
        ["www.youtube.com"] = "https://www.youtube.com",
        ["вк"] = "https://vk.com",
        ["вконтакте"] = "https://vk.com",
        ["vk"] = "https://vk.com",
        ["vk.com"] = "https://vk.com",
        ["www.vk.com"] = "https://vk.com",
        ["яндекс"] = "https://ya.ru",
        ["yandex"] = "https://ya.ru",
        ["ya.ru"] = "https://ya.ru",
        ["яндекс.ру"] = "https://ya.ru",
        ["гугл"] = "https://www.google.com",
        ["google"] = "https://www.google.com",
        ["google.com"] = "https://www.google.com",
        ["www.google.com"] = "https://www.google.com",
        ["гитхаб"] = "https://github.com",
        ["github"] = "https://github.com",
        ["github.com"] = "https://github.com",
        ["www.github.com"] = "https://github.com",
        ["википедия"] = "https://ru.wikipedia.org",
        ["wikipedia"] = "https://ru.wikipedia.org",
        ["ru.wikipedia.org"] = "https://ru.wikipedia.org",
        ["wikipedia.org"] = "https://ru.wikipedia.org",
        ["одноклассники"] = "https://ok.ru",
        ["ok.ru"] = "https://ok.ru"
    };

    // ---------- заметки ----------

    private static readonly Regex NotesRead = new(
        @"^(?:(?:прочитай|покажи|зачитай|озвучь|скажи|назови)\s+(?:мне\s+)?(?:мои\s+|все\s+)?заметки" +
        @"|что\s+(?:у\s+меня\s+)?(?:есть\s+)?в\s+заметках" +
        @"|какие\s+(?:у\s+меня\s+)?(?:есть\s+)?заметки)$", Rx);

    private static readonly Regex NoteAddPattern = new(
        @"^(?:запиши|записать|добавь|сделай|оставь|сохрани)\s+(?:мне\s+)?(?:(?:новую\s+)?заметку|в\s+заметки)" +
        @"(?=$|[\s,:\u2014\u2013-])(?:\s*[:\u2014\u2013-]\s*|\s*,?\s*)(?<text>.*)$", Rx);

    private static readonly Regex NoteShortPattern = new(
        @"^заметка(?:\s*[:\u2014\u2013-]\s*(?<text>.*)|\s+(?<text>.+))?$", Rx);

    // ---------- таймер и напоминания ----------

    private const string UnitPattern = @"секунд[а-яё]*|сек[а-яё]*|минут[а-яё]*|мин[а-яё]*|час[а-яё]*|ч";

    private static readonly Regex TimerPattern = new(
        @"^(?:поставь\s+|заведи\s+|запусти\s+|включи\s+|давай\s+)?таймер(?:\s+на)?\s+" +
        @"(?<n>\d{1,4}|[а-яё]+)\s*(?<unit>" + UnitPattern + @")\s*$", Rx);

    private static readonly Regex ReminderRelative = new(
        @"^напомни(?:\s+мне)?\s+через\s+(?<n>\d{1,4}|[а-яё]+)\s*(?<unit>" + UnitPattern + @")" +
        @"(?:\s*,?\s*(?<tail>.+))?$", Rx);

    private static readonly Regex ReminderAbsolute = new(
        @"^напомни(?:\s+мне)?\s+в\s+(?<h>\d{1,2})" +
        @"(?::(?<m>\d{2})|\s+час(?:а|ов)?(?:\s+(?<m2>\d{1,2})\s+минут[а-яё]*)?)" +
        @"(?:\s*,?\s*(?<tail>.+))?$", Rx);

    // ---------- громкость, звук, медиа ----------

    private static readonly Regex VolumeSet = new(
        @"^(?:(?:установи|поставь|сделай|выставь|задай)\s+)?(?:громкость|звук)(?:\s+на)?\s+" +
        @"(?<n>\d{1,3})(?:\s*(?:%|процент(?:а|ов)?))?$", Rx);

    private static readonly Regex VolumeUp = new(
        @"^(?:(?:сделай|поставь|давай|включи|прибавь|увеличь|подними|добавь)\s+)?" +
        @"(?:(?:звук|громкость|громкости)\s+)?(?:(?:чуть|немного|слегка|ещё|еще)\s+)?(?:погромче|громче|выше)" +
        @"(?:\s+(?:звук|громкость|громкости))?$" +
        @"|^(?:прибавь|увеличь|подними|добавь)\s+(?:звук|громкость|громкости)$" +
        @"|^(?:звук|громкость)\s+(?:прибавь|увеличь|подними|добавь)$" +
        @"|^(?:звук|громкость)\s+(?:сделай\s+)?(?:(?:чуть|немного|слегка|ещё|еще)\s+)?(?:погромче|громче|выше)$", Rx);

    private static readonly Regex VolumeDown = new(
        @"^(?:(?:сделай|поставь|давай|убавь|уменьши|сбавь|снизь|приглуши)\s+)?" +
        @"(?:(?:звук|громкость|громкости)\s+)?(?:(?:чуть|немного|слегка|ещё|еще)\s+)?(?:потише|тише|ниже)" +
        @"(?:\s+(?:звук|громкость|громкости))?$" +
        @"|^(?:убавь|уменьши|сбавь|снизь|приглуши)\s+(?:звук|громкость|громкости)(?:\s+(?:немного|слегка|ещё|еще))?$" +
        @"|^(?:звук|громкость)\s+(?:убавь|уменьши|сбавь|снизь|приглуши)$" +
        @"|^(?:звук|громкость)\s+(?:сделай\s+)?(?:(?:чуть|немного|слегка|ещё|еще)\s+)?(?:потише|тише|ниже)$", Rx);

    private static readonly Regex Mute = new(
        @"^(?:выключи|отключи|заглуши|убери)\s+(?:весь\s+)?(?:звук|громкость)(?:\s+(?:полностью|совсем))?$", Rx);

    private static readonly Regex Unmute = new(
        @"^(?:включи|верни|восстанови|разреши)\s+(?:звук|громкость)(?:\s+(?:обратно|снова))?$", Rx);

    private static readonly Regex MediaNext = new(
        @"^(?:(?:включи|переключи|поставь|давай)\s+)?(?:на\s+)?следующ(?:ий|ую|ая|ее)\s+(?:трек|песню|композицию|мелодию)$" +
        @"|^(?:включи|переключи|поставь|давай)\s+(?:на\s+)?след(?:ующий)?\s+(?:трек|песню|композицию|мелодию)$" +
        @"|^(?:переключи|поставь|включи)\s+(?:трек|песню|композицию|мелодию)\s+(?:дальше|вперед)$" +
        @"|^(?:трек|песню|композицию|мелодию)\s+(?:дальше|вперед|следующ(?:ий|ую))$" +
        @"|^(?:дальше|следующий)\s+(?:трек|песня|песню)$" +
        @"|^переключи\s+(?:трек|песню|композицию|мелодию|музыку)$" +
        @"|^переключи\s+(?:на\s+)?следующ(?:ий|ую)$", Rx);

    private static readonly Regex MediaPrev = new(
        @"^(?:(?:включи|переключи|поставь|верни|давай)\s+)?(?:на\s+)?предыдущ(?:ий|ую|ая|ее)\s+(?:трек|песню|композицию|мелодию)$" +
        @"|^(?:включи|переключи|поставь|верни|давай)\s+(?:трек|песню|композицию|мелодию)\s+назад$" +
        @"|^(?:трек|песню|композицию|мелодию)\s+назад$" +
        @"|^переключи\s+(?:трек|песню|композицию|мелодию|музыку)\s+назад$" +
        @"|^верни\s+(?:трек|песню|композицию|мелодию)$" +
        @"|^переключи\s+(?:на\s+)?предыдущ(?:ий|ую)$", Rx);

    private static readonly Regex MediaPause = new(
        @"^(?:поставь|сделай)?\s*(?:(?:музыку|трек|песню|плеер)\s+)?на\s+паузу$" +
        @"|^(?:сделай|давай|объяви)\s+паузу$" +
        @"|^пауза$|^паузу$" +
        @"|^(?:останови|выключи|приостанови)\s+(?:музыку|трек|песню|композицию|воспроизведение|плеер)$" +
        @"|^(?:останови|выключи)\s+эту\s+(?:музыку|песню|трек)$", Rx);

    private static readonly Regex MediaPlay = new(
        @"^(?:включи|запусти|продолжи|возобнови|воспроизведи|поставь)\s+" +
        @"(?:музыку|трек|песню|композицию|воспроизведение|плеер)$" +
        @"|^плей$|^играй(?:\s+музыку)?$" +
        @"|^возобнови(?:\s+воспроизведение)?$" +
        @"|^продолжи(?:\s+(?:музыку|воспроизведение))?$", Rx);

    // ---------- экран, окна, открытие ----------

    private static readonly Regex Screenshot = new(
        @"^(?:(?:сделай|сними|сфоткай|сфотографируй|сохрани)\s+)?(?:скриншот|скрин|снимок)(?:\s+экрана)?$" +
        @"|^(?:сфоткай|сфотографируй|сними)\s+экран$", Rx);

    private static readonly Regex ShowDesktop = new(
        @"^(?:сверни|сверни-ка|свернись|сверните|свернитесь|свернуть|минимизируй|минимизируйте|убери|уберите|скрой|скройте|спрячь|спрячьте)\s+" +
        @"(?:(?:все|всё|мои|все\s+мои)\s+)?(?:окна|окно|программы|всё|все)$" +
        @"|^сверни(?:-ка)?(?:сь)?$" +
        @"|^покажи\s+рабочий\s+стол$", Rx);

    private static readonly Regex OpenAppPattern = new(
        @"^(?:открой|откройте|открой-ка|запусти|запустите|включи|включите)\s+" +
        @"(?:(?:приложение|программу|утилиту)\s+)?(?<target>.+)$", Rx);

    private static readonly Regex OpenUrlPattern = new(
        @"^(?:открой|откройте|открой-ка|запусти|запустите|включи|включите|зайди|зайдите|перейди|перейдите)\s+" +
        @"(?:(?:на|в)\s+)?(?:(?:мне\s+)?(?:сайт|страниц[уа]|вкладк[уа]|ссылк[уа]|адрес)\s+)?" +
        @"(?<target>.+)$", Rx);

    // «Включи видео на ютубе» без названия/темы - это не открытие сайта, а случайный ролик.
    private const string RandomVideoVerbs =
        @"(?:включи|включите|включи-ка|поставь|поставьте|поставь-ка|запусти|запустите|" +
        @"воспроизведи|воспроизведите|вруби|врубите|открой|откройте|открой-ка)";

    private const string RandomVideoNoun = @"(?:видео|видосик|видос|видеоролик|ролик)";

    private const string RandomVideoQualifier =
        @"(?:(?:какое(?:-|\s+)?(?:нибудь|то)|какой(?:-|\s+)?(?:нибудь|то)|" +
        @"случайное|случайный|рандомное|рандомный|любое|любой|просто(?:е)?|обычное|обычный|" +
        @"первое\s+попавшееся|хоть\s+какое(?:-|\s+)?нибудь|хоть\s+какой(?:-|\s+)?нибудь)\s+)?";

    private const string RandomVideoOnYoutube = @"(?:на|в)\s+(?:ютуб(?:е)?|ютьюб(?:е)?|youtube(?:\.com)?)";
    private const string RandomVideoFromYoutube = @"(?:с|из)\s+(?:ютуб(?:а)?|ютьюб(?:а)?|youtube)";
    private const string RandomVideoTopic = @"(?:\s+(?:про\s+алкоголь|об\s+алкоголе|о\s+алкоголе))?";

    private static readonly Regex RandomYoutubeVideoPattern = new(
        // «включи видео на ютубе» без названия - случайный обзор алкоголя; конкретные темы сюда не подходят
        "^" + RandomVideoVerbs + @"\s+(?:" +
        // «включи [мне] [случайное] видео [про алкоголь] на ютубе [про алкоголь]»
        @"(?:(?:мне|нам)\s+)?" + RandomVideoQualifier + RandomVideoNoun + RandomVideoTopic +
        @"\s+" + RandomVideoOnYoutube + RandomVideoTopic +
        // «включи [мне] [случайное] видео с ютуба [про алкоголь]»
        @"|(?:(?:мне|нам)\s+)?" + RandomVideoQualifier + RandomVideoNoun +
        @"\s+" + RandomVideoFromYoutube + RandomVideoTopic +
        // «включи [мне] на ютубе [случайное] видео [про алкоголь]»
        @"|(?:(?:мне|нам)\s+)?" + RandomVideoOnYoutube + @"\s+" + RandomVideoQualifier + RandomVideoNoun + RandomVideoTopic +
        ")$", Rx);

    private static readonly Regex DomainPattern = new(
        @"^(?:https?://)?(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,24}" +
        @"(?::\d{1,5})?(?:[/?#][^\s]*)?$", Rx);

    private static readonly Regex LeadingWake = new(
        @"^(?:(?:фам|фэм|фем|fam|pham)[\s,:;\u2014\u2013-]+)+", Rx);

    /// <summary>Междометия и «алло», которые Whisper может приписать перед командой: «Алло, открой стим».</summary>
    private static readonly Regex LeadingInterjection = new(
        @"^(?:(?:а|ну|ой|эй|э|эм|ээ|алло|слушай|слышь|давай|пожалуйста)(?:\s+|,\s*))+", Rx);

    private static readonly Regex BareTargetLead = new(@"^(?:и\s+|а\s+|ещё\s+|еще\s+)+", Rx);

    /// <summary>Разделители составной команды: «открой ютуб и включи музыку», «сделай потише, поставь на паузу».</summary>
    private static readonly Regex CompoundSeparator = new(
        @"\s*[,;]\s*(?:(?:а|и|ну|давай)\s+)?" +
        @"|\s+(?:а\s+потом|а\s+затем|и\s+сразу|и\s+потом|и\s+затем|и\s+ещё|и\s+еще|после\s+этого|потом|затем|заодно|ещё|еще|и)\s+", Rx);

    /// <summary>Понять ли реплику как команду компьютеру (в том числе составную). Без модели и без выполнения.</summary>
    public static bool TryParse(string? text, DateTime now, out ComputerCommand command)
    {
        command = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var body = NormalizeBody(text);
        if (body.Length == 0) return false;

        if (TryParseBody(body, now, out command)) return true;

        // Голос иногда приносит перед командой лишние слова: «Подхожу. А, алло, открой Steam.»
        // или «Слушай, сделай потише». Если фраза целиком не команда, пробуем её части
        // (предложения и куски через запятую), снимая с начала междометия; последние - первыми.
        foreach (var clause in SplitClauses(body))
        {
            var part = NormalizeBody(StripLeadingInterjections(clause));
            if (part.Length == 0) continue;
            if (TryParseBody(part, now, out command)) return true;
        }

        command = null!;
        return false;
    }

    private static bool TryParseBody(string body, DateTime now, out ComputerCommand command)
    {
        command = null!;
        if (TryParseSingle(body, now, out command)) return true;
        return TryParseCompound(body, now, out command);
    }

    private static IEnumerable<string> SplitClauses(string body) =>
        Regex.Split(body, @"\s*[.!?…,]+\s*")
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Reverse();

    private static string StripLeadingInterjections(string text)
    {
        var current = text.Trim();
        while (true)
        {
            var next = LeadingInterjection.Replace(current, "").Trim();
            if (next.Length == current.Length) return current;
            current = next;
        }
    }

    private static string NormalizeBody(string text, bool stripWake = true)
    {
        var body = Regex.Replace(text.Trim(), @"\s+", " ");
        if (stripWake) body = LeadingWake.Replace(body, "");
        body = Regex.Replace(body, @"[.!?…,;:]+$", "").Trim();
        body = Regex.Replace(body, @"\s*,?\s*пожалуйста$", "", Rx).Trim();
        return body;
    }

    /// <summary>Ровно одна команда целой фразой, без разбиения на несколько действий.</summary>
    private static bool TryParseSingle(string body, DateTime now, out ComputerCommand command)
    {
        command = null!;
        var phrase = body.ToLowerInvariant().Replace('ё', 'е');

        // заметки
        if (NotesRead.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.NotesRead);
            return true;
        }

        var noteMatch = NoteAddPattern.Match(body);
        if (!noteMatch.Success) noteMatch = NoteShortPattern.Match(body);
        if (noteMatch.Success)
        {
            var noteText = noteMatch.Groups["text"].Success ? noteMatch.Groups["text"].Value : "";
            command = new ComputerCommand(ComputerCommandKind.NoteAdd) { Text = CleanTail(noteText, 500) };
            return true;
        }

        // таймер
        var timer = TimerPattern.Match(phrase);
        if (timer.Success && TryParseCount(timer.Groups["n"].Value, out var timerCount) &&
            ParseDuration(timerCount, timer.Groups["unit"].Value) is { } timerDuration)
        {
            command = new ComputerCommand(ComputerCommandKind.Timer) { Duration = timerDuration };
            return true;
        }

        // напоминание через …
        var relative = ReminderRelative.Match(body);
        if (relative.Success && TryParseCount(relative.Groups["n"].Value, out var remCount) &&
            ParseDuration(remCount, relative.Groups["unit"].Value) is { } remDuration)
        {
            command = new ComputerCommand(ComputerCommandKind.Reminder)
            {
                Duration = remDuration,
                Text = relative.Groups["tail"].Success ? CleanTail(relative.Groups["tail"].Value, 300) : ""
            };
            return true;
        }

        // напоминание в 18:30
        var absolute = ReminderAbsolute.Match(body);
        if (absolute.Success && TryParseAbsolute(absolute, now, out var at, out var absoluteText))
        {
            command = new ComputerCommand(ComputerCommandKind.Reminder)
            {
                Duration = at - now,
                At = at,
                Text = absoluteText
            };
            return true;
        }

        // скриншот и рабочий стол
        if (Screenshot.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.Screenshot);
            return true;
        }

        if (ShowDesktop.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.ShowDesktop);
            return true;
        }

        // звук и громкость
        if (Mute.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.Mute);
            return true;
        }

        if (Unmute.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.Unmute);
            return true;
        }

        var volumeSet = VolumeSet.Match(phrase);
        if (volumeSet.Success && int.TryParse(volumeSet.Groups["n"].Value, out var percent))
        {
            command = new ComputerCommand(ComputerCommandKind.SetVolume)
            {
                Number = Compat.Clamp(percent, 0, 100)
            };
            return true;
        }

        if (VolumeUp.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.VolumeUp);
            return true;
        }

        if (VolumeDown.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.VolumeDown);
            return true;
        }

        // музыка в медиа-центре
        if (MediaNext.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.MediaNext);
            return true;
        }

        if (MediaPrev.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.MediaPrev);
            return true;
        }

        if (MediaPause.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.MediaPause);
            return true;
        }

        if (MediaPlay.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.MediaPlay);
            return true;
        }

        // «включи видео на ютубе» без конкретного названия - случайный ролик про алкоголь
        if (RandomYoutubeVideoPattern.IsMatch(phrase))
        {
            command = new ComputerCommand(ComputerCommandKind.RandomYoutubeVideo) { Text = YouTubeRandom.AlcoholTopic };
            return true;
        }

        // открыть приложение или сайт
        var app = OpenAppPattern.Match(body);
        if (app.Success)
        {
            var target = CleanTarget(app.Groups["target"].Value);
            if (target.Length > 0 && AppAliases.TryGetValue(target, out var appKey))
            {
                command = new ComputerCommand(ComputerCommandKind.OpenApp) { Text = appKey };
                return true;
            }
        }

        var url = OpenUrlPattern.Match(body);
        if (url.Success)
        {
            var target = CleanTarget(url.Groups["target"].Value);
            if (TryResolveUrl(target, out var resolved))
            {
                command = new ComputerCommand(ComputerCommandKind.OpenUrl) { Text = resolved };
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Разбить фразу на несколько команд. Каждая часть должна сама быть командой (или названием
    /// приложения/сайта сразу после «открой …»), иначе фраза целиком уходит обычным путём.
    /// </summary>
    private static bool TryParseCompound(string body, DateTime now, out ComputerCommand command)
    {
        command = null!;
        var parts = CompoundSeparator.Split(body);
        if (parts.Length < 2) return false;

        var steps = new List<ComputerCommand>(parts.Length);
        foreach (var raw in parts)
        {
            var part = BareTargetLead.Replace(NormalizeBody(raw, stripWake: false), "").Trim();
            if (part.Length == 0) continue; // вежливое «пожалуйста» отдельной частью

            if (TryParseSingle(part, now, out var step))
            {
                steps.Add(step);
                continue;
            }

            // «открой блокнот и калькулятор», «открой ютуб и вк»: название без глагола
            // повторяет действие предыдущего шага
            if (steps.Count > 0 && steps[^1].Kind is ComputerCommandKind.OpenApp or ComputerCommandKind.OpenUrl)
            {
                if (AppAliases.TryGetValue(part, out var appKey))
                {
                    steps.Add(new ComputerCommand(ComputerCommandKind.OpenApp) { Text = appKey });
                    continue;
                }

                if (TryResolveUrl(part, out var url))
                {
                    steps.Add(new ComputerCommand(ComputerCommandKind.OpenUrl) { Text = url });
                    continue;
                }
            }

            return false;
        }

        if (steps.Count < 2) return false;
        command = new ComputerCommand(ComputerCommandKind.Sequence) { Steps = steps };
        return true;
    }

    /// <summary>Выполнить разобранную команду и вернуть короткий ответ Фам в её стиле.</summary>
    public static async Task<string> ExecuteAsync(ComputerCommand command, IComputerHost host, DateTime now)
    {
        if (command is null) throw new ArgumentNullException(nameof(command));
        if (host is null) throw new ArgumentNullException(nameof(host));

        try
        {
            switch (command.Kind)
            {
                case ComputerCommandKind.Sequence:
                {
                    var replies = new List<string>(command.Steps.Count);
                    foreach (var step in command.Steps)
                    {
                        if (step.Kind == ComputerCommandKind.Sequence) continue;
                        replies.Add(await ExecuteAsync(step, host, now));
                    }

                    return replies.Count > 0 ? string.Join(" ", replies) : "Не знаю такой команды, милый.";
                }

                case ComputerCommandKind.NoteAdd:
                {
                    var note = command.Text.Trim();
                    if (note.Length == 0)
                        return "Что записать, милый? Скажи: «Запиши заметку…» - я сохраню.";
                    var outcome = await host.AddNoteAsync(note);
                    return outcome.Status == ComputerOutcomeStatus.Done
                        ? $"Записала в заметки, милый: «{Shorten(note, 140)}»."
                        : Failed("записать заметку", outcome);
                }

                case ComputerCommandKind.NotesRead:
                {
                    var outcome = await host.ReadNotesAsync();
                    if (outcome.Status == ComputerOutcomeStatus.Failed) return Failed("прочитать заметки", outcome);
                    if (outcome.Status == ComputerOutcomeStatus.Nothing || string.IsNullOrWhiteSpace(outcome.Detail))
                        return "В заметках пока пусто, милый.";
                    return $"Вот что в заметках, милый: {EnsureSentenceEnd(Shorten(outcome.Detail.Trim(), 380))}";
                }

                case ComputerCommandKind.Timer:
                case ComputerCommandKind.Reminder:
                {
                    var outcome = await host.ScheduleReminderAsync(command, now);
                    if (outcome.Status == ComputerOutcomeStatus.Failed)
                        return Failed(command.Kind == ComputerCommandKind.Timer ? "поставить таймер" : "поставить напоминание", outcome);

                    if (command.Kind == ComputerCommandKind.Timer)
                        return $"Поставила таймер на {FormatDuration(command.Duration)}, милый~";

                    var when = command.At is { } at ? $"в {at:HH:mm}" : $"через {FormatDuration(command.Duration)}";
                    var tail = command.Text.Trim().TrimEnd('.', '!', '?', ' ');
                    var suffix = tail.Length > 0 ? $" - {Shorten(tail, 90)}" : "";
                    return $"Хорошо, милый: напомню {when}{suffix}.";
                }

                case ComputerCommandKind.Screenshot:
                {
                    var outcome = await host.TakeScreenshotAsync();
                    return outcome.Status == ComputerOutcomeStatus.Done
                        ? "Сделала скриншот и сохранила в «Изображения», милый~"
                        : Failed("сделать скриншот", outcome);
                }

                case ComputerCommandKind.ShowDesktop:
                {
                    var outcome = await host.ShowDesktopAsync();
                    return outcome.Status == ComputerOutcomeStatus.Done
                        ? "Свернула окна, милый. Рабочий стол в твоём распоряжении~"
                        : Failed("свернуть окна", outcome);
                }

                case ComputerCommandKind.Mute:
                {
                    var outcome = await host.SetMutedAsync(true);
                    return outcome.Status switch
                    {
                        ComputerOutcomeStatus.Done => "Выключила звук, милый~",
                        ComputerOutcomeStatus.Already => "Звук и так выключен, милый~",
                        _ => Failed("выключить звук", outcome)
                    };
                }

                case ComputerCommandKind.Unmute:
                {
                    var outcome = await host.SetMutedAsync(false);
                    return outcome.Status switch
                    {
                        ComputerOutcomeStatus.Done => "Вернула звук, милый~",
                        ComputerOutcomeStatus.Already => "Звук и так включён, милый~",
                        _ => Failed("включить звук", outcome)
                    };
                }

                case ComputerCommandKind.VolumeUp:
                {
                    var outcome = await host.AdjustVolumeAsync(VolumeStep);
                    if (outcome.Status == ComputerOutcomeStatus.Done)
                        return $"Сделала громче: {PercentText(outcome.Detail)} %, милый~";
                    return outcome.Status == ComputerOutcomeStatus.Already
                        ? "И так на полной громкости, милый~"
                        : Failed("сделать громче", outcome);
                }

                case ComputerCommandKind.VolumeDown:
                {
                    var outcome = await host.AdjustVolumeAsync(-VolumeStep);
                    if (outcome.Status == ComputerOutcomeStatus.Done)
                        return $"Сделала тише: {PercentText(outcome.Detail)} %, милый~";
                    return outcome.Status == ComputerOutcomeStatus.Already
                        ? "И так в полной тишине, милый…"
                        : Failed("сделать тише", outcome);
                }

                case ComputerCommandKind.SetVolume:
                {
                    var outcome = await host.SetVolumeAsync(command.Number);
                    if (outcome.Status == ComputerOutcomeStatus.Done)
                        return $"Поставила громкость {PercentText(outcome.Detail, command.Number)} %, милый~";
                    return outcome.Status == ComputerOutcomeStatus.Already
                        ? $"Громкость и так {command.Number} %, милый~"
                        : Failed("поставить громкость", outcome);
                }

                case ComputerCommandKind.MediaPlay:
                {
                    var outcome = await host.MediaAsync(MediaControl.Play);
                    return outcome.Status switch
                    {
                        ComputerOutcomeStatus.Done => "Включаю, милый~",
                        ComputerOutcomeStatus.Already => "И так играет, милый~",
                        ComputerOutcomeStatus.Nothing => "Сейчас в медиа-центре пусто, милый - включи музыку сам, а я подпою~",
                        _ => Failed("включить музыку", outcome)
                    };
                }

                case ComputerCommandKind.MediaPause:
                {
                    var outcome = await host.MediaAsync(MediaControl.Pause);
                    return outcome.Status switch
                    {
                        ComputerOutcomeStatus.Done => "Поставила на паузу, милый~",
                        ComputerOutcomeStatus.Already => "И так на паузе, милый~",
                        ComputerOutcomeStatus.Nothing => "Сейчас ничего не играет, милый.",
                        _ => Failed("поставить на паузу", outcome)
                    };
                }

                case ComputerCommandKind.MediaNext:
                {
                    var outcome = await host.MediaAsync(MediaControl.Next);
                    return outcome.Status switch
                    {
                        ComputerOutcomeStatus.Done => "Переключила на следующий трек, милый~",
                        ComputerOutcomeStatus.Nothing => "Сейчас ничего не играет, милый - нечего переключать.",
                        _ => Failed("переключить трек", outcome)
                    };
                }

                case ComputerCommandKind.MediaPrev:
                {
                    var outcome = await host.MediaAsync(MediaControl.Previous);
                    return outcome.Status switch
                    {
                        ComputerOutcomeStatus.Done => "Вернула предыдущий трек, милый~",
                        ComputerOutcomeStatus.Nothing => "Сейчас ничего не играет, милый - нечего возвращать.",
                        _ => Failed("вернуть предыдущий трек", outcome)
                    };
                }

                case ComputerCommandKind.OpenApp:
                {
                    var outcome = await host.OpenAppAsync(command.Text);
                    var name = AppName(command.Text);
                    return outcome.Status == ComputerOutcomeStatus.Done
                        ? $"Открыла {name}, милый~"
                        : Failed("открыть " + name, outcome);
                }

                case ComputerCommandKind.OpenUrl:
                {
                    var outcome = await host.OpenUrlAsync(command.Text);
                    return outcome.Status == ComputerOutcomeStatus.Done
                        ? $"Открыла {UrlLabel(command.Text)}, милый~"
                        : Failed("открыть сайт", outcome);
                }

                case ComputerCommandKind.RandomYoutubeVideo:
                {
                    var topic = string.IsNullOrWhiteSpace(command.Text) ? YouTubeRandom.AlcoholTopic : command.Text;
                    var outcome = await host.OpenRandomYoutubeVideoAsync(topic);
                    if (outcome.Status == ComputerOutcomeStatus.Failed)
                        return Failed("включить обзор алкоголя", outcome);
                    return string.Equals(outcome.Detail, "search", StringComparison.OrdinalIgnoreCase)
                        ? "Не нашла обзор алкоголя, милый, но открыла поиск по обзорам на YouTube~"
                        : "Включила случайный обзор алкоголя, милый~";
                }

                default:
                    return "Не знаю такой команды, милый.";
            }
        }
        catch
        {
            return "Не получилось выполнить команду, милый: что-то пошло не так.";
        }
    }

    /// <summary>Сразу разобрать и выполнить команду. false - это не команда компьютеру.</summary>
    public static async Task<(bool Handled, string Reply)> TryHandleAsync(string? text, IComputerHost host, DateTime now)
    {
        if (!TryParse(text, now, out var command)) return (false, "");
        return (true, await ExecuteAsync(command, host, now));
    }

    /// <summary>Что она скажет, когда сработает таймер или напоминание.</summary>
    public static string NotificationText(ComputerCommand command)
    {
        if (command.Kind == ComputerCommandKind.Timer)
            return "Дзынь-дзынь, милый - время вышло~";

        var text = command.Text.Trim().TrimEnd('.', '!', '?', ' ');
        return text.Length > 0
            ? $"Милый, напоминаю: {text}."
            : "Милый, напоминаю: ты просил напомнить.";
    }

    /// <summary>«5 минут», «1 час 30 минут», «45 секунд» - для голосового подтверждения.</summary>
    public static string FormatDuration(TimeSpan duration)
    {
        var total = Math.Max(0, (int)Math.Round(duration.TotalSeconds));
        if (total < 60)
            return $"{total} {Plural(total, "секунду", "секунды", "секунд")}";

        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var seconds = total % 60;

        var parts = new List<string>();
        if (hours > 0) parts.Add($"{hours} {Plural(hours, "час", "часа", "часов")}");
        if (minutes > 0) parts.Add($"{minutes} {Plural(minutes, "минуту", "минуты", "минут")}");
        if (seconds > 0 && hours == 0) parts.Add($"{seconds} {Plural(seconds, "секунду", "секунды", "секунд")}");
        return string.Join(" ", parts);
    }

    private static bool TryParseAbsolute(Match match, DateTime now, out DateTime at, out string text)
    {
        at = default;
        text = "";

        if (!int.TryParse(match.Groups["h"].Value, out var hour)) return false;
        var minute = 0;
        if (match.Groups["m"].Success && !int.TryParse(match.Groups["m"].Value, out minute)) return false;
        if (match.Groups["m2"].Success && !int.TryParse(match.Groups["m2"].Value, out minute)) return false;
        if (hour is < 0 or > 23 || minute is < 0 or > 59) return false;

        var target = now.Date.AddHours(hour).AddMinutes(minute);
        if (target <= now) target = target.AddDays(1);

        at = target;
        text = match.Groups["tail"].Success ? CleanTail(match.Groups["tail"].Value, 300) : "";
        return true;
    }

    private static TimeSpan? ParseDuration(int count, string unit)
    {
        var u = unit.Trim().ToLowerInvariant().Replace('ё', 'е');
        long seconds = u.StartsWith("сек", StringComparison.Ordinal) ? count
            : u.StartsWith("мин", StringComparison.Ordinal) ? count * 60L
            : u.StartsWith("час", StringComparison.Ordinal) || u == "ч" ? count * 3600L
            : -1;

        if (seconds <= 0 || seconds > 86_400) return null;
        return TimeSpan.FromSeconds(seconds);
    }

    private static bool TryParseCount(string token, out int value)
    {
        token = token.Trim().ToLowerInvariant().Replace('ё', 'е');
        if (int.TryParse(token, out value)) return value >= 0;

        value = token switch
        {
            "ноль" => 0,
            "один" or "одну" or "одна" => 1,
            "два" or "две" => 2,
            "три" => 3,
            "четыре" => 4,
            "пять" => 5,
            "шесть" => 6,
            "семь" => 7,
            "восемь" => 8,
            "девять" => 9,
            "десять" => 10,
            "одиннадцать" => 11,
            "двенадцать" => 12,
            "тринадцать" => 13,
            "четырнадцать" => 14,
            "пятнадцать" => 15,
            "шестнадцать" => 16,
            "семнадцать" => 17,
            "восемнадцать" => 18,
            "девятнадцать" => 19,
            "двадцать" => 20,
            "тридцать" => 30,
            "сорок" => 40,
            "пятьдесят" => 50,
            "шестьдесят" => 60,
            "девяносто" => 90,
            "сто" => 100,
            _ => -1
        };
        return value >= 0;
    }

    private static bool TryResolveUrl(string target, out string resolved)
    {
        resolved = "";
        if (target.Length == 0) return false;

        var key = target.TrimEnd('/').ToLowerInvariant().Replace('ё', 'е');
        if (SiteAliases.TryGetValue(key, out var alias))
        {
            resolved = alias;
            return true;
        }

        if (target.Any(char.IsWhiteSpace)) return false;
        if (!DomainPattern.IsMatch(target)) return false;

        var candidate = Regex.IsMatch(target, @"^https?://", Rx) ? target : "https://" + target;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;

        resolved = candidate;
        return true;
    }

    private static string CleanTarget(string value) =>
        value.Trim().Trim('«', '»', '"', '\'', '“', '”').Trim();

    private static string CleanTail(string value, int maxLength)
    {
        var text = value.Trim().Trim('«', '»', '"', '“', '”').Trim();
        text = Regex.Replace(text, @"\s+", " ");
        if (text.Length > maxLength) text = text[..maxLength].TrimEnd() + "…";
        return text;
    }

    private static string AppName(string key) =>
        AppNames.TryGetValue(key, out var name) ? name : key;

    private static string UrlLabel(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host
            : "сайт";

    private static string PercentText(string detail, int fallback = 0)
    {
        detail = detail.Trim().TrimEnd('%', ' ');
        return detail.Length > 0 ? detail : fallback.ToString();
    }

    private static string EnsureSentenceEnd(string text)
    {
        if (text.Length == 0) return text;
        return text[^1] is '.' or '!' or '?' or '…' ? text : text + ".";
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max].TrimEnd() + "…";

    private static string Failed(string action, ComputerOutcome outcome)
    {
        var detail = outcome.Detail.Trim().TrimEnd('.', '!', '?', ' ');
        return detail.Length == 0
            ? $"Не получилось {action}, милый: что-то пошло не так."
            : $"Не получилось {action}, милый: {detail}.";
    }

    private static string Plural(int n, string one, string few, string many)
    {
        var mod100 = n % 100;
        if (mod100 is >= 11 and <= 14) return many;
        return (n % 10) switch
        {
            1 => one,
            >= 2 and <= 4 => few,
            _ => many
        };
    }
}
