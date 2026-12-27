using System.Text;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// Отсев типичных «галлюцинаций» Whisper на тишине, шуме и музыке:
/// «*Подпишись на канал*», «Спасибо за просмотр», «Продолжение следует» и т. п.
/// Без этого фоновый слушатель принимает шум за речь, а вопрос в пустоту уходит в модель.
/// </summary>
public static class TranscriptFilter
{
    /// <summary>Фразы, которые Whisper часто «слышит» в шуме или музыке (проверяются по вхождению).</summary>
    private static readonly string[] HallucinationParts =
    {
        "подпишись на канал", "подписывайтесь на канал", "не забудьте подписаться", "ставьте лайки",
        "спасибо за просмотр", "благодарю за просмотр", "спасибо за внимание",
        "продолжение следует", "продолжение в следующей", "редактор субтитров", "корректор",
        "субтитры сделал", "субтитры делал", "сделано с помощью", "смотрите на канале",
        "смотрите на видео", "смотрите видео", "dimatorzok", "дима торжок", "www.", "http://",
        "https://", "youtube.com"
    };

    /// <summary>Короткие «пустые» реплики, которые целиком не несут смысла.</summary>
    private static readonly HashSet<string> HallucinationExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "музыка", "аплодисменты", "смех", "смех в зале", "титры", "субтитры", "неразборчиво",
        "переведено", "озвучено", "продолжение следует", "звук", "звуки", "шум", "тишина", "тихо",
        "вздох", "кашель", "свист", "звонок", "сирена", "пение птиц", "фоновая музыка",
        "тихая музыка", "спокойная музыка", "играет музыка", "музыка играет",
        "you", "thank you", "thanks for watching", "thank you for watching", "bye", "bye bye",
        "субтитры сделал dimatorzok"
    };

    private static readonly Regex BracketsOnly = new(
        @"^[\s\*\[\(\)（）【】<>\-\u2013\u2014.,!?:;…«»""'♪♫]+$",
        RegexOptions.Compiled);

    private static readonly Regex NoiseSymbols = new(@"[\[\]\(\)（）【】<>\*♪♫~`]", RegexOptions.Compiled);

    /// <summary>Пустая/небуквенная или типично «галлюцинированная» фраза - не речь пользователя.</summary>
    public static bool LooksLikeHallucination(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;

        var letters = 0;
        foreach (var c in text)
            if (char.IsLetter(c)) letters++;

        if (letters < 2) return true;

        // целиком в скобках или звёздочках - это подпись-«субтитр» вроде «(звук)» или «*музыка*», а не речь
        if (Regex.IsMatch(text, @"^\s*[\(\[\*][^\)\]\*]+[\)\]\*]\s*$")) return true;

        var normalized = Normalize(text);
        if (normalized.Length == 0) return true;

        if (HallucinationExact.Contains(normalized)) return true;

        foreach (var part in HallucinationParts)
        {
            if (normalized.Contains(part, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>Оставляет текст для показа/лога: убирает служебные звёздочки и скобки-пометки.</summary>
    public static string StripMarks(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var stripped = NoiseSymbols.Replace(text, " ");
        stripped = Regex.Replace(stripped, @"\s+", " ").Trim();
        return stripped;
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);

        foreach (var ch in text.ToLowerInvariant())
        {
            if (ch == 'ё')
                sb.Append('е');
            else if (char.IsLetterOrDigit(ch) || ch == '.' || ch == ':' || ch == '/')
                sb.Append(ch);
            else
                sb.Append(' ');
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
