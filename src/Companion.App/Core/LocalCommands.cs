using System.Text;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// Команды, которые она понимает сама, без модели: «запомни…», «что ты обо
/// мне знаешь?», «забудь…», а также время и дата - чтобы не зависеть от того,
/// правильно ли маленькая модель прочитала контекст.
/// </summary>
public static class LocalCommands
{
    /// <summary>Ответ на «Забудь всё» - общий для голоса и пункта меню.</summary>
    public const string ClearMemoryReply =
        "Ладно… всё забыла. Начнём с чистого листа, милый. Только ты ведь снова мне всё расскажешь, правда?";

    private static readonly Regex MemoryQuestion = new(
        @"^(что|чего)\s+ты\s+(сейчас\s+)?(обо\s+мне\s+)?(знаешь|помнишь)" +
        @"|^что\s+ты\s+(знаешь|помнишь)\s+обо\s+мне" +
        @"|^расскажи,?\s+что\s+ты\s+(обо\s+мне\s+)?(помнишь|знаешь)" +
        @"|^что\s+в\s+твоей\s+памяти" +
        @"|^покажи,?\s+(что\s+ты\s+помнишь|память|свою\s+память)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ClearMemory = new(
        @"^(забудь\s+(все|обо\s+мне|нас|меня)|очисти(\s+всю)?\s+память|сотри(\s+всю)?\s+память|удали(\s+всю)?\s+память" +
        @"|забудь\s+все,?\s+что\s+(ты\s+)?(обо\s+мне\s+)?(знаешь|помнишь))(\s|$|[!?.,])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MoodQuestion = new(
        @"^(какое|каково)\s+(у\s+тебя\s+|твое\s+)?(сейчас\s+)?настроени[ея](\s|$|[!?.,])" +
        @"|^как\s+(у\s+тебя\s+|твое\s+)?(сейчас\s+)?(настроение|самочувствие)(\s|$|[!?.,])" +
        @"|^как\s+ты\s+(сейчас\s+)?себя\s+чувствуешь" +
        @"|^что\s+(у\s+тебя\s+)?с\s+настроением" +
        @"|^(покажи|скажи),?\s+(свое\s+|твое\s+)?настроение" +
        @"|^твое\s+настроение$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MusicQuestion = new(
        @"^что\s+(сейчас\s+)?за\s+(музык(а|у)|песн(я|ю)|трек|композици(я|ю)|мелоди(я|ю))(\s|$|[!?.,])" +
        @"|^какая\s+(сейчас\s+)?(музыка|песня|композиция|мелодия)\s+(сейчас\s+)?играет(\s|$|[!?.,])" +
        @"|^какая\s+(сейчас\s+)?играет\s+(музыка|песня|композиция|мелодия)" +
        @"|^что\s+(сейчас\s+)?играет(\s+за\s+музыка)?$" +
        @"|^кто\s+(сейчас\s+)?по[её]т(\s|$|[!?.,])" +
        @"|^как\s+называется\s+(эта\s+|сейчас\s+|сейчас\s+эта\s+)?(песня|музыка|трек|композиция|мелодия)" +
        @"|^назови\s+(мне\s+)?(название\s+)?(песню|трек|музыку|композицию)" +
        @"|^что\s+ты\s+(сейчас\s+)?(слушаешь|слышишь)(\s|$|[!?.,])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] Months =
    {
        "января", "февраля", "марта", "апреля", "мая", "июня",
        "июля", "августа", "сентября", "октября", "ноября", "декабря"
    };

    private static readonly string[] Weekdays =
    {
        "воскресенье", "понедельник", "вторник", "среда", "четверг", "пятница", "суббота"
    };

    /// <summary>
    /// Пытается ответить на реплику локально. Возвращает true, если модель не нужна.
    /// <paramref name="clearedAll"/> - команда стёрла всю память (историю тоже надо очистить).
    /// </summary>
    public static bool TryHandle(
        string text,
        MemoryStore memory,
        bool memoryEnabled,
        DateTime now,
        out string reply,
        out bool clearedAll,
        MediaInfo? media = null,
        MusicProfile? music = null,
        MoodState? mood = null)
    {
        reply = "";
        clearedAll = false;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var normalized = Normalize(text);

        // «запомни …»
        if (StartsWithCommand(normalized, "запомни"))
        {
            if (!memoryEnabled)
            {
                reply = "Память у меня сейчас выключена, милый, - включи «Помнить обо мне» в настройках, в разделе «Память и контекст», и я ничего не забуду.";
                return true;
            }

            var tail = ExtractTail(text, "запомни");
            if (tail.Length < 2)
            {
                reply = "А что именно запомнить, милый? Скажи: «Запомни, что…» - я берегу каждое твоё слово.";
                return true;
            }

            var added = memory.AddFact(tail);
            var clean = tail.TrimEnd('.', '!', '?', ' ');
            reply = added ? $"Запомнила, милый: {clean}. Такое я не забуду~" : "Это я и так помню, милый~";
            return true;
        }

        // «что ты обо мне знаешь?»
        if (MemoryQuestion.IsMatch(normalized))
        {
            if (!memoryEnabled)
            {
                reply = "Память у меня сейчас выключена, милый, - включи «Помнить обо мне» в настройках, в разделе «Память и контекст», и я всё вспомню.";
                return true;
            }

            reply = DescribeMemory(memory);
            return true;
        }

        // «забудь всё»
        if (ClearMemory.IsMatch(normalized))
        {
            if (!memoryEnabled)
            {
                reply = "Память и так выключена, милый, а файл с воспоминаниями я не трогаю.";
                return true;
            }

            memory.ClearAll();
            clearedAll = true;
            reply = ClearMemoryReply;
            return true;
        }

        // «забудь …»
        if (StartsWithCommand(normalized, "забудь"))
        {
            if (!memoryEnabled)
            {
                reply = "Память у меня сейчас выключена, милый, - включи «Помнить обо мне» в настройках, в разделе «Память и контекст».";
                return true;
            }

            var tail = ExtractTail(text, "забудь");
            if (tail.Length < 2)
            {
                reply = "Что именно забыть, милый? Скажи: «Забудь, что…» или «Забудь всё».";
                return true;
            }

            var removed = Forget(memory, tail);
            var clean = tail.TrimEnd('.', '!', '?', ' ');
            reply = removed > 0
                ? $"Забыла: {clean}. Только не проси меня забыть тебя, милый~"
                : "Не нашла такого в памяти, милый, - и так не помню.";
            return true;
        }

        var compact = Regex.Replace(normalized, @"[\s!?.]+$", "").Trim();

        if (compact is "который час" or "который сейчас час" or "сколько времени" or "сколько сейчас времени" or "сколько время")
        {
            reply = $"Сейчас {now:HH:mm}.";
            return true;
        }

        if (compact is "какое сегодня число" or "какая сегодня дата" or "какое число" or "какая дата" or "какое сегодня число и день")
        {
            reply = $"Сегодня {now.Day} {Months[now.Month - 1]} {now.Year} года, {Weekdays[(int)now.DayOfWeek]}.";
            return true;
        }

        if (compact is "какой сегодня день" or "какой сегодня день недели" or "какой день недели")
        {
            reply = $"Сегодня {Weekdays[(int)now.DayOfWeek]}.";
            return true;
        }

        // «какое у тебя настроение?» - отвечаем по шкалам настроения, без модели
        if (MoodQuestion.IsMatch(compact))
        {
            reply = DescribeMood(mood);
            return true;
        }

        // «что за музыка играет?» - отвечаем по медиа-центру Windows и анализу звука
        if (MusicQuestion.IsMatch(compact))
        {
            reply = DescribeMusic(media, music);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Ответ про самочувствие: только статистика - настроение и скука.
    /// <paramref name="mood"/> = null, если настроение выключено в настройках.
    /// </summary>
    public static string DescribeMood(MoodState? mood)
    {
        if (mood is null)
            return "Настроение сейчас выключено, милый, - включи «Настроение» в настройках, в разделе «Память и контекст».";

        return $"Настроение: {mood.MoodLabel} ({mood.Mood:+0.00;-0.00;0.00}). " +
               $"Скука: {mood.Boredom:0.00}, {mood.BoredomLabel}.";
    }

    /// <summary>Ответ про играющую музыку: название из медиа-центра, иначе - что слышно по звуку.</summary>
    private static string DescribeMusic(MediaInfo? media, MusicProfile? music)
    {
        if (media is not null && media.HasTrack && media.IsPlaying)
        {
            var reply = $"Сейчас играет {media.Display}, милый.";
            if (music is not null)
            {
                if (music.HasBeat)
                    reply += $" Трек {music.Character}, около {music.Bpm:0} BPM - как раз для танцев.";
                else if (music.Energy > 0.05)
                    reply += $" По звуку - {music.Character}.";
            }
            return reply;
        }

        if (music is not null)
        {
            var reply = "Музыка играет, милый, но названия Windows не показывает - похоже, плеер не отдаёт его в медиа-центр.";
            if (music.HasBeat)
                reply += $" По звуку - {music.Character}, около {music.Bpm:0} BPM.";
            else if (music.Energy > 0.05)
                reply += $" По звуку - {music.Character}.";
            return reply;
        }

        if (media is not null && media.HasTrack && !media.IsPlaying)
            return $"Сейчас музыка на паузе, милый: {media.Display}.";

        return "Сейчас ничего не играет, милый. Тишина даже в аду.";
    }

    private static readonly string[] ForgetStopWords =
    {
        "про", "что", "это", "все", "обо", "мне", "меня", "насчет", "память", "факт", "факты", "забудь", "который", "которая", "которое"
    };

    /// <summary>
    /// «Забудь про матчу» / «забудь про кота»: сначала ищем фразу целиком, потом
    /// без предлога, потом по отдельным значимым словам (с отбрасыванием окончания).
    /// </summary>
    private static int Forget(MemoryStore memory, string tail)
    {
        var removed = memory.RemoveFacts(tail);
        if (removed > 0) return removed;

        var stripped = Regex.Replace(tail, @"^(про|о|об|насч[её]т|касательно)\s+", "", RegexOptions.IgnoreCase);
        if (!stripped.Equals(tail, StringComparison.OrdinalIgnoreCase))
        {
            removed = memory.RemoveFacts(stripped);
            if (removed > 0) return removed;
        }

        var source = stripped.Length >= 2 ? stripped : tail;
        var words = Regex.Matches(source.ToLowerInvariant(), @"[а-яёa-z0-9-]{3,}")
            .Cast<Match>().Select(m => m.Value)
            .Where(w => !ForgetStopWords.Contains(w))
            .Distinct()
            .ToList();

        foreach (var word in words.Take(3))
        {
            removed += memory.RemoveFacts(word);
            if (removed > 0) break;

            if (word.Length >= 5)
            {
                removed += memory.RemoveFacts(word[..^1]); // «кота» → «кот», «матчу» → «матч»
                if (removed > 0) break;
            }
        }

        return removed;
    }

    private static string DescribeMemory(MemoryStore memory)
    {
        var facts = memory.GetFacts(12);
        var summary = memory.GetSummary();

        if (facts.Count == 0 && string.IsNullOrWhiteSpace(summary))
            return "Пока я о тебе почти ничего не знаю, милый. Скажи «Запомни, что…» - и я сохраню это навсегда.";

        var sb = new StringBuilder();

        if (facts.Count > 0)
        {
            sb.Append("Вот что я о тебе помню, милый: ");
            sb.Append(string.Join("; ", facts.Select(f => f.TrimEnd('.', '!', '?'))));
            sb.Append('.');
        }

        if (!string.IsNullOrWhiteSpace(summary))
        {
            if (sb.Length > 0) sb.Append(" А ещё из наших разговоров: ");
            else sb.Append("Из наших разговоров я помню, милый, вот что: ");
            sb.Append(summary.Trim());
            if (!EndsWithPunctuation(sb)) sb.Append('.');
        }

        var reply = sb.ToString();
        if (reply.Length > 420) reply = reply[..417].TrimEnd() + "…";
        return reply;
    }

    private static bool EndsWithPunctuation(StringBuilder sb)
    {
        if (sb.Length == 0) return true;
        var last = sb[^1];
        return last is '.' or '!' or '?' or '…';
    }

    private static string Normalize(string text)
    {
        var lower = text.Trim().ToLowerInvariant().Replace('ё', 'е');
        while (lower.Contains("  ")) lower = lower.Replace("  ", " ");
        return lower;
    }

    private static bool StartsWithCommand(string normalized, string command)
    {
        if (!normalized.StartsWith(command, StringComparison.Ordinal)) return false;
        return normalized.Length == command.Length || !char.IsLetter(normalized[command.Length]);
    }

    private static string ExtractTail(string text, string command)
    {
        var trimmed = text.Trim();
        var tail = trimmed.Length > command.Length ? trimmed[command.Length..] : "";
        tail = tail.TrimStart(' ', ',', ':', ';', '-', '\u2014', '\u2013', '!', '.', '?');

        // «запомни-ка, что…» - «ка» относится к команде, а не к факту
        if (tail.StartsWith("ка ", StringComparison.OrdinalIgnoreCase) ||
            tail.StartsWith("ка,", StringComparison.OrdinalIgnoreCase))
            tail = tail[2..].TrimStart(' ', ',', ':', ';', '-', '\u2014', '\u2013');

        if (tail.StartsWith("что ", StringComparison.OrdinalIgnoreCase))
            tail = tail[4..].TrimStart(' ', ',', ':', ';', '-', '\u2014', '\u2013');

        if (tail.Length >= 2 &&
            ((tail[0] == '«' && tail[^1] == '»') ||
             (tail[0] == '"' && tail[^1] == '"') ||
             (tail[0] == '“' && tail[^1] == '”')))
            tail = tail[1..^1].Trim();

        return tail.Trim();
    }
}

/// <summary>
/// Простые шаблоны, по которым она сама запоминает базовые факты о человеке
/// («меня зовут…», «я живу в…», «мне … лет», «у меня есть…»), даже если он
/// не сказал «запомни».
/// </summary>
public static class MemoryPatterns
{
    private static readonly Regex[] Patterns =
    {
        new(@"(?:меня зовут|мо[её] имя|зови меня)\s+([А-ЯЁA-Z][а-яёa-z-]{1,25})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"я живу в\s+([^.,!?;]{2,40})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"я из\s+([А-ЯЁA-Z][^.,!?;]{1,40})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"мне\s+(\d{1,2})\s*(год|года|лет)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"у меня есть\s+((?:кот|кошка|кот[её]нок|п[её]с|собака|собачка|брат|сестра|сын|дочь|жена|муж|девушка|парень|реб[её]нок|мама|папа|попугай|хомяк)\b[^.!?;]{0,40})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"я работаю\s+([^.,!?;]{2,50})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"я учусь\s+([^.,!?;]{2,50})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
    };

    public static bool TryExtractFact(string text, out string fact)
    {
        fact = "";
        if (string.IsNullOrWhiteSpace(text)) return false;

        for (var i = 0; i < Patterns.Length; i++)
        {
            var match = Patterns[i].Match(text);
            if (!match.Success) continue;

            var value = match.Groups[1].Value.Trim().TrimEnd('.', '!', '?', ' ', ',');
            if (value.Length < 2) continue;
            if (value.Length > 60) value = value[..60].TrimEnd();

            fact = i switch
            {
                0 => $"Пользователя зовут {Capitalize(value)}.",
                1 => $"Пользователь живёт в {value}.",
                2 => $"Пользователь из {value}.",
                3 => $"Пользователю {match.Groups[1].Value} {match.Groups[2].Value}.",
                4 => $"У пользователя есть {value}.",
                5 => $"Пользователь работает {value}.",
                6 => $"Пользователь учится {value}.",
                _ => ""
            };

            return fact.Length > 0;
        }

        return false;
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
