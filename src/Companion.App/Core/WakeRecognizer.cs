namespace Companion.Core;

/// <summary>
/// Распознавание короткой фоновой фразы для слова-обращения «фам».
/// Whisper часто теряет одиночное короткое слово без «воздуха» после него,
/// поэтому в хвост всегда добавляется тишина, а для коротких фраз делается
/// вторая попытка с другим обрамлением.
/// </summary>
public static class WakeRecognizer
{
    public const int SampleRate = 16000;

    /// <summary>
    /// Подсказка-контекст для экспериментов: на практике Whisper с ней иногда переводит
    /// вопрос на английский, поэтому по умолчанию не используется.
    /// </summary>
    public const string WakePrompt = "Фам. Фам, как дела?";

    /// <summary>Обычное обрамление: 0.45 с тишины в хвост, чтобы слово не срезалось.</summary>
    public static float[] Pad(float[] samples, double leadSeconds = 0.0, double tailSeconds = 0.45)
    {
        if (samples.Length == 0) return samples;

        var lead = Math.Max(0, (int)(leadSeconds * SampleRate));
        var tail = Math.Max(0, (int)(tailSeconds * SampleRate));
        var result = new float[lead + samples.Length + tail];
        samples.CopyTo(result, lead);
        return result;
    }

    public static double Seconds(float[] samples) => (double)samples.Length / SampleRate;

    public static float Peak(float[] samples)
    {
        var peak = 0f;
        foreach (var sample in samples)
        {
            var value = Math.Abs(sample);
            if (value > peak) peak = value;
        }
        return peak;
    }

    /// <summary>
    /// Распознаёт фоновую фразу. Сначала с обычным хвостом тишины; если короткая фраза
    /// не совпала с обращением (или распозналась как шум), пробует ещё раз с тишиной
    /// с начала и более длинным хвостом - так одиночное «Фам» не теряется.
    /// </summary>
    public static async Task<string> TranscribeAsync(
        SpeechService speech,
        float[] samples,
        bool usePrompt = false,
        bool retryShort = true)
    {
        if (samples.Length == 0) return string.Empty;

        var first = await speech.TranscribeAsync(
            Pad(samples, 0.0, 0.45),
            usePrompt ? WakePrompt : null).ConfigureAwait(false);

        if (WakeWord.IsMatch(first)) return first;
        if (!retryShort || Seconds(samples) > 2.2)
            return first;

        var second = await speech.TranscribeAsync(Pad(samples, 0.25, 0.85), null).ConfigureAwait(false);
        if (WakeWord.IsMatch(second)) return second;

        // первая попытка ничего не дала или «услышала» субтитры, а вторая - осмысленный текст
        if ((string.IsNullOrWhiteSpace(first) || TranscriptFilter.LooksLikeHallucination(first)) &&
            !string.IsNullOrWhiteSpace(second) && !TranscriptFilter.LooksLikeHallucination(second))
            return second;

        return string.IsNullOrWhiteSpace(first) ? second : first;
    }
}
