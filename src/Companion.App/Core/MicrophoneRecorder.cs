using NAudio.Wave;

namespace Companion.Core;

/// <summary>
/// Пишет с микрофона в 16 кГц моно - ровно тот формат, который ждёт Whisper.
/// Сам решает, где речь, а где тишина: по уровню громкости относительно шума комнаты.
/// Первые 0,4 с уходят на прогрев устройства и калибровку шумового пола.
/// </summary>
public sealed class MicrophoneRecorder : IDisposable
{
    private const int SampleRate = 16000;

    /// <summary>Абсолютный минимум громкости для речи: ниже считаем, что микрофон молчит.</summary>
    private const float MinSpeechRms = 0.002f;

    /// <summary>Сколько первых кусков по 100 мс пропустить: щелчок при открытии устройства.</summary>
    private const int WarmupChunks = 1;

    private readonly object _sync = new();
    private readonly List<float> _samples = new(SampleRate * 20);

    private WaveInEvent? _wave;
    private float _noiseFloor = AudioLevels.MinNoiseFloor;
    private int _warmupLeft;
    private int _calibLeft;
    private float _calibMin;
    private double _loudSeconds;
    private double _quietSeconds;
    private float _maxRms;
    private float _peak;
    private double _totalSumSq;
    private long _totalSamples;

    /// <summary>Номер устройства WaveIn; -1 - устройство по умолчанию (первое в системе).</summary>
    public int DeviceNumber { get; set; } = -1;

    public bool IsRecording => _wave is not null;

    /// <summary>Сколько секунд уже записано.</summary>
    public double Seconds
    {
        get
        {
            lock (_sync) return (double)_samples.Count / SampleRate;
        }
    }

    /// <summary>Сколько секунд в записи была речь (по уровню громкости).</summary>
    public double LoudSeconds => _loudSeconds;

    /// <summary>Сколько секунд подряд идёт тишина.</summary>
    public double QuietSeconds => _quietSeconds;

    /// <summary>Была ли в записи хоть какая-то речь.</summary>
    public bool HasSpeech => _loudSeconds > 0.2;

    /// <summary>Максимальный RMS одного 100-мс куска за запись - для диагностики «микрофон молчит».</summary>
    public float MaxRms => _maxRms;

    /// <summary>Пиковое значение сэмпла за запись (0..1).</summary>
    public float Peak => _peak;

    /// <summary>Средний RMS записи (0..1).</summary>
    public float AverageRms => _totalSamples > 0 ? (float)Math.Sqrt(_totalSumSq / _totalSamples) : 0f;

    /// <summary>Текущая громкость 0..1 - для индикатора.</summary>
    public float Level { get; private set; }

    /// <summary>Оценка шумового пола - для журнала и тестов.</summary>
    public float NoiseFloor => _noiseFloor;

    public string? Error { get; private set; }

    public bool Start()
    {
        if (IsRecording) return true;

        try
        {
            lock (_sync)
            {
                _samples.Clear();
            }

            _noiseFloor = AudioLevels.MinNoiseFloor;
            _warmupLeft = WarmupChunks;
            _calibLeft = AudioLevels.CalibrationChunks;
            _calibMin = float.MaxValue;
            _loudSeconds = 0;
            _quietSeconds = 0;
            _maxRms = 0;
            _peak = 0;
            _totalSumSq = 0;
            _totalSamples = 0;
            Level = 0;
            Error = null;

            var wave = new WaveInEvent
            {
                WaveFormat = new WaveFormat(SampleRate, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4
            };

            if (DeviceNumber >= 0) wave.DeviceNumber = DeviceNumber;

            wave.DataAvailable += OnDataAvailable;
            wave.RecordingStopped += OnRecordingStopped;
            wave.StartRecording();

            _wave = wave;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _wave = null;
            return false;
        }
    }

    /// <summary>Останавливает запись и отдаёт накопленные сэмплы.</summary>
    public float[] Stop()
    {
        var wave = _wave;
        _wave = null;

        if (wave is not null)
        {
            try
            {
                wave.StopRecording();
            }
            catch
            {
                // устройство могли выдернуть - данные всё равно уже собраны
            }

            wave.DataAvailable -= OnDataAvailable;
            wave.RecordingStopped -= OnRecordingStopped;
            wave.Dispose();
        }

        lock (_sync)
        {
            var result = _samples.ToArray();
            _samples.Clear();
            return result;
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) Error = e.Exception.Message;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var count = e.BytesRecorded / 2;
        if (count == 0) return;

        var buffer = new float[count];
        var sum = 0.0;
        var chunkPeak = 0f;

        for (var i = 0; i < count; i++)
        {
            var value = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            buffer[i] = value;
            sum += value * value;
            var abs = Math.Abs(value);
            if (abs > chunkPeak) chunkPeak = abs;
        }

        var rms = (float)Math.Sqrt(sum / count);
        Level = AudioLevels.Level(rms);

        // первый кусок после открытия устройства - обычно щелчок/наводка, пропускаем
        if (_warmupLeft > 0)
        {
            _warmupLeft--;
            return;
        }

        _maxRms = Math.Max(_maxRms, rms);
        if (chunkPeak > _peak) _peak = chunkPeak;
        _totalSumSq += sum;
        _totalSamples += count;

        // стартовая калибровка: минимум из первых кусков считаем шумом комнаты
        if (_calibLeft > 0)
        {
            _calibLeft--;
            if (rms < _calibMin) _calibMin = rms;
            _noiseFloor = AudioLevels.CalibrateFloor(_calibMin);

            lock (_sync)
            {
                if (_samples.Count < SampleRate * 30) _samples.AddRange(buffer);
            }

            return;
        }

        var before = AudioLevels.SpeechThreshold(_noiseFloor, MinSpeechRms);
        _noiseFloor = AudioLevels.AdaptFloor(_noiseFloor, rms, before);
        var threshold = AudioLevels.SpeechThreshold(_noiseFloor, MinSpeechRms);
        var duration = (double)count / SampleRate;

        if (rms > threshold)
        {
            _loudSeconds += duration;
            _quietSeconds = 0;
        }
        else
        {
            _quietSeconds += duration;
        }

        lock (_sync)
        {
            // потолок на случай, если выключатель забыли: 30 секунд
            if (_samples.Count < SampleRate * 30) _samples.AddRange(buffer);
        }
    }

    public void Dispose() => Stop();
}
