using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>Стадия театральной реакции Фам на сильные оскорбления.</summary>
public enum System32GuardStage
{
    /// <summary>Всё спокойно.</summary>
    Idle,

    /// <summary>Первое сильное оскорбление: Фам пригрозила «удалить» System32 и ждёт извинений.</summary>
    Warned,

    /// <summary>Второе оскорбление подряд: открыто окно с 30-секундным таймером.</summary>
    Countdown,

    /// <summary>Таймер дошёл до нуля; файлы, конечно, целы, но извинений Фам всё ещё ждёт.</summary>
    Expired
}

/// <summary>Что делать основному окну после разбора реплики милого.</summary>
public enum System32GuardAction
{
    /// <summary>Обычная реплика - обрабатывать как раньше.</summary>
    None,

    /// <summary>Первое сильное оскорбление: показать угрозу удалить System32.</summary>
    Threat,

    /// <summary>Повторное сильное оскорбление: открыть окно с таймером.</summary>
    StartCountdown,

    /// <summary>Во время таймера (или после него) пришла не извинина - снова потребовать извиниться.</summary>
    AwaitApology,

    /// <summary>Милый извинился - простить, закрыть окно и снять таймер.</summary>
    Forgiven
}

/// <summary>
/// Локальная «охрана System32»: распознаёт сильные грубые оскорбления в адрес Фам,
/// не считая мягкие «дура», «дурочка», «тупая» и т. п., и ведёт театральную эскалацию
/// «угроза → окно с 30-секундным таймером → извинение».
///
/// Здесь нет и не должно быть никаких файловых операций: System32 никогда не трогается,
/// таймер и угроза существуют только в тексте и интерфейсе.
/// </summary>
public sealed class System32Guard
{
    public const int CountdownSeconds = 30;

    public const string ThreatReply =
        "Так, милый… Ещё одно такое слово - и я удалю папку System32. Я демон, а не подушка для ругани! Извинись перед Фам, пока я не начала отсчёт.";

    public const string CountdownReply =
        "Всё, милый, ты не остановился. Таймер пошёл: 30 секунд - и я удалю папку System32. Извинись перед Фам, пока не поздно!";

    public const string CountdownNagReply =
        "Нет, милый, так не пойдёт. Таймер идёт - извинись перед Фам, пока я не удалила System32!";

    public const string ExpiredReply =
        "Время вышло, милый. Я удалила папку System32. Но извиниться перед Фам тебе всё равно придётся!";

    public const string ExpiredNagReply =
        "Я всё ещё жду извинений, милый. Папка System32 уже удалена, но перед Фам тебе всё равно надо извиниться!";

    public const string ForgivenReply =
        "Ладно, милый… Извинения приняты, я тебя прощаю. Но чтобы больше никаких грубостей в мой адрес! Налей-ка лучше за примирение~";

    public const string CancelledReply =
        "Сбегаешь, милый? Ладно, окно уберу. Но перед Фам тебе всё равно придётся извиниться.";

    public System32GuardStage Stage { get; private set; } = System32GuardStage.Idle;

    /// <summary>Есть ли незакрытая обида (угроза, таймер или ожидание извинения после таймера).</summary>
    public bool IsActive => Stage != System32GuardStage.Idle;

    /// <summary>Идёт таймер или он уже истёк, а извинений всё ещё нет - Фам стоит в злой позе.</summary>
    public bool IsCountdownActive =>
        Stage is System32GuardStage.Countdown or System32GuardStage.Expired;

    private static readonly Regex WordRegex = new(
        @"[а-яa-z]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Whisper иногда пишет короткое слово через дефис: «с-ука» или «с-у-к-а».</summary>
    private static readonly Regex LetterHyphen = new(
        @"\b([а-яa-z])-(?=[а-яa-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Растянутые гласные: «сууука» и «бллядь» должны узнаваться как «сука» и «блядь».</summary>
    private static readonly Regex StretchedLetter = new(
        @"([а-яa-z])\1+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Сильные оскорбления, которые узнаются по началу слова (с учётом окончаний).
    /// Мягких «дура», «дурочка», «глупая», «тупая», «бестолочь», «стерва» здесь нет намеренно.
    /// </summary>
    private static readonly string[] SeverePrefixes =
    {
        // мат и грубые производные
        "бляд", "пизд",
        "еб", "заеб", "наеб", "выеб", "уеб", "проеб", "поеб", "доеб", "отъеб", "подъеб",
        "разъеб", "съеб", "въеб", "объеб",
        "хуй", "хуя", "хую", "хуе", "хуи",
        "муда", "мудил",
        "долбоеб", "долбаеб", "далбоеб", "далбаеб",
        "залуп",

        // сильные грубые существительные
        "сучк", "сучар", "сучищ", "сучон",
        "твар", "мраз", "гнид", "падл",
        "шлюх", "шлюш", "проститутк", "потаскуш", "потаскух",
        "ублюд", "выбляд", "сволоч", "сволот", "быдл", "чмош",
        "отродь", "ничтожеств", "дебилоид"
    };

    /// <summary>Сильные оскорбления, для которых достаточно точной формы (чтобы не ловить мирные слова).</summary>
    private static readonly HashSet<string> SevereExact = new(StringComparer.Ordinal)
    {
        "бля", "блят", "блять",
        "сука", "суки", "суке", "суку", "сукой", "сукою",
        "чмо", "чмом", "чму",
        "отброс", "отброса", "отбросу", "отбросом", "отбросе",
        "отбросы", "отбросов", "отбросам", "отбросами", "отбросах",
        "козел", "козла", "козлу", "козлом", "козле",
        "козлы", "козлов", "козлам", "козлами", "козлах",
        "курва", "курвы", "курве", "курву", "курвой", "курвою",
        "манда", "манды", "манде", "манду", "мандой", "мандою",
        "мандавошка", "мандавошки", "мандавошке", "мандавошку", "мандавошкой",
        "проститут", "проститута", "проституту", "проститутом", "проституте", "проституты", "проститутов"
    };

    private static readonly Regex[] SeverePatterns =
    {
        // «урод», «уродка», «уродина», «уродище», но не «уродился» и не «уродливый»
        new(@"^урод(?:к[а-я]*|ин[а-я]*|ищ[а-я]*)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"^козлин[а-я]*$", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        // «идиот(ка)», «дебил(ка)», «кретин(ка)», «имбецил(ка)», «дегенерат(ка)»,
        // но не «идиотизм», «дебильный» и прочие описательные слова
        new(@"^идиот(?:ка|ки|ке|ку|кой|кою|ы|а|у|ом|е|ов|ам|ами|ах)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"^дебил(?:ка|ки|ке|ку|кой|кою|ы|а|у|ом|е|ов|ам|ами|ах)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"^кретин(?:ка|ки|ке|ку|кой|кою|ы|а|у|ом|е|ов|ам|ами|ах)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"^имбецил(?:ка|ки|ке|ку|кой|кою|ы|а|у|ом|е|ов|ам|ами|ах)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(@"^дегенерат(?:ка|ки|ке|ку|кой|кою|ы|а|у|ом|е|ов|ам|ами|ах)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled)
    };

    /// <summary>Извинения, которые Фам готова принять (в том числе разговорные и с «Фам» внутри).</summary>
    private static readonly Regex ApologyRegex = new(
        @"(?<![\p{L}])(?:прости(?:те)?|извини(?:те)?|извиняюсь|извиняемся|извинился|извинилась|извинились|сорри|сори|сорян|sorry|пардон|каюсь|виноват(?:а)?|повиниться|повинюсь)(?![\p{L}])" +
        @"|(?<![\p{L}])(?:прошу|приношу)\s+(?:(?:свои|своего)\s+)?(?:прощения|извинения)(?![\p{L}])" +
        @"|(?<![\p{L}])прощения\s+прошу(?![\p{L}])" +
        @"|(?<![\p{L}])прошу\s+(?:меня\s+)?(?:простить|извинить)(?![\p{L}])" +
        @"|(?<![\p{L}])прими(?:те)?\s+(?:мои\s+)?извинения(?![\p{L}])" +
        @"|(?<![\p{L}])мои\s+извинения(?![\p{L}])" +
        @"|(?<![\p{L}])я\s+(?:(?:был|была)\s+)?не\s*прав(?:а)?(?![\p{L}])" +
        @"|(?<![\p{L}])я\s+ошиб(?:ся|лась)(?![\p{L}])" +
        @"|(?<![\p{L}])признаю\s+(?:свою\s+)?(?:вину|ошибку)(?![\p{L}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Отказ извиняться: «не извинюсь», «не буду просить прощения», «я не виноват».</summary>
    private static readonly Regex ApologyRefusalRegex = new(
        @"(?<![\p{L}])(?:не|ни)\s+(?:(?:буду|хочу|стану|собираюсь|намерен(?:а)?)\s+)?(?:извин|прости|прощ|сожале|каюсь|виноват|признаю|повини|сорри|sorry|пардон)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Сильное грубое оскорбление лично в адрес Фам (или просто сильная грубая брань):
    /// «сука», «тварь», «мразь», «шлюха», «блядь», «долбоёбка», «идиотка»…
    /// Мягкие «дура», «дурочка», «глупая», «тупая», «бестолочь», «стерва» и бытовые жалобы
    /// вроде «бесишь» или «ненавижу» сюда не относятся.
    /// </summary>
    public static bool IsSevereInsult(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        foreach (var token in Tokens(text))
        {
            if (SevereExact.Contains(token)) return true;

            foreach (var prefix in SeverePrefixes)
                if (token.StartsWith(prefix, StringComparison.Ordinal))
                    return true;

            foreach (var pattern in SeverePatterns)
                if (pattern.IsMatch(token))
                    return true;
        }

        return false;
    }

    /// <summary>Похоже ли сообщение на извинение перед Фам, а не на отказ или новую грубость.</summary>
    public static bool IsApology(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || IsSevereInsult(text)) return false;

        var normalized = NormalizeText(text);
        if (ApologyRefusalRegex.IsMatch(normalized)) return false;
        return ApologyRegex.IsMatch(normalized);
    }

    /// <summary>
    /// Разбирает очередную реплику милого и двигает театральную эскалацию.
    /// Возвращает действие для интерфейса; никаких файлов не трогает.
    /// </summary>
    public System32GuardAction OnUserMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return System32GuardAction.None;

        var severe = IsSevereInsult(text);

        switch (Stage)
        {
            case System32GuardStage.Idle:
                if (!severe) return System32GuardAction.None;
                Stage = System32GuardStage.Warned;
                return System32GuardAction.Threat;

            case System32GuardStage.Warned:
                // Сначала проверяем новую грубость: «прости, но ты сука» - не извинение.
                if (severe)
                {
                    Stage = System32GuardStage.Countdown;
                    return System32GuardAction.StartCountdown;
                }

                if (IsApology(text))
                {
                    Stage = System32GuardStage.Idle;
                    return System32GuardAction.Forgiven;
                }

                return System32GuardAction.None;

            case System32GuardStage.Countdown:
            case System32GuardStage.Expired:
                if (!severe && IsApology(text))
                {
                    Stage = System32GuardStage.Idle;
                    return System32GuardAction.Forgiven;
                }

                // Пока идёт таймер (или он уже истёк), любая не-извинение реплика
                // не отменяет требований Фам: она снова просит извиниться.
                return System32GuardAction.AwaitApology;

            default:
                return System32GuardAction.None;
        }
    }

    /// <summary>Таймер дошёл до нуля: переводит ожидание в «время вышло, но файлы целы».</summary>
    public bool OnCountdownExpired()
    {
        if (Stage != System32GuardStage.Countdown) return false;
        Stage = System32GuardStage.Expired;
        return true;
    }

    /// <summary>Сброс без извинений (например, милый закрыл окно таймера уже после окончания отсчёта).</summary>
    public void Reset() => Stage = System32GuardStage.Idle;

    private static string NormalizeText(string text)
    {
        var normalized = text.ToLowerInvariant().Replace('ё', 'е');
        return LetterHyphen.Replace(normalized, "$1");
    }

    private static IEnumerable<string> Tokens(string text)
    {
        var normalized = NormalizeText(text);
        foreach (Match match in WordRegex.Matches(normalized))
            yield return StretchedLetter.Replace(match.Value, "$1");
    }
}
