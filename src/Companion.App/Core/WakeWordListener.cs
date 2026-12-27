using NAudio.Wave;

namespace Companion.Core;

/// <summary>
/// Фоновое прослушивание микрофона ради короткого слова-обращения («фам»).
/// Речь не распознаёт: режет поток по громкости на короткие фразы и отдаёт их наружу,
/// а Whisper уже решает, позвали её или просто рядом разговаривают.
/// Пока идёт запись вопроса или ответ, слушатель выключается.
/// </summary>
public sealed class WakeWordListener : IDisposable
{
    private const int SampleRate = 16000;

    /// <summary>Абсолютный минимум громкости для фразы: ниже считаем, что микрофон молчит.</summary>
    private const float MinSpeechRms = 0.003f;

    /// <summary>Сколько первых кусков по 100 мс пропустить: щелчок при открытии устройства.</summary>
    private const int WarmupChunks = 1;

    /// <summary>Сколько кусков подряд считаем «микрофон молчит» (15 с при буфере 100 мс).</summary>
    private const int SilentChunks = 150;

    /// <summary>Если максимальный RMS за 15 с ниже этого - микрофон почти не слышит.</summary>
    private const float SilentMaxRms = 0.0005f;

    /// <summary>Хвост тишины перед фразой: без него срезается первый согласный («ф»).</summary>
    private const double PreRollSeconds = 0.40;

    /// <summary>Столько тишины после речи - и фраза считается законченной.</summary>
    private const double EndSilenceSeconds = 0.55;

    /// <summary>
    /// Обращение вместе с вопросом может звучать дольше одиночного слова:
    /// «Фам, что за музыка сейчас играет?» тоже должно успеть попасть в одну фразу.
    /// </summary>
    private const double MaxPhraseSeconds = 6.0;

    private const double MinPhraseSeconds = 0.25;

    /// <summary>Совсем тихий щелчок или шорох не повод гонять Whisper.</summary>
    private const float MinPeak = 0.005f;

    /// <summary>После длинной речи ждём паузу, чтобы не начать новую «фразу» с её середины.</summary>
    private const double RearmQuietSeconds = 0.35;

    private readonly object _sync = new();
    private readonly List<float> _samples = new(SampleRate * 7);
    private readonly Queue<float> _preRoll = new(SampleRate);

    private WaveInEvent? _wave;
    private float _noiseFloor = AudioLevels.MinNoiseFloor;
    private int _warmupLeft;
    private int _calibLeft;
    private float _calibMin;
    private double _quietSeconds;
    private int _lastLoudCount;
    private float _phrasePeak;
    private bool _capturing;
    private bool _waitQuiet;
    private int _chunksSinceStart;
    private float _maxRmsSinceStart;
    private bool _silenceReported;

    /// <summary>Номер устройства WaveIn; -1 - устройство по умолчанию (первое в системе).</summary>
    public int DeviceNumber { get; set; } = -1;

    /// <summary>Текущая оценка шумового пола - для диагностики и живого теста.</summary>
    public float NoiseFloor => _noiseFloor;

    /// <summary>Последний уровень RMS со входа - для диагностики и живого теста.</summary>
    public float LastLevel { get; private set; }

    /// <summary>Максимальный RMS куска с момента запуска (без первого прогревочного) - для диагностики.</summary>
    public float MaxRms => _maxRmsSinceStart;

    /// <summary>Готовая короткая фраза (16 кГц моно). Приходит на аудио-потоке.</summary>
    public event Action<float[]>? PhraseReady;

    /// <summary>
    /// За 15 с после запуска в микрофон не попало ничего громче цифрового шума:
    /// вероятно, он выключен кнопкой mute или выбран не тот разъём/устройство.
    /// </summary>
    public event Action<float, float>? SilentInput;

    public string? Error { get; private set; }

    public bool IsRunning => _wave is not null;

    public bool Start()
    {
        if (_wave is not null) return true;

        try
        {
            lock (_sync)
            {
                _samples.Clear();
                _preRoll.Clear();
            }

            _noiseFloor = AudioLevels.MinNoiseFloor;
            _warmupLeft = WarmupChunks;
            _calibLeft = AudioLevels.CalibrationChunks;
            _calibMin = float.MaxValue;
            _quietSeconds = 0;
            _lastLoudCount = 0;
            _phrasePeak = 0;
            _capturing = false;
            _waitQuiet = false;
            _chunksSinceStart = 0;
            _maxRmsSinceStart = 0;
            _silenceReported = false;
            LastLevel = 0;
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

    public void Stop()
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
                // устройство могли выдернуть
            }

            wave.DataAvailable -= OnDataAvailable;
            wave.RecordingStopped -= OnRecordingStopped;
            wave.Dispose();
        }

        lock (_sync)
        {
            _samples.Clear();
            _preRoll.Clear();
        }

        _capturing = false;
        _waitQuiet = false;
        _quietSeconds = 0;
        _phrasePeak = 0;
        LastLevel = 0;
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

        for (var i = 0; i < count; i++)
        {
            var value = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            buffer[i] = value;
            sum += value * value;
        }

        var rms = (float)Math.Sqrt(sum / count);
        LastLevel = rms;

        // первый кусок после открытия устройства - щелчок/наводка, пропускаем
        if (_warmupLeft > 0)
        {
            _warmupLeft--;
            return;
        }

        var chunkPeak = 0f;
        for (var i = 0; i < count; i++)
        {
            var value = Math.Abs(buffer[i]);
            if (value > chunkPeak) chunkPeak = value;
        }

        _chunksSinceStart++;
        if (rms > _maxRmsSinceStart) _maxRmsSinceStart = rms;

        var silentSignal = false;
        if (!_silenceReported && _chunksSinceStart >= SilentChunks && _maxRmsSinceStart < SilentMaxRms)
        {
            _silenceReported = true;
            silentSignal = true;
        }

        // стартовая калибровка шумового пола: первые 0,3 с считаем фоном
        if (_calibLeft > 0)
        {
            _calibLeft--;
            if (rms < _calibMin) _calibMin = rms;
            _noiseFloor = AudioLevels.CalibrateFloor(_calibMin);

            var calibThreshold = AudioLevels.SpeechThreshold(_noiseFloor, MinSpeechRms);
            if (rms <= calibThreshold)
            {
                lock (_sync) AddPreRoll(buffer);
            }

            if (silentSignal) SilentInput?.Invoke(_maxRmsSinceStart, _noiseFloor);
            return;
        }

        var before = AudioLevels.SpeechThreshold(_noiseFloor, MinSpeechRms);
        _noiseFloor = AudioLevels.AdaptFloor(_noiseFloor, rms, before);

        var threshold = AudioLevels.SpeechThreshold(_noiseFloor, MinSpeechRms);
        var duration = (double)count / SampleRate;
        var loud = rms > threshold;

        float[]? ready = null;

        lock (_sync)
        {
            if (_waitQuiet)
            {
                if (loud)
                {
                    _quietSeconds = 0;
                    _preRoll.Clear();
                }
                else
                {
                    _quietSeconds += duration;
                    if (_quietSeconds >= RearmQuietSeconds)
                    {
                        _waitQuiet = false;
                        _quietSeconds = 0;
                        AddPreRoll(buffer);
                    }
                }
            }
            else if (!_capturing)
            {
                if (!loud)
                {
                    // держим хвост тишины перед будущей фразой
                    AddPreRoll(buffer);
                }
                else
                {
                    _capturing = true;
                    _quietSeconds = 0;
                    _samples.Clear();
                    _samples.AddRange(_preRoll);
                    _preRoll.Clear();
                    _samples.AddRange(buffer);
                    _lastLoudCount = _samples.Count;

                    // пик речи считаем по громкому куску, а не по тишине из pre-roll
                    _phrasePeak = chunkPeak;
                }
            }
            else
            {
                // уже пишем фразу
                _samples.AddRange(buffer);
                if (chunkPeak > _phrasePeak) _phrasePeak = chunkPeak;

                if (loud)
                {
                    _quietSeconds = 0;
                    _lastLoudCount = _samples.Count;
                }
                else
                {
                    _quietSeconds += duration;
                }

                var length = (double)_samples.Count / SampleRate;

                if (_quietSeconds >= EndSilenceSeconds)
                {
                    if (length >= MinPhraseSeconds && length <= MaxPhraseSeconds && _phrasePeak >= MinPeak)
                    {
                        // отрезаем хвост тишины, оставляя немного воздуха
                        var end = Math.Min(_samples.Count, _lastLoudCount + (int)(0.15 * SampleRate));
                        if (end > 0) ready = _samples.GetRange(0, end).ToArray();
                    }

                    _samples.Clear();
                    _capturing = false;
                    _quietSeconds = 0;
                    _phrasePeak = 0;
                }
                else if (length > MaxPhraseSeconds + EndSilenceSeconds)
                {
                    // говорящий не делает пауз: не копим бесконечно и не ловим обрывки его речи
                    _samples.Clear();
                    _capturing = false;
                    _waitQuiet = true;
                    _quietSeconds = 0;
                    _phrasePeak = 0;
                }
            }
        }

        if (silentSignal) SilentInput?.Invoke(_maxRmsSinceStart, _noiseFloor);
        if (ready is not null) PhraseReady?.Invoke(ready);
    }

    private void AddPreRoll(float[] buffer)
    {
        foreach (var v in buffer) _preRoll.Enqueue(v);
        var keep = (int)(PreRollSeconds * SampleRate);
        while (_preRoll.Count > keep) _preRoll.Dequeue();
    }

    public void Dispose() => Stop();
}
