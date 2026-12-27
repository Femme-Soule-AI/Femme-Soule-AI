using System.IO;
using System.Text.Json;
using NAudio.Vorbis;
using NAudio.Wave;

namespace Companion.Core;

/// <summary>
/// Озвучка готовыми фразами: событие -> набор файлов, играем случайный.
///
/// Файлы лежат в assets/barks. Карту можно задать в barks.json, а можно
/// не задавать: тогда событие берётся из имени файла (click_01.ogg -> click).
/// WAV, MP3 и OGG - OGG важен, потому что звук из Unity-игр обычно в нём.
/// </summary>
public sealed class BarkService : IDisposable
{
    private static readonly string[] Extensions = { ".wav", ".mp3", ".ogg" };

    private readonly Dictionary<string, string[]> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _directory;

    private WaveOutEvent? _output;
    private WaveStream? _stream;
    private string? _lastFile;

    public bool HasAny => _map.Count > 0;

    public float Volume { get; set; } = 0.9f;

    /// <summary>Сейчас звучит её реплика (нужно, чтобы не принимать её за музыку).</summary>
    public bool IsPlaying
    {
        get
        {
            try
            {
                return _output?.PlaybackState == PlaybackState.Playing;
            }
            catch
            {
                return false;
            }
        }
    }

    public BarkService(string directory)
    {
        _directory = directory;
        Load();
    }

    private void Load()
    {
        LoadExplicitMap();
        IndexByFileName();
    }

    private void LoadExplicitMap()
    {
        var path = Path.Combine(_directory, "barks.json");
        if (!File.Exists(path)) return;

        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(path));
            if (map is null) return;

            foreach (var (key, value) in map)
            {
                if (value.Length > 0) _map[key] = value;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[barks] barks.json: {ex.Message}");
        }
    }

    /// <summary>Файлы вида click_01.ogg складываются в событие «click».</summary>
    private void IndexByFileName()
    {
        if (!Directory.Exists(_directory)) return;

        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (!Extensions.Contains(extension)) continue;

            var relative = Path.GetRelativePath(_directory, file).Replace('\\', '/');
            var withoutExtension = Path.GetFileNameWithoutExtension(relative);

            var separator = withoutExtension.IndexOfAny(new[] { '_', '-', ' ', '.' });
            var eventName = separator > 0 ? withoutExtension[..separator] : withoutExtension;

            // папку тоже считаем событием: barks/click/001.ogg
            var folder = Path.GetDirectoryName(relative)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(folder) && folder != ".")
                eventName = folder.Split('/')[0];

            if (!found.TryGetValue(eventName, out var list))
                found[eventName] = list = new List<string>();

            list.Add(relative);
        }

        foreach (var (name, files) in found)
        {
            // явная карта главнее: её не перетираем
            if (_map.ContainsKey(name)) continue;
            _map[name] = files.ToArray();
        }
    }

    /// <summary>
    /// Играет случайный файл события. Возвращает имя сыгранного файла -
    /// по нему можно достать текст реплики для облачка.
    /// </summary>
    public string? Play(string eventName)
    {
        if (!_map.TryGetValue(eventName, out var files) || files.Length == 0) return null;

        var file = files[Random.Shared.Next(files.Length)];

        // подряд одну и ту же фразу не повторяем - слышно как заедание
        if (files.Length > 1 && file == _lastFile)
            file = files[(Array.IndexOf(files, file) + 1) % files.Length];

        _lastFile = file;

        var path = Path.Combine(_directory, file.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) return null;

        try
        {
            Stop();

            _stream = Open(path);

            _output = new WaveOutEvent { Volume = Math.Clamp(Volume, 0f, 1f) };
            _output.Init(_stream);
            _output.Play();

            return file;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[barks] {Path.GetFileName(path)}: {ex.Message}");
            Stop();
            return null;
        }
    }

    private static WaveStream Open(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ogg" => new VorbisWaveReader(path),
            ".mp3" => new Mp3FileReader(path),
            _ => new WaveFileReader(path)
        };

    public void Stop()
    {
        try
        {
            _output?.Stop();
            _output?.Dispose();
            _stream?.Dispose();
        }
        catch
        {
            // устройство могло пропасть - не повод падать
        }
        finally
        {
            _output = null;
            _stream = null;
        }
    }

    public void Dispose() => Stop();
}
