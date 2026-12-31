using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Companion.Core;

/// <summary>
/// Распознавание речи через whisper.cpp (пакет Whisper.net).
/// Модель грузится один раз и висит в памяти: так ответ на фразу занимает секунды, а не минуты.
/// </summary>
public sealed class SpeechService : IDisposable
{
    private readonly string _modelPath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private WhisperFactory? _factory;

    public SpeechService(string modelPath) => _modelPath = modelPath;

    public bool IsReady => _factory is not null;

    /// <summary>Какой нативный рантайм Whisper загружен: Cpu (AVX2) или CpuNoAvx (SSE2).</summary>
    public string RuntimeName => RuntimeOptions.LoadedLibrary?.ToString() ?? "?";

    /// <summary>Последняя ошибка инициализации - показывается в облачке.</summary>
    public string? Error { get; private set; }

    /// <summary>Готовит модель в фоне. Возвращает false, если модель не нашлась или не поднялась.</summary>
    public async Task<bool> PrepareAsync()
    {
        if (_factory is not null) return true;

        await _gate.WaitAsync().ConfigureAwait(false);

        try
        {
            if (_factory is not null) return true;

            if (!File.Exists(_modelPath))
            {
                Console.Error.WriteLine($"[speech] нет файла модели: {_modelPath}");
                Error = $"нет файла модели {Path.GetFileName(_modelPath)}";
                return false;
            }

            var path = _modelPath;

            _factory = await Task.Run(() => LoadFactory(path)).ConfigureAwait(false);
            Error = null;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _factory = null;
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <param name="prompt">Подсказка Whisper (например, «Фам. Фам, как дела?» для слова-обращения).</param>
    public async Task<string> TranscribeAsync(float[] samples, string? prompt = null)
    {
        if (samples.Length == 0) return string.Empty;

        // тихий микрофон подтягиваем к нормальной громкости, тишину не трогаем
        samples = AudioLevels.NormalizeForSpeech(samples);

        if (!await PrepareAsync().ConfigureAwait(false) || _factory is null)
            return string.Empty;

        // Распознавания идут по очереди: фоновое «это фам?» не должно сталкиваться с вопросом,
        // который записали, пока первое ещё думает.
        await _gate.WaitAsync().ConfigureAwait(false);

        try
        {
            var threads = Compat.Clamp(Environment.ProcessorCount / 2, 2, 8);

            var builder = _factory.CreateBuilder()
                .WithLanguage("ru")
                .WithThreads(threads);

            if (!string.IsNullOrWhiteSpace(prompt)) builder = builder.WithPrompt(prompt);

            using var processor = builder.Build();

            var text = new StringBuilder();

            await foreach (var segment in processor.ProcessAsync(samples).ConfigureAwait(false))
                text.Append(segment.Text);

            return Clean(text.ToString());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Whisper.net передаёт путь к модели в native-код в ANSI-кодировке (CP1251 на русской Windows),
    /// а whisper.cpp ждёт UTF-8. На пути с кириллицей (C:\Users\Имя\...) native-загрузчик падает
    /// с SEHException «External component has thrown an exception». Поэтому для не-ASCII пути берём
    /// короткое DOS-имя 8.3 (только ASCII), а если оно не создано - грузим модель из памяти.
    /// </summary>
    private static WhisperFactory LoadFactory(string path)
    {
        if (IsAscii(path)) return WhisperFactory.FromPath(path);

        var shortPath = GetShortPathName(path);
        if (!string.IsNullOrEmpty(shortPath) && IsAscii(shortPath) && File.Exists(shortPath))
            return WhisperFactory.FromPath(shortPath);

        return WhisperFactory.FromBuffer(File.ReadAllBytes(path));
    }

    private static bool IsAscii(string text)
    {
        foreach (var c in text)
        {
            if (c > 0x7F) return false;
        }
        return true;
    }

    private static string? GetShortPathName(string path)
    {
        try
        {
            var buffer = new StringBuilder(260);
            var length = GetShortPathNameW(path, buffer, (uint)buffer.Capacity);
            if (length == 0) return null;
            if (length >= buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 1);
                length = GetShortPathNameW(path, buffer, (uint)buffer.Capacity);
                if (length == 0 || length >= buffer.Capacity) return null;
            }
            return buffer.ToString();
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);

    /// <summary>Убирает служебные метки вроде [BLANK_AUDIO] и лишние пробелы.</summary>
    private static string Clean(string text)
    {
        var result = text.Trim();

        foreach (var junk in new[] { "[BLANK_AUDIO]", "(silence)", "[ Silence ]", "Продолжение следует..." })
            result = Compat.ReplaceIgnoreCase(result, junk, string.Empty);

        result = result.Replace("  ", " ").Trim();

        // Whisper иногда отвечает по-английски на пустом звуке
        if (result.EndsWith("you", StringComparison.OrdinalIgnoreCase) && result.Length < 8)
            return string.Empty;

        return result;
    }

    public void Dispose()
    {
        _factory?.Dispose();
        _factory = null;
        _gate.Dispose();
    }
}
