namespace Companion.Core;

/// <summary>
/// Общие правила для уровня микрофона: калибровка шума, порог речи и нормализация
/// перед Whisper. Вынесены отдельно, чтобы запись вопроса и фоновое «фам» слышали одинаково.
/// </summary>
public static class AudioLevels
{
    /// <summary>Ниже этого уровня шумом считаем даже полную тишину в цифровом тракте.</summary>
    public const float MinNoiseFloor = 0.0003f;

    /// <summary>Потолок шумового пола при стартовой калибровке: громкая речь в первые доли секунды не должна его задрать.</summary>
    public const float MaxCalibratedFloor = 0.008f;

    /// <summary>Сколько стартовых кусков по 100 мс идут на калибровку шума (и заодно отсекают щелчок при открытии устройства).</summary>
    public const int CalibrationChunks = 3;

    /// <summary>Во сколько раз речь должна превышать шумовой пол.</summary>
    public const float SpeechOverNoise = 3f;

    /// <summary>Порог речи: не ниже абсолютного минимума и не ниже трёх шумовых полов.</summary>
    public static float SpeechThreshold(float noiseFloor, float minSpeech) =>
        Math.Max(minSpeech, noiseFloor * SpeechOverNoise);

    /// <summary>Первый шаг калибровки: минимум из стартовых кусков, зажатый в разумные пределы.</summary>
    public static float CalibrateFloor(float minRms) => Compat.Clamp(minRms, MinNoiseFloor, MaxCalibratedFloor);

    /// <summary>
    /// Шумовой пол: вниз опускаемся быстро (стало тише), вверх - только пока сигнал тихий,
    /// чтобы собственная речь не подняла порог и не «съела» следующую фразу.
    /// </summary>
    public static float AdaptFloor(float floor, float rms, float threshold)
    {
        if (rms < floor) return floor + (rms - floor) * 0.3f;
        if (rms < threshold) return floor + (rms - floor) * 0.02f;
        return floor;
    }

    /// <summary>Уровень 0..1 для полоски в облачке: логарифмичнее линейного, чтобы тихая речь тоже была видна.</summary>
    public static float Level(float rms) =>
        Math.Min(1f, (float)Math.Sqrt(Math.Max(0f, rms) * 20f));

    /// <summary>
    /// Подтягивает тихую запись к нормальной громкости перед Whisper.
    /// Совсем тишину и микровольтный шум не трогает, громкую речь не ослабляет.
    /// </summary>
    public static float[] NormalizeForSpeech(float[] samples)
    {
        if (samples.Length == 0) return samples;

        double sum = 0;
        var peak = 0f;
        foreach (var sample in samples)
        {
            var value = Math.Abs(sample);
            if (value > peak) peak = value;
            sum += sample * sample;
        }

        // ниже этого уровня - цифровая тишина/шум тракта: усиливать нечего, иначе Whisper начнёт слышать голоса в помехах
        if (peak < 0.0005f) return samples;

        var rms = (float)Math.Sqrt(sum / samples.Length);
        if (rms <= 0f) return samples;

        var gain = Math.Min(32f, Math.Min(0.85f / peak, 0.08f / rms));
        if (gain <= 1.02f) return samples;

        var result = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
            result[i] = Compat.Clamp(samples[i] * gain, -0.98f, 0.98f);

        return result;
    }
}
