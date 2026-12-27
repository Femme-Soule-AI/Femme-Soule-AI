namespace Companion.Core;

/// <summary>
/// Бюджет промпта для локальной модели. Ollama с окном 4096 токенов при переполнении молча
/// обрезает начало запроса - вместе с характером Фам, памятью и правилами, - поэтому системный
/// промпт, история и выдержки из интернета собираются так, чтобы помещаться в лимит с запасом.
/// </summary>
public static class PromptBudget
{
    /// <summary>
    /// Сколько токенов промпта считаем безопасным при окне 4096: Ollama обрезает запрос примерно
    /// на 4030 токенах, так что оставляем небольшой запас.
    /// </summary>
    public const int ChatTokens = 3800;

    /// <summary>
    /// Минимальный запас под последние реплики истории: если характер и выдержки из интернета
    /// занимают почти весь бюджет, выдержки и память ужимаются ради этого запаса.
    /// </summary>
    public const int HistoryReserveTokens = 180;

    /// <summary>
    /// Оценка токенов для русского текста в qwen: на практике выходит около 2,3 символа на токен,
    /// берём 2,2 - оценка получается с запасом в большую сторону.
    /// </summary>
    public const double CharsPerToken = 2.2;

    private const int MessageOverheadTokens = 4;

    /// <summary>Сколько примерно токенов занимает текст сообщения.</summary>
    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return (int)Math.Ceiling(text.Length / CharsPerToken) + MessageOverheadTokens;
    }

    /// <summary>Сколько примерно токенов занимает набор сообщений.</summary>
    public static int EstimateTokens(IEnumerable<ChatMessage> messages)
    {
        var total = 0;
        foreach (var message in messages) total += EstimateTokens(message.Content);
        return total;
    }

    /// <summary>
    /// Последние реплики истории, которые помещаются в бюджет (порядок сохраняется: старые раньше).
    /// История не рвётся посередине: если очередная реплика не влезает, более старые тоже не берём.
    /// </summary>
    public static List<ChatMessage> TakeRecent(IReadOnlyList<ChatMessage> history, int budgetTokens)
    {
        var picked = new List<ChatMessage>();
        if (budgetTokens <= 0) return picked;

        var used = 0;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var cost = EstimateTokens(history[i].Content);
            if (used + cost > budgetTokens) break;
            picked.Add(history[i]);
            used += cost;
        }

        picked.Reverse();
        return picked;
    }

    /// <summary>
    /// Ужимает дополнительный системный блок (выдержки из интернета) до бюджета: заголовок и
    /// финальная инструкция сохраняются, а середина - сами выдержки - обрезается по строкам
    /// с многоточием. Если блок и так помещается, возвращается как есть.
    /// </summary>
    public static string FitExtra(string? extra, int maxTokens)
    {
        if (string.IsNullOrWhiteSpace(extra)) return "";
        var text = extra.Trim();
        if (EstimateTokens(text) <= maxTokens) return text;
        if (maxTokens <= MessageOverheadTokens) return "";

        // оценка: ceil(chars / 2.2) + 4 <= maxTokens  =>  chars <= floor((maxTokens - 4) * 2.2)
        var maxChars = (int)Math.Floor((maxTokens - MessageOverheadTokens) * CharsPerToken);
        var lines = text.Split('\n');
        if (lines.Length <= 2)
            return maxChars < 20 ? "" : TrimToChars(text, maxChars);

        var head = lines[0];
        var tail = lines[^1];
        var minimal = head.Length + 1 + tail.Length;
        if (minimal > maxChars) return maxChars < 20 ? "" : TrimToChars(text, maxChars);

        var kept = new List<string>();
        var usedChars = minimal;
        foreach (var line in lines.Skip(1).Take(lines.Length - 2))
        {
            // запас под строку с многоточием
            if (usedChars + line.Length + 1 + 2 > maxChars) break;
            kept.Add(line);
            usedChars += line.Length + 1;
        }

        var result = kept.Count > 0
            ? head + "\n" + string.Join("\n", kept) + "\n…\n" + tail
            : head + "\n" + tail;

        while (result.Length > 24 && EstimateTokens(result) > maxTokens)
            result = result[..^2].TrimEnd() + "…";

        return result;
    }

    private static string TrimToChars(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars].TrimEnd() + "…";

    /// <summary>
    /// Сообщения для модели: система, последние реплики истории в пределах бюджета и, если есть,
    /// блок выдержек из интернета (отдельным системным сообщением после реплики милого).
    /// Выдержки при необходимости ужимаются, чтобы характер и последние реплики уместились в окно.
    /// </summary>
    public static List<ChatMessage> BuildMessages(
        string systemPrompt,
        IReadOnlyList<ChatMessage> history,
        string? extraSystem = null,
        int budgetTokens = ChatTokens)
    {
        var system = systemPrompt ?? "";
        var messages = new List<ChatMessage> { new("system", system) };
        var used = EstimateTokens(system);

        var extra = string.IsNullOrWhiteSpace(extraSystem) ? null : extraSystem.Trim();
        if (extra is not null)
        {
            // под выдержки оставляем хотя бы ~120 токенов, а остаток бронируем под свежие реплики
            var remaining = budgetTokens - used;
            var reserve = Math.Min(HistoryReserveTokens, Math.Max(0, remaining - 120));
            var fit = FitExtra(extra, remaining - reserve);
            extra = fit.Length > 0 ? fit : null;
            if (extra is not null) used += EstimateTokens(extra);
        }

        messages.AddRange(TakeRecent(history, budgetTokens - used));
        if (extra is not null) messages.Add(new ChatMessage("system", extra));

        return messages;
    }
}
