using NAudio.Wave;

namespace Companion.Core;

/// <summary>
/// Слушает то, что играет на устройстве вывода (WASAPI loopback), и решает,
/// «играет ли музыка»: звук должен не только быть громким, но и походить на музыку
/// (устойчивый во времени темп с достаточной уверенностью, живая активность онсетов
/// и тональная структура), а не на речь в Discord, гул или шум игры. Решение о старте
/// и остановке принимает <see cref="MusicGate"/>. Короткие щелчки, уведомления,
/// разговоры и собственная озвучка музыкой не считаются.
/// </summary>
public sealed class MusicDetector : IDisposable
{
    /// <summary>Минимальный уровень (RMS), ниже - считаем тишиной, ~ -52 дБ.</summary>
    private const float MinLevel = 0.0025f;

    private readonly object _sync = new();

    private WasapiLoopbackCapture? _capture;
    private System.Threading.Timer? _watchdog;
    private MusicAnalyzer _analyzer = new(48000);
    private readonly MusicGate _gate = new();
    private long _lastDataTicks;
    private float _noiseFloor = 0.0005f;

    /// <summary>Сработает при появлении/исчезновении музыки. Приходит на аудио-потоке.</summary>
    public event Action<bool>? MusicChanged;

    /// <summary>Пока возвращает true, собственные звуки не считаются музыкой (но уже начатый танец не прерывают).</summary>
    public Func<bool>? Ignore { get; set; }

    /// <summary>
    /// Играет ли трек в доверенном музыкальном плеере (Spotify, VLC, Яндекс Музыка…; не браузер и не Telegram).
    /// Это не отменяет проверку звука, но разрешает мягкий порог устойчивости темпа для медленных
    /// вокальных и атмосферных треков и чуть более быстрый старт танца.
    /// </summary>
    public Func<bool>? HasKnownTrackPlaying { get; set; }

    public bool IsMusic
    {
        get { lock (_sync) return _gate.IsMusic; }
    }

    public float LastLevel { get; private set; }

    /// <summary>Характер того, что играет: темп, энергия, бас. Считается по звуку устройства.</summary>
    public MusicProfile Profile
    {
        get
        {
            lock (_sync) return _analyzer.Snapshot();
        }
    }

    /// <summary>Сбросить накопленный анализ (например, при смене трека).</summary>
    public void ResetAnalysis()
    {
        lock (_sync)
        {
            _analyzer.Reset();
            if (_gate.IsMusic) _gate.GrantMusicGrace();
        }
    }

    public string? Error { get; private set; }

    public bool IsRunning => _capture is not null;

    public bool Start()
    {
        if (_capture is not null) return true;

        try
        {
            lock (_sync)
            {
                _noiseFloor = 0.0005f;
                _gate.Reset();
            }

            var capture = new WasapiLoopbackCapture();

            lock (_sync)
            {
                _analyzer = new MusicAnalyzer(capture.WaveFormat.SampleRate);
                _capture = capture;
                _lastDataTicks = Environment.TickCount64;
            }

            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();

            _watchdog = new System.Threading.Timer(OnWatchdog, null, 400, 200);
            Error = null;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _capture = null;
            return false;
        }
    }

    public void Stop()
    {
        var capture = Interlocked.Exchange(ref _capture, null);
        var wasMusic = false;

        var watchdog = Interlocked.Exchange(ref _watchdog, null);
        watchdog?.Dispose();

        if (capture is not null)
        {
            try
            {
                capture.StopRecording();
            }
            catch
            {
                // устройство могли выдернуть
            }

            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            capture.Dispose();
        }

        lock (_sync)
        {
            wasMusic = _gate.IsMusic;
            _gate.Reset();
            _analyzer.Reset();
        }

        if (wasMusic) MusicChanged?.Invoke(false);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) Error = e.Exception.Message;
    }

    private void OnWatchdog(object? state)
    {
        if (_capture is null) return;

        // WASAPI-loopback в тишине либо вообще не присылает пакетов, либо шлёт пустые:
        // тогда «тишину» подкармливаем сами, иначе танец не остановится
        if (Environment.TickCount64 - Interlocked.Read(ref _lastDataTicks) < 350) return;

        Process(0f, 0.2f);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var capture = _capture;
        if (capture is null) return;

        var format = capture.WaveFormat;
        var channels = Math.Max(1, format.Channels);
        var bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample <= 0) return;

        var samples = e.BytesRecorded / bytesPerSample;
        if (samples == 0) return;

        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat && bytesPerSample == 4;
        if (!isFloat && bytesPerSample != 2 && bytesPerSample != 3) return;

        var buffer = e.Buffer;
        var frames = samples / channels;
        if (frames == 0) return;

        var mono = new float[frames];
        double sum = 0;

        for (var f = 0; f < frames; f++)
        {
            double acc = 0;

            for (var ch = 0; ch < channels; ch++)
            {
                var index = f * channels + ch;
                float v;

                if (isFloat)
                {
                    v = BitConverter.ToSingle(buffer, index * 4);
                }
                else if (bytesPerSample == 2)
                {
                    v = BitConverter.ToInt16(buffer, index * 2) / 32768f;
                }
                else
                {
                    var o = index * 3;
                    v = (buffer[o] | (buffer[o + 1] << 8) | ((sbyte)buffer[o + 2] << 16)) / 8388608f;
                }

                acc += v;
            }

            var m = (float)(acc / channels);
            mono[f] = m;
            sum += m * m;
        }

        var rms = (float)Math.Sqrt(sum / frames);
        var seconds = (double)frames / format.SampleRate;

        if (seconds <= 0 || double.IsNaN(seconds)) return;

        // пустые пакеты в тишине не считаем «данными»: иначе сторожевой таймер не сработает
        Interlocked.Exchange(ref _lastDataTicks, Environment.TickCount64);

        MusicAnalyzer analyzer;
        lock (_sync) analyzer = _analyzer;
        analyzer.Feed(mono);

        Process(rms, seconds);
    }

    private void Process(float rms, double seconds)
    {
        bool changed;
        bool nowMusic;

        lock (_sync)
        {
            var threshold = Math.Max(MinLevel, _noiseFloor * 3f);

            // шумовой пол подстраивается только на тихом звуке
            if (rms < _noiseFloor)
                _noiseFloor += (rms - _noiseFloor) * 0.15f;
            else if (rms < threshold)
                _noiseFloor += (rms - _noiseFloor) * 0.01f;

            LastLevel = rms;

            if (!_gate.IsMusic && Ignore?.Invoke() == true)
            {
                // это её собственный голос или ответ - не засчитываем и не портим анализ темпа
                _gate.Reset();
                _analyzer.Reset();
                return;
            }

            var loud = rms > threshold;
            var knownTrack = HasKnownTrackPlaying?.Invoke() == true;
            var musicLike = loud && _analyzer.Snapshot().LooksLikeMusic(knownTrack);

            nowMusic = _gate.Update(seconds, loud, musicLike, knownTrack, out changed);
        }

        if (changed) MusicChanged?.Invoke(nowMusic);
    }

    public void Dispose() => Stop();
}
