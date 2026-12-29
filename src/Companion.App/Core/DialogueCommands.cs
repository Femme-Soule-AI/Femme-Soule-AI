using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// Команды голосового диалога: когда разговор можно продолжать без слова «фам»
/// и когда милый просит его закончить.
/// </summary>
public static class DialogueCommands
{
    /// <summary>Ответ, когда милый просит остановиться.</summary>
    public const string StopReply = "Хорошо, милый. Если что - просто позови меня: «фам».";

    /// <summary>Сколько секунд после ответа можно продолжать разговор без слова «фам» (окно продлевается каждым ответом).</summary>
    public const double FollowUpSeconds = 8.0;

    /// <summary>Сколько секунд после её собственного вопроса в простое можно ответить без «фам».</summary>
    public const double ProactiveSeconds = 12.0;

    /// <summary>Допуск на тишину пре-ролла (0,4 с) в начале записи фразы.</summary>
    private const double PhraseStartToleranceSeconds = 0.5;

    /// <summary>Слова, которые сами по себе (или вместе с обращением) завершают разговор.</summary>
    private static readonly HashSet<string> SingleStopWords = new(StringComparer.Ordinal)
    {
        "стоп", "stop", "остановись", "остановитесь", "останови", "остановить",
        "стой", "стойте", "стоять", "постой", "постойте",
        "прекрати", "прекратите", "перестань", "перестаньте", "хватит",
        "замолчи", "замолчите", "замолкни", "замолкните", "помолчи", "умолкни", "заткнись", "молчи", "тихо",
        "закончим", "заканчивай", "заканчиваем", "заверши", "завершаем",
        "отбой", "отстань", "отойди", "свободна",
        "пока", "прощай", "бывай", "увидимся", "довольно", "баста", "конец", "достаточно",
        "все", "отдыхай"
    };

    /// <summary>Устойчивые просьбы из нескольких слов.</summary>
    private static readonly HashSet<string> StopPhrases = new(StringComparer.Ordinal)
    {
        "до свидания", "досвидания", "до встречи",
        "не надо", "не надо больше", "больше не надо", "не хочу больше", "больше не хочу",
        "хватит болтать", "хватит говорить", "хватит разговаривать", "хватит уже",
        "стоп диалог", "завершить диалог", "остановить диалог", "закончить диалог", "выйти из диалога",
        "спасибо хватит", "хватит спасибо", "спасибо пока", "спасибо достаточно",
        "можешь идти", "иди отдыхай", "все хватит", "ну все", "все все"
    };

    /// <summary>Обращение и вежливые слова, которые можно отбросить по краям фразы.</summary>
    private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal)
    {
        "фам", "фэм", "фем", "fam", "pham",
        "ну", "так", "а", "ой", "ладно", "все", "уже", "пожалуйста",
        "милый", "милая", "слушай", "слышь", "давай"
    };

    private static readonly Regex WordRegex = new(@"[а-яa-z]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Whisper иногда пишет короткое слово через дефис после отдельной буквы: «с-той» вместо «стой».
    /// Убираем такой дефис, чтобы просьба остановиться не терялась.
    /// </summary>
    private static readonly Regex LetterHyphen = new(@"\b([а-яa-z])-(?=[а-яa-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Проверяет, просит ли милый закончить разговор: «стоп», «хватит», «замолчи»,
    /// «остановись», «всё, хватит», «фам, пока». Обычные вопросы и фразы со словом
    /// «стоп» внутри не считаются просьбой остановиться.
    /// </summary>
    public static bool IsStop(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        var normalized = LetterHyphen.Replace(text.ToLowerInvariant().Replace('ё', 'е'), "$1");
        var words = new List<string>();
        foreach (Match match in WordRegex.Matches(normalized))
            words.Add(match.Value);

        if (words.Count == 0) return false;

        var joined = string.Join(" ", words);
        if (SingleStopWords.Contains(joined) || StopPhrases.Contains(joined)) return true;
        if (words.All(SingleStopWords.Contains)) return true;

        // «фам, остановись, пожалуйста» → «остановись»
        var start = 0;
        var end = words.Count - 1;
        while (start <= end && FillerWords.Contains(words[start])) start++;
        while (end >= start && FillerWords.Contains(words[end])) end--;

        if (start > end) return false;

        var trimmed = words.Skip(start).Take(end - start + 1).ToList();
        var phrase = string.Join(" ", trimmed);
        return SingleStopWords.Contains(phrase) || StopPhrases.Contains(phrase) || trimmed.All(SingleStopWords.Contains);
    }

    /// <summary>
    /// Попадает ли фраза в открытое окно продолжения: важно, когда человек начал говорить,
    /// а не когда Whisper закончил распознавание. В запись входит ~0,4 с тишины перед речью,
    /// поэтому заговорившему сразу после открытия окна даётся небольшая фора.
    /// </summary>
    public static bool WindowCoversPhrase(
        DateTime windowFromUtc,
        DateTime windowUntilUtc,
        double phraseSeconds,
        DateTime phraseHeardAtUtc)
    {
        if (windowFromUtc == DateTime.MinValue || windowUntilUtc == DateTime.MinValue) return false;

        var phraseStartedAtUtc = phraseHeardAtUtc.AddSeconds(-phraseSeconds);
        return phraseStartedAtUtc.AddSeconds(PhraseStartToleranceSeconds) >= windowFromUtc &&
               phraseStartedAtUtc <= windowUntilUtc;
    }
}
