using System.IO;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>Одна голосовая команда запуска: фраза и путь к файлу или программе.</summary>
public sealed class VoiceLaunchEntry
{
    public string Phrase { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>
/// Голосовое открытие файлов и программ: по фразе из настроек находит путь в локальном
/// реестре команд и открывает выбранный файл через оболочку Windows. Ничего не запускает,
/// если фраза не указана в настройках.
/// </summary>
public static class VoiceLauncher
{
    private static readonly Regex NonWord = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Слова, которые не влияют на смысл команды: вежливость и частицы.</summary>
    private static readonly HashSet<string> FillerWords = new(StringComparer.Ordinal)
    {
        "пожалуйста", "ка", "же"
    };

    /// <summary>Фраза для хранения и показа: без лишних пробелов по краям и внутри.</summary>
    public static string CleanPhrase(string? value) => Spaces.Replace((value ?? "").Trim(), " ");

    /// <summary>Путь для хранения: без пробелов по краям и без кавычек, если путь вставили в кавычках.</summary>
    public static string CleanPath(string? value)
    {
        var path = (value ?? "").Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            path = path[1..^1].Trim();
        return path;
    }

    /// <summary>
    /// Приводит фразу к виду для сравнения: нижний регистр, «ё» как «е», без знаков препинания,
    /// обращения «фам» в начале, вежливого «пожалуйста» и частиц «ка»/«же».
    /// </summary>
    public static string NormalizePhrase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var lowered = text.Replace('ё', 'е').Replace('Ё', 'Е').ToLowerInvariant();
        var words = NonWord.Replace(lowered, " ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>(words.Length);

        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (i == 0 && word == "фам") continue;
            if (i == 1 && result.Count == 0 && word == "суль") continue;
            if (FillerWords.Contains(word)) continue;
            result.Add(word);
        }

        return string.Join(" ", result);
    }

    /// <summary>Ключ для сравнения фраз: без пробелов, чтобы «доту 2» и «доту2» считались одной фразой.</summary>
    public static string PhraseKey(string? text) => NormalizePhrase(text).Replace(" ", "");

    /// <summary>Ищет команду, чья фраза целиком совпадает со сказанным или написанным.</summary>
    public static bool TryFindMatch(IEnumerable<VoiceLaunchEntry>? entries, string? heard, out VoiceLaunchEntry entry)
    {
        entry = null!;
        if (entries is null) return false;

        var key = PhraseKey(heard);
        if (key.Length == 0) return false;

        foreach (var candidate in entries)
        {
            if (candidate is null) continue;
            var phraseKey = PhraseKey(candidate.Phrase);
            if (phraseKey.Length == 0) continue;

            if (string.Equals(phraseKey, key, StringComparison.Ordinal))
            {
                entry = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Разворачивает путь из настроек: убирает кавычки, переменные окружения и приводит к полному.
    /// Относительные пути не принимаются, чтобы команда не зависела от текущей папки.
    /// </summary>
    public static bool TryResolvePath(string? raw, out string fullPath, out string error)
    {
        fullPath = "";
        error = "";

        var value = CleanPath(raw);
        if (value.Length == 0)
        {
            error = "путь к файлу или программе не указан.";
            return false;
        }

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(value);
            if (!Path.IsPathRooted(expanded))
            {
                error = "нужен полный путь - например, F:\\SteamLibrary\\...\\dota2.exe.";
                return false;
            }

            fullPath = Path.GetFullPath(expanded);
            return true;
        }
        catch
        {
            error = "путь выглядит некорректно.";
            return false;
        }
    }

    /// <summary>Короткое имя файла для ответа Фам.</summary>
    public static string DisplayName(string fullPath)
    {
        var trimmed = (fullPath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var file = Path.GetFileName(trimmed);
        if (file.Length == 0) return "файл";

        var name = File.Exists(fullPath) ? Path.GetFileNameWithoutExtension(file) : file;
        return string.IsNullOrWhiteSpace(name) ? file : name;
    }

    /// <summary>Открывает файл из команды и возвращает реплику Фам для облачка.</summary>
    public static async Task<string> ExecuteAsync(VoiceLaunchEntry entry, Func<string, Task<ComputerOutcome>> openPath)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));
        if (openPath is null) throw new ArgumentNullException(nameof(openPath));

        var phrase = CleanPhrase(entry.Phrase);
        if (!TryResolvePath(entry.Path, out var fullPath, out var pathError))
            return $"Не могу открыть по команде «{phrase}», милый: {pathError} Проверь путь в настройках - раздел «Голосовой запуск».";

        var name = DisplayName(fullPath);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            return $"Не нашла файл «{name}» по пути {fullPath}, милый. Проверь путь в настройках - раздел «Голосовой запуск».";

        try
        {
            var outcome = await openPath(fullPath);
            if (outcome.Status == ComputerOutcomeStatus.Done)
                return $"Открыла «{name}», милый~";
            if (outcome.Status == ComputerOutcomeStatus.Already)
                return $"«{name}» уже открыто, милый~";

            var detail = string.IsNullOrWhiteSpace(outcome.Detail) ? "не получилось запустить" : outcome.Detail;
            return $"Не получилось открыть «{name}», милый: {detail}.";
        }
        catch (Exception ex)
        {
            return $"Не получилось открыть «{name}», милый: {ex.Message}.";
        }
    }
}
