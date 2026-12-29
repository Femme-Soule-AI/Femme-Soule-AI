namespace Companion.Core;

/// <summary>
/// Проверка, позвали ли её по имени. Whisper слышит короткое «фам» по-разному
/// («Фам», «ФАМ», «Фэм», иногда латиницей), поэтому сверяем не строку целиком,
/// а отдельные слова.
/// </summary>
public static class WakeWord
{
    private static readonly string[] Prefixes = { "фам", "фэм", "фем", "fam", "pham" };

    /// <summary>Слово-обращение: короткое (до 6 букв) и начинается как «фам»/«фэм»/«фем».</summary>
    private const int MaxWordLength = 6;

    public static bool IsMatch(string? text) => TrySplit(text, out _);

    /// <summary>
    /// Ищет обращение во фразе. Если после него уже сказан вопрос («Фэм, как ты?»),
    /// возвращает его в <paramref name="request"/> - можно отвечать сразу, не переспрашивая.
    /// </summary>
    public static bool TrySplit(string? text, out string request)
    {
        request = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var start = -1;

        for (var i = 0; i <= text.Length; i++)
        {
            var isLetter = i < text.Length && char.IsLetter(text[i]);

            if (isLetter)
            {
                if (start < 0) start = i;
                continue;
            }

            if (start < 0) continue;

            if (MatchToken(text, start, i))
            {
                request = text[i..]
                    .Trim()
                    .TrimStart(',', '.', '!', '?', '-', '\u2014', '\u2013', ':', ';', ' ', '*', '«', '»', '"', '(', ')')
                    .Trim();

                return true;
            }

            start = -1;
        }

        return false;
    }

    private static bool MatchToken(string text, int start, int end)
    {
        Span<char> word = stackalloc char[32];
        var length = 0;

        for (var i = start; i < end && length < word.Length; i++)
        {
            var c = char.ToLowerInvariant(text[i]);
            if (c == 'ё') c = 'е';
            word[length++] = c;
        }

        if (length < 3 || length > MaxWordLength) return false;

        ReadOnlySpan<char> token = word[..length];

        foreach (var prefix in Prefixes)
        {
            // без MemoryExtensions.StartsWith(string, StringComparison): в .NET Framework 4.6.2 его нет
            if (MatchesPrefix(token, prefix)) return true;
        }

        return false;
    }

    private static bool MatchesPrefix(ReadOnlySpan<char> token, string prefix)
    {
        if (prefix.Length > token.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
        {
            if (token[i] != prefix[i]) return false;
        }

        return true;
    }
}
