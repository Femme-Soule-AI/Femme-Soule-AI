using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;

// Проверка распознавания без микрофона: SpeechProbe <модель> <wav> [язык]
//   SpeechProbe <repo>\src\Companion.App\assets\speech\ggml-small-q5_1.bin test.wav ru

if (args.Length < 2)
{
    Console.WriteLine("SpeechProbe <модель.bin> <файл.wav> [язык=ru]");
    return 1;
}

var modelPath = args[0];
var wavPath = args[1];
var language = args.Length > 2 ? args[2] : "ru";

if (!File.Exists(modelPath)) { Console.Error.WriteLine($"нет модели: {modelPath}"); return 1; }
if (!File.Exists(wavPath)) { Console.Error.WriteLine($"нет файла: {wavPath}"); return 1; }

var samples = ReadWav(wavPath);
Console.WriteLine($"аудио: {samples.Length / 16000.0:F1} с, {samples.Length} сэмплов");

var watch = Stopwatch.StartNew();
using var factory = WhisperFactory.FromPath(modelPath);
Console.WriteLine($"модель загружена за {watch.ElapsedMilliseconds} мс");

using var processor = factory.CreateBuilder()
    .WithLanguage(language)
    .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8))
    .Build();

watch.Restart();

var text = string.Empty;

await foreach (var segment in processor.ProcessAsync(samples))
{
    Console.WriteLine($"  [{segment.Start}..{segment.End}] {segment.Text.Trim()}");
    text += segment.Text;
}

Console.WriteLine($"распознано за {watch.ElapsedMilliseconds} мс ({samples.Length / 16000.0 / (watch.ElapsedMilliseconds / 1000.0):F1}x реального времени)");
Console.WriteLine($"итог: {text.Trim()}");
return 0;

static float[] ReadWav(string path)
{
    using var reader = new AudioFileReader(path);

    var format = reader.WaveFormat;
    Console.WriteLine($"формат файла: {format.SampleRate} Гц, {format.Channels} кан., {format.BitsPerSample} бит");

    // AudioFileReader уже отдаёт float, приводим к 16 кГц моно
    using var resampler = new MediaFoundationResampler(
        new SampleToWaveProvider(reader),
        new WaveFormat(16000, 16, 1));

    var buffer = new byte[4096];
    var samples = new List<float>();

    int read;
    while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
    {
        for (var i = 0; i + 1 < read; i += 2)
            samples.Add(BitConverter.ToInt16(buffer, i) / 32768f);
    }

    return samples.ToArray();
}
