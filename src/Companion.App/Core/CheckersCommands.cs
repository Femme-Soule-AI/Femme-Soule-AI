using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>Разобранное объявление сторон: кто за белых, кто за чёрных.</summary>
public sealed record CheckersSideAnnouncement(bool Conflict, CheckersColor? Human, CheckersColor? Her)
{
    public bool HasColor => Human.HasValue || Her.HasValue;
}

/// <summary>
/// Голосовые/текстовые команды для шашек: «давай сыграем в шашки» и объявление
/// сторон («я за белых», «ты за чёрных», «я играю за белых, ты за чёрных»).
/// Понимает команды сама, без языковой модели.
/// </summary>
public static class CheckersCommands
{
    public const string StartReply =
        "Открыла шашки в браузере, милый! Скажи, за какой цвет ты играешь: за белых или за чёрных?";

    public const string WaitingSidesReply =
        "Шашки уже открыты, милый. Скажи, за какой цвет ты играешь: за белых или за чёрных?";

    public const string ConflictReply =
        "Так нельзя, милый: оба за один цвет. Скажи, например: «я за белых, ты за чёрных».";

    public const string BrowserOpenFailedReply =
        "Не получилось открыть браузер, милый. Проверь, что браузер по умолчанию настроен, и скажи ещё раз.";

    public const string AlreadyOpenHumanTurnReply =
        "Шашки уже открыты, милый. Твой ход~";

    public const string AlreadyOpenHerTurnReply =
        "Шашки уже открыты, милый. Сейчас мой ход~";

    public const string HumanTurnBubble = "Твой ход, милый~";

    public const string HumanWinBubble = "Ты победил, милый! Красиво сходил~";

    public const string HerWinBubble = "Я выиграла эту партию, милый~ Ещё разок?";

    public const string DrawBubble = "Ничья, милый. Мы с тобой под стать друг другу~";

    public const string MoveErrorBubble =
        "Не получается навести мышку на доску, милый. Проверь, что окно с шашками открыто и не свёрнуто.";

    public const string NoWindowBubble =
        "Не вижу окно с шашками, милый. Открой вкладку «Шашки с Фам» в браузере~";

    private const string ColorPattern =
        @"бел(?:ые|ых|ыми|ый|ая|ой|ую|ом|ым|ому|а)?|черн(?:ые|ых|ыми|ый|ая|ой|ую|ом|ым|ому|а)?";

    private static readonly Regex Tokens = new(
        $@"(?<who>\bя\b|\bиграю\b|\bты\b|\bиграешь\b|\bфам\b|\bфэм\b|\bфем\b)|(?<color>\b(?:{ColorPattern})\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AnyColor = new(
        $@"\b(?:{ColorPattern})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Uncertainty = new(
        @"\bне\s+(?:знаю|уверен|уверена|помню)\b|\bугадай\b|\bна\s+выбор\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex StartExcluded = new(
        @"\bне\s+(?:хочу|хочешь|буду|будем|давай|поиграем|сыграем|играю|играем|играть)\b" +
        @"|\bкак\s+(?:играть|сыграть|поиграть|ходят|ходить|бить|выиграть|обыграть)\b" +
        @"|\bнаучи(?:сь|ть)?\b|\bправила\b|\bумеешь\b|\bчто\s+такое\b|\bрасскажи\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex StartTrigger = new(
        @"\b(?:давай(?:те)?|может|хочу|хочется|можно|поиграем|сыграем|сразимся|играем|поиграть|сыграть|сразиться|" +
        @"открой|запусти|включи|начни|покажи|предлагаю|погнали|го|начинай|заводи|играть|сыграй|поиграй)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Word = new(
        @"[а-яa-z]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedGapWords = new(StringComparer.Ordinal)
    {
        "за", "играю", "играешь", "играть", "играем", "играете", "буду", "будешь", "будем",
        "выбираю", "выбираешь", "беру", "берешь", "хожу", "ходишь", "иду", "идешь",
        "игра", "в", "во", "шашки", "шашках", "шашками", "шашкам",
        "первый", "первой", "первым", "первая", "это", "же", "все", "тоже", "пожалуй", "лучше",
        "давай", "давайте", "пусть", "стану", "остаюсь", "садись", "сажусь", "хочу", "хочешь",
        "немного", "пока", "наверное", "точно", "уж", "и", "а", "но", "тогда"
    };

    private static readonly HashSet<string> AllowedAnnouncementWords = new(AllowedGapWords, StringComparer.Ordinal)
    {
        "я", "ты", "фам", "фэм", "фем", "может", "можно", "поиграем", "сыграем", "сыграть", "поиграть",
        "сразимся", "сразиться", "будет", "будут", "ходит", "ходят", "начинает", "начинают",
        "белые", "белых", "белыми", "белый", "белая", "белой", "белом", "белым", "белому",
        "черные", "черных", "черными", "черный", "черная", "черной", "черном", "черным", "черному"
    };

    /// <summary>Просьба открыть/начать партию в шашки.</summary>
    public static bool IsStartRequest(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = Prepare(text);
        if (!s.Contains("шашк", StringComparison.Ordinal)) return false;
        if (StartExcluded.IsMatch(s)) return false;
        if (Regex.IsMatch(s, @"^(?:в\s+|во\s+)?шашк\w*\s*[.!]*$")) return true;
        return StartTrigger.IsMatch(s);
    }

    /// <summary>
    /// Разбирает объявление сторон. Возвращает false, если это не про стороны шашек
    /// (обычная фраза с «белый/чёрный» не должна запускать игру).
    /// </summary>
    public static bool TryParseSides(string? text, out CheckersSideAnnouncement announcement)
    {
        announcement = new CheckersSideAnnouncement(false, null, null);
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = Prepare(text);
        if (!AnyColor.IsMatch(s)) return false;
        if (Uncertainty.IsMatch(s)) return false;

        // «за белых или за чёрных?» - это вопрос, а не объявление
        if (Regex.IsMatch(s, @"\bили\b") && AnyColor.Matches(s).Count >= 2) return false;

        var human = new HashSet<CheckersColor>();
        var her = new HashSet<CheckersColor>();
        var orphan = new HashSet<CheckersColor>();

        bool? whoHuman = null;
        var lastWhoEnd = -1;

        foreach (Match token in Tokens.Matches(s))
        {
            if (token.Groups["who"].Success)
            {
                var value = token.Groups["who"].Value.ToLowerInvariant();
                var isHuman = value is "я" or "играю";
                if (whoHuman is null)
                {
                    whoHuman = isHuman;
                }
                else if (whoHuman != isHuman)
                {
                    // сменился субъект: «я … ты …»
                    whoHuman = isHuman;
                }

                lastWhoEnd = token.Index + token.Length;
                continue;
            }

            var color = token.Value.StartsWith("бел", StringComparison.Ordinal)
                ? CheckersColor.White
                : CheckersColor.Black;

            if (!IsAnnouncementGap(s, lastWhoEnd, token.Index))
            {
                // «я люблю чёрный кофе» - это не про шашки; переходим к следующему слову
                lastWhoEnd = token.Index + token.Length;
                continue;
            }

            if (whoHuman == true) human.Add(color);
            else if (whoHuman == false) her.Add(color);
            else orphan.Add(color);

            lastWhoEnd = token.Index + token.Length;
        }

        if (human.Count > 1 || her.Count > 1)
        {
            announcement = new CheckersSideAnnouncement(true, null, null);
            return true;
        }

        CheckersColor? humanColor = human.Count == 1 ? human.First() : null;
        CheckersColor? herColor = her.Count == 1 ? her.First() : null;

        if (humanColor is null && herColor is null)
        {
            // без «я/ты»: «за белых», «белыми» - но только если вся фраза про стороны
            if (orphan.Count != 1 || !WholePhraseIsAnnouncement(s)) return false;
            humanColor = orphan.First();
        }

        if (humanColor.HasValue && herColor.HasValue && humanColor == herColor)
        {
            announcement = new CheckersSideAnnouncement(true, null, null);
            return true;
        }

        herColor ??= CheckersRules.Opponent(humanColor!.Value);
        humanColor ??= CheckersRules.Opponent(herColor.Value);

        announcement = new CheckersSideAnnouncement(false, humanColor, herColor);
        return true;
    }

    public static string SidesConfirmedReply(CheckersColor human, CheckersColor her, bool opened = true)
    {
        var you = human == CheckersColor.White ? "белых" : "чёрных";
        var me = her == CheckersColor.White ? "белых" : "чёрных";
        var first = her == CheckersColor.White
            ? "Я хожу первой, милый~"
            : "Твой ход первый, милый~";
        var prefix = opened ? "Открыла шашки в браузере. " : "";
        return $"{prefix}Значит, ты за {you}, а я за {me}. {first}";
    }

    public static string SidesAlreadyReply(CheckersColor human, CheckersColor her)
    {
        var you = human == CheckersColor.White ? "белых" : "чёрных";
        var me = her == CheckersColor.White ? "белых" : "чёрных";
        return $"Мы уже играем: ты за {you}, а я за {me}, милый.";
    }

    public static string SidesStoredNoBrowserReply(CheckersColor human, CheckersColor her)
    {
        var you = human == CheckersColor.White ? "белых" : "чёрных";
        var me = her == CheckersColor.White ? "белых" : "чёрных";
        return $"Стороны запомнила: ты за {you}, я за {me}. Только браузер не открылся - проверь его и скажи ещё раз, милый.";
    }

    public static string NewGameReply(CheckersColor human, CheckersColor her)
    {
        var you = human == CheckersColor.White ? "белых" : "чёрных";
        var me = her == CheckersColor.White ? "белых" : "чёрных";
        return $"Начинаем новую партию, милый! Ты за {you}, а я за {me}.";
    }

    private static string Prepare(string text)
    {
        var s = text.ToLowerInvariant().Replace('ё', 'е');
        s = Regex.Replace(s, @"\s+", " ").Trim();
        s = Regex.Replace(
            s,
            @"^(?:(?:фам|фэм|фем|фам[\s-]*суль|милый|слушай|смотри|ну|а|так)[\s,!.:\u2014\u2013-]+)+",
            "");
        return s.Trim();
    }

    private static bool IsAnnouncementGap(string text, int start, int end)
    {
        if (start < 0) return true;
        if (end <= start) return true;

        var gap = text[start..end];
        foreach (Match word in Word.Matches(gap))
        {
            if (!AllowedGapWords.Contains(word.Value)) return false;
        }

        return true;
    }

    private static bool WholePhraseIsAnnouncement(string s)
    {
        var words = Word.Matches(s);
        if (words.Count == 0 || words.Count > 8) return false;
        foreach (Match word in words)
        {
            if (!AllowedAnnouncementWords.Contains(word.Value)) return false;
        }

        return true;
    }
}
