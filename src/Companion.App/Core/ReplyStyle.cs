using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// Приводит ответ модели к виду, пригодному для облачка: одна строка, без markdown,
/// звёздочек, эмодзи-текстов, списков и случайной подписи «Фам:» в начале.
/// </summary>
public static class ReplyStyle
{
    private static readonly Regex SpeakerPrefix = new(
        @"^\s*(?:\*\*)?\s*Фам(?:\s+Су(?:ль|л))?\s*(?:\*\*)?\s*(?::|\u2014|\u2013|-)\s*(?:\*\*)?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ListPrefix = new(
        @"(?m)^\s{0,3}(?:#{1,6}|[-*+•]|\d+[.)])\s+",
        RegexOptions.Compiled);

    private static readonly Regex TextSmile = new(
        @":\)|:-\)|:\(|:D|;\)|\^_\^|\^\^",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // эмодзи и пиктограммы (диапазоны Unicode), но не «~», «…», «-», ««»»
    private static readonly Regex Emoji = new(
        @"[\u2190-\u21FF\u2300-\u23FF\u2600-\u27BF\u2B00-\u2BFF\uFE0F\u200D]|[\uD83C-\uD83E][\uDC00-\uDFFF]",
        RegexOptions.Compiled);

    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var s = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        s = SpeakerPrefix.Replace(s, "");
        s = ListPrefix.Replace(s, "");
        s = s.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "").Replace("*", "");
        s = TextSmile.Replace(s, "");
        s = Emoji.Replace(s, "");

        // облачко - одна строка: переводы строк и лишние пробелы схлопываем
        s = Regex.Replace(s, @"\s*\n+\s*", " ");
        s = Regex.Replace(s, @"[ \t]{2,}", " ");
        s = Regex.Replace(s, @"\s+([,.!?;:…])", "$1");

        return s.Trim().Trim('"').Trim();
    }
}
