using NAudio.Dsp;

namespace Companion.Core;

/// <summary>
/// Характер играющей музыки: темп (BPM), энергия, доля баса и яркость,
/// а также признаки «это действительно музыка, а не речь/гул/шум»:
/// устойчивость темпа во времени, активность онсетов, тональная устойчивость
/// (хрома) и спектральная плоскостность середины.
/// Считается по звуку с устройства вывода, чтобы она не просто «слышала, что
/// что-то играет», а понимала - медленная это мелодия или быстрый энергичный трек.
/// </summary>
public sealed class MusicProfile
{
    /// <summary>Минимальная активность онсетов (средний относительный поток за 10 с): отсекает ровный гул и тон.</summary>
    public const double MinOnsetActivity = 0.007;

    /// <summary>Порог устойчивости хромы: у музыки и речи высокая, у шумовых всплесков низкая.</summary>
    public const double MinChromaStability = 0.55;

    /// <summary>Порог спектральной плоскостности середины (210-2000 Гц): шум и румбл «плоские», музыка - нет.</summary>
    public const double MaxMidFlatness = 0.50;

    public double Bpm { get; init; }
    public double TempoConfidence { get; init; }
    public double Energy { get; init; }
    public double BassRatio { get; init; }
    public double Brightness { get; init; }

    /// <summary>Средний относительный поток спектра (fluxRel) за последние 10 с.</summary>
    public double OnsetActivity { get; init; }

    /// <summary>Устойчивость хромы (тонального рисунка) - медленно сглаженное сходство с накопленной хромой.</summary>
    public double ChromaStability { get; init; }

    /// <summary>Средняя спектральная плоскостность в полосе 210-2000 Гц за последнюю секунду.</summary>
    public double SpectralFlatness { get; init; }

    /// <summary>Темп устойчив: 3 подряд согласные оценки (допуск 4%), каждая с уверенностью ≥ 0.20 и средней ≥ 0.28.</summary>
    public bool TempoStable { get; init; }

    /// <summary>Мягкий порог устойчивости для доверенного музыкального плеера: 4 оценки, ≥ 0.13 каждая, средняя ≥ 0.20.</summary>
    public bool TempoStableRelaxed { get; init; }

    public bool HasBeat => TempoConfidence >= 0.20 && Bpm >= 55 && Bpm <= 200;

    /// <summary>Ритм различим достаточно уверенно, чтобы говорить о музыке, а не о речи.</summary>
    public bool HasReliableBeat => TempoConfidence >= 0.30 && Bpm >= 55 && Bpm <= 200;

    /// <summary>Отчётливый устойчивый ритм (у речи такая уверенность почти не набирается).</summary>
    public bool HasStrongBeat => TempoConfidence >= 0.45 && Bpm >= 55 && Bpm <= 200;

    /// <summary>Есть тональная структура или хотя бы не шумовая середина.</summary>
    public bool HasTone => ChromaStability >= MinChromaStability || SpectralFlatness <= MaxMidFlatness;

    /// <summary>Достаточно ли «музыкальных» признаков без учёта доверия к источнику.</summary>
    public bool HasMusicEvidence => OnsetActivity >= MinOnsetActivity && HasTone;

    /// <summary>
    /// Похоже ли услышанное на музыку, а не на речь, гул или шум.
    /// Нужны одновременно: живая ритмическая активность онсетов, тональная структура
    /// (не шум и не ровный гул) и устойчивый во времени темп с достаточной уверенностью.
    /// Если медиа-центр Windows сообщает о треке из доверенного музыкального плеера
    /// (<paramref name="knownTrack"/>), достаточно мягкого порога устойчивости темпа:
    /// медленные вокальные и атмосферные треки набирают уверенность ниже строгой.
    /// Браузеры, Telegram и неизвестные приложения доверенными не считаются.
    /// </summary>
    public bool LooksLikeMusic(bool knownTrack)
    {
        if (!HasMusicEvidence) return false;
        if (TempoStable) return true;
        return knownTrack && TempoStableRelaxed;
    }

    /// <summary>Быстрый энергичный трек - под него хочется плясать активнее.</summary>
    public bool IsFast => HasBeat ? Bpm >= 122 : Energy >= 0.68;

    /// <summary>Спокойный медленный трек - движения плавнее, позы держатся дольше.</summary>
    public bool IsSlow => HasBeat ? Bpm <= 88 : Energy > 0.01 && Energy <= 0.36;

    public string TempoLabel =>
        !HasBeat ? "без чёткого ритма" :
        Bpm >= 150 ? "очень быстрый" :
        Bpm >= 122 ? "быстрый" :
        Bpm >= 92 ? "умеренный" : "спокойный";

    public string Character
    {
        get
        {
            if (HasBeat)
            {
                if (IsFast)
                    return Energy >= 0.62 ? "энергичный быстрый трек" : "быстрый трек";
                if (IsSlow)
                    return BassRatio >= 0.35 ? "спокойный басовитый трек" : "спокойный размеренный трек";
                return BassRatio >= 0.38 ? "ритмичный басовитый трек" : "ритмичный трек";
            }

            if (Energy >= 0.68)
                return BassRatio >= 0.4 ? "громкая басовитая музыка" : "громкая энергичная музыка";
            if (Energy <= 0.36)
                return "тихая спокойная музыка";
            return BassRatio >= 0.45 ? "басовитая музыка без чёткого ритма" : "музыка без чёткого ритма";
        }
    }

    /// <summary>Грубая метка «настроения» трека для логов и смены танцевального рисунка.</summary>
    public string VibeKey => $"{(IsFast ? "fast" : IsSlow ? "slow" : "mid")}|{(HasBeat ? (int)Math.Round(Bpm / 8.0) * 8 : 0)}";

    /// <summary>Короткое описание для промпта и журнала.</summary>
    public string Describe()
    {
        var tempo = HasBeat
            ? $"около {Bpm:0} BPM ({TempoLabel}, уверенность {TempoConfidence * 100:0}%)"
            : TempoLabel;

        return $"{Character}; темп {tempo}; энергия {Energy * 100:0}%, бас {BassRatio * 100:0}%" +
               (IsFast ? "; быстрый - танцует активнее" : IsSlow ? "; спокойный - танцует плавнее" : "");
    }
}

/// <summary>
/// Лёгкий анализатор звука для <see cref="MusicDetector"/>: FFT-полосы, спектральный
/// поток (onsets), хрома и спектральная плоскостность, а также устойчивость темпа.
/// Работает по моно-потоку 48 кГц и не требует внешних библиотек кроме NAudio.
/// Оценка темпа идёт по окну 10 с каждые 0.5 с (начиная с 4 с истории):
/// у речи и шума уверенность низкая или темп «плавает», у музыки - держится.
/// </summary>
public sealed class MusicAnalyzer
{
    private const int FrameSize = 2048;
    private const int HopSize = 512;
    private const int FftLogN = 11; // 2^11 = 2048
    private const double HistorySeconds = 12.0;

    private const double TempoWindowSeconds = 10.0;
    private const double TempoMinHistorySeconds = 4.0;
    private const double TempoStepSeconds = 0.5;
    private const double ActivitySeconds = 10.0;
    private const double RecentSeconds = 1.0;

    private const double BpmTolerance = 0.04;
    private const int StrictNeed = 3;
    private const double StrictMinConfidence = 0.20;
    private const double StrictAvgConfidence = 0.28;
    private const int RelaxedNeed = 4;
    private const double RelaxedMinConfidence = 0.13;
    private const double RelaxedAvgConfidence = 0.20;
    private const double MinEstimateConfidence = 0.12;

    private const double ChromaEma = 0.06;
    private const double ChromaSimEma = 0.02;

    private readonly object _sync = new();
    private readonly int _sampleRate;
    private readonly double _frameRate;
    private readonly double _binHz;
    private readonly float[] _window = new float[FrameSize];
    private readonly Complex[] _fft = new Complex[FrameSize];
    private readonly float[] _magnitudes = new float[FrameSize / 2 + 1];
    private readonly List<float> _pending = new(FrameSize * 2);
    private readonly List<double> _onsets = new(1200);
    private readonly List<double> _fluxRel = new(1200);
    private readonly List<double> _bpmCandidates = new(6);
    private readonly List<(double Bpm, double Conf)> _tempoHistory = new(8);
    private readonly double[] _chromaSlow = new double[12];
    private readonly Queue<double> _recentChroma = new();
    private readonly Queue<double> _recentFlat = new();

    private double _smoothedRms;
    private double _bassRatio;
    private double _brightness;
    private bool _hasSpectrum;
    private bool _started;
    private double _bpm;
    private double _tempoConfidence;
    private bool _tempoStable;
    private bool _tempoStableRelaxed;
    private int _framesSinceTempoCheck;

    private double _fluxRelSum;
    private bool _hasChroma;
    private double _chromaSimSlow;
    private double _recentChromaSum;
    private double _recentFlatSum;
    private double _chromaStabilityAvg;
    private double _flatMidAvg;

    public MusicAnalyzer(int sampleRate)
    {
        _sampleRate = Math.Max(8000, sampleRate);
        _frameRate = (double)_sampleRate / HopSize;
        _binHz = (double)_sampleRate / FrameSize;

        for (var i = 0; i < FrameSize; i++)
            _window[i] = 0.5f - 0.5f * (float)Math.Cos(2.0 * Math.PI * i / (FrameSize - 1));

        Reset();
    }

    public void Reset()
    {
        lock (_sync)
        {
            _pending.Clear();
            _onsets.Clear();
            _fluxRel.Clear();
            _bpmCandidates.Clear();
            _tempoHistory.Clear();
            Array.Clear(_magnitudes, 0, _magnitudes.Length);
            Array.Clear(_chromaSlow, 0, _chromaSlow.Length);
            _recentChroma.Clear();
            _recentFlat.Clear();
            _smoothedRms = 0;
            _bassRatio = 0;
            _brightness = 0;
            _hasSpectrum = false;
            _started = false;
            _bpm = 0;
            _tempoConfidence = 0;
            _tempoStable = false;
            _tempoStableRelaxed = false;
            _framesSinceTempoCheck = 0;
            _fluxRelSum = 0;
            _hasChroma = false;
            _chromaSimSlow = 0;
            _recentChromaSum = 0;
            _recentFlatSum = 0;
            _chromaStabilityAvg = 0;
            _flatMidAvg = 0;
        }
    }

    /// <summary>Принимает очередной кусок моно-сигнала (float, -1..1).</summary>
    public void Feed(float[] mono)
    {
        if (mono.Length == 0) return;

        lock (_sync)
        {
            _pending.AddRange(mono);

            while (_pending.Count >= FrameSize)
            {
                AnalyzeFrame();
                _pending.RemoveRange(0, HopSize);
            }
        }
    }

    public MusicProfile Snapshot()
    {
        lock (_sync)
        {
            return new MusicProfile
            {
                Bpm = _bpm,
                TempoConfidence = _tempoConfidence,
                Energy = MapEnergy(_smoothedRms),
                BassRatio = _bassRatio,
                Brightness = _brightness,
                OnsetActivity = _fluxRel.Count > 0 ? Math.Max(0, _fluxRelSum / _fluxRel.Count) : 0,
                ChromaStability = _chromaStabilityAvg,
                SpectralFlatness = _flatMidAvg,
                TempoStable = _tempoStable,
                TempoStableRelaxed = _tempoStableRelaxed
            };
        }
    }

    private void AnalyzeFrame()
    {
        var rms = 0.0;
        for (var i = 0; i < FrameSize; i++)
        {
            var sample = _pending[i];
            rms += sample * sample;
            _fft[i].X = sample * _window[i];
            _fft[i].Y = 0;
        }

        rms = Math.Sqrt(rms / FrameSize);

        if (!_started)
        {
            _smoothedRms = rms;
            _started = true;
        }
        else
        {
            _smoothedRms += (rms - _smoothedRms) * 0.06;
        }

        FastFourierTransform.FFT(true, FftLogN, _fft);

        var bassMax = Compat.Clamp((int)Math.Ceiling(180.0 / _binHz), 1, FrameSize / 2 - 1);
        var midMax = Compat.Clamp((int)Math.Ceiling(2000.0 / _binHz), bassMax + 1, FrameSize / 2 - 1);
        var highMax = Compat.Clamp((int)Math.Ceiling(8000.0 / _binHz), midMax + 1, FrameSize / 2 - 1);
        var midStart = Compat.Clamp((int)Math.Ceiling(210.0 / _binHz), 1, midMax);
        var chromaStart = 3; // ~65-70 Гц при 44.1-48 кГц
        var chromaMax = midMax;

        double bassEnergy = 0, midEnergy = 0, highEnergy = 0, flux = 0, fluxRel = 0;
        double midLog = 0, midLin = 0;
        var midCount = 0;
        var curChroma = new double[12];

        for (var b = 1; b <= highMax; b++)
        {
            var mag = (float)Math.Sqrt(_fft[b].X * _fft[b].X + _fft[b].Y * _fft[b].Y);
            var energy = mag * mag;

            if (b <= bassMax) bassEnergy += energy;
            else if (b <= midMax) midEnergy += energy;
            else highEnergy += energy;

            if (_hasSpectrum)
            {
                var diff = mag - _magnitudes[b];
                if (diff > 0)
                {
                    var weight = b <= bassMax ? 1.6 : 1.0;
                    flux += diff * weight;
                    if (mag > _magnitudes[b] * 1.35) fluxRel += diff * weight;
                }
            }

            if (b >= midStart && b <= midMax)
            {
                midLog += Math.Log(mag + 1e-9);
                midLin += mag;
                midCount++;
            }

            if (b >= chromaStart && b <= chromaMax)
            {
                var f = b * _binHz;
                var midi = 69 + 12 * Compat.Log2(f / 440.0);
                var pc = ((int)Math.Round(midi) % 12 + 12) % 12;
                curChroma[pc] += energy;
            }

            _magnitudes[b] = mag;
        }

        var total = bassEnergy + midEnergy + highEnergy + 1e-12;
        var bassRatio = bassEnergy / total;
        var brightness = highEnergy / total;

        if (!_hasSpectrum)
        {
            _bassRatio = bassRatio;
            _brightness = brightness;
            _hasSpectrum = true;
        }
        else
        {
            _bassRatio += (bassRatio - _bassRatio) * 0.04;
            _brightness += (brightness - _brightness) * 0.04;
        }

        // хрома: единичный вектор энергий по 12 полутонам; сравниваем с медленно накопленным профилем
        double norm = 0;
        for (var i = 0; i < 12; i++) norm += curChroma[i] * curChroma[i];
        norm = Math.Sqrt(norm) + 1e-12;
        for (var i = 0; i < 12; i++) curChroma[i] /= norm;

        if (!_hasChroma)
        {
            for (var i = 0; i < 12; i++) _chromaSlow[i] = curChroma[i];
            _hasChroma = true;
            _chromaSimSlow = 1.0;
        }
        else
        {
            double slowNorm = 0, dot = 0;
            for (var i = 0; i < 12; i++)
            {
                _chromaSlow[i] += (curChroma[i] - _chromaSlow[i]) * ChromaEma;
                slowNorm += _chromaSlow[i] * _chromaSlow[i];
                dot += curChroma[i] * _chromaSlow[i];
            }

            var sim = dot / (Math.Sqrt(slowNorm) + 1e-12);
            _chromaSimSlow += (sim - _chromaSimSlow) * ChromaSimEma;
        }

        var flatMid = midCount > 0
            ? Math.Exp(midLog / midCount) / (midLin / midCount + 1e-9)
            : 0;

        var recentCapacity = Math.Max(1, (int)Math.Round(_frameRate * RecentSeconds));
        _recentChroma.Enqueue(_chromaSimSlow);
        _recentChromaSum += _chromaSimSlow;
        if (_recentChroma.Count > recentCapacity) _recentChromaSum -= _recentChroma.Dequeue();
        _chromaStabilityAvg = _recentChromaSum / _recentChroma.Count;

        _recentFlat.Enqueue(flatMid);
        _recentFlatSum += flatMid;
        if (_recentFlat.Count > recentCapacity) _recentFlatSum -= _recentFlat.Dequeue();
        _flatMidAvg = _recentFlatSum / _recentFlat.Count;

        _onsets.Add(flux);
        _fluxRel.Add(fluxRel);
        _fluxRelSum += fluxRel;

        var capacity = (int)(_frameRate * HistorySeconds);
        if (_onsets.Count > capacity)
        {
            var drop = _onsets.Count - capacity;
            _onsets.RemoveRange(0, drop);
            for (var i = 0; i < drop; i++) _fluxRelSum -= _fluxRel[i];
            _fluxRel.RemoveRange(0, drop);
        }

        _framesSinceTempoCheck++;
        var stepFrames = Math.Max(1, (int)Math.Round(_frameRate * TempoStepSeconds));
        var minHistory = (int)Math.Round(_frameRate * TempoMinHistorySeconds);
        if (_framesSinceTempoCheck >= stepFrames && _onsets.Count >= minHistory)
        {
            _framesSinceTempoCheck = 0;
            EstimateTempo();
        }
    }

    private void EstimateTempo()
    {
        var minLag = (int)Math.Floor(60.0 * _frameRate / 190.0); // быстрый край
        var maxLag = (int)Math.Ceiling(60.0 * _frameRate / 55.0);  // медленный край

        var count = Math.Min(_onsets.Count, (int)Math.Round(_frameRate * TempoWindowSeconds));
        if (count < minLag * 2 || count < maxLag + 8)
        {
            RecordInvalidTempo();
            return;
        }

        var offset = _onsets.Count - count;
        var mean = 0.0;
        for (var i = 0; i < count; i++) mean += _onsets[offset + i];
        mean /= count;

        var variance = 0.0;
        for (var i = 0; i < count; i++)
        {
            var d = _onsets[offset + i] - mean;
            variance += d * d;
        }

        variance /= count;
        if (variance < 1e-12)
        {
            RecordInvalidTempo();
            return;
        }

        var lagMax = Math.Min(maxLag, count - minLag - 2);
        if (lagMax <= minLag)
        {
            RecordInvalidTempo();
            return;
        }

        var scores = new double[lagMax + 1];
        var bestLag = 0;
        var bestScore = double.NegativeInfinity;

        for (var lag = minLag; lag <= lagMax; lag++)
        {
            var sum = 0.0;
            for (var i = lag; i < count; i++)
                sum += (_onsets[offset + i] - mean) * (_onsets[offset + i - lag] - mean);

            var score = sum / ((count - lag) * variance);
            scores[lag] = score;

            if (score > bestScore)
            {
                bestScore = score;
                bestLag = lag;
            }
        }

        if (bestLag == 0 || bestScore <= 0)
        {
            RecordInvalidTempo();
            return;
        }

        // автокорреляция любит «половинный» темп: если на половине лага пик почти такой же -
        // значит, настоящий ритм вдвое быстрее (например, 128, а не 64 BPM).
        // Если половина упирается в быстрый край диапазона, но пик там почти такой же - берём край.
        var bpm = 60.0 * _frameRate / bestLag;
        if (bpm < 90)
        {
            var half = bestLag / 2;
            if (half >= minLag && scores[half] >= bestScore * 0.72)
            {
                bestLag = half;
                bestScore = scores[half];
            }
            else if (half < minLag && scores[minLag] >= bestScore * 0.72)
            {
                bestLag = minLag;
                bestScore = scores[minLag];
            }
        }

        // край диапазона (55 или 190-200 BPM) - ненадёжная оценка, у речи как раз бывают такие «пики»
        var boundary = bestLag <= minLag + 1 || bestLag >= lagMax - 1;

        // уточняем лаг параболой по соседним значениям
        var refined = (double)bestLag;
        if (bestLag > minLag && bestLag < lagMax)
        {
            var left = scores[bestLag - 1];
            var right = scores[bestLag + 1];
            var denom = left - 2 * bestScore + right;
            if (Math.Abs(denom) > 1e-9)
                refined = bestLag + 0.5 * (left - right) / denom;
        }

        var estimatedBpm = 60.0 * _frameRate / refined;
        var confidence = Compat.Clamp(bestScore, 0, 1);

        if (estimatedBpm < 55 || estimatedBpm > 200 || confidence < MinEstimateConfidence)
        {
            RecordInvalidTempo();
            return;
        }

        // история оценок: согласованность нескольких подряд (в свёрнутом диапазоне 75-150)
        _tempoHistory.Add((FoldBpm(estimatedBpm), confidence));
        if (_tempoHistory.Count > 8) _tempoHistory.RemoveAt(0);
        _tempoStable = IsStable(StrictNeed, StrictMinConfidence, StrictAvgConfidence, boundary);
        _tempoStableRelaxed = IsStable(RelaxedNeed, RelaxedMinConfidence, RelaxedAvgConfidence, boundary);

        _tempoConfidence = _tempoConfidence > 0
            ? _tempoConfidence * 0.5 + confidence * 0.5
            : confidence;

        _bpmCandidates.Add(estimatedBpm);
        if (_bpmCandidates.Count > 5) _bpmCandidates.RemoveAt(0);

        var sorted = _bpmCandidates.OrderBy(x => x).ToList();
        var median = sorted[sorted.Count / 2];

        if (_bpm <= 0 || Math.Abs(median - _bpm) > 12)
        {
            // резкая смена - скорее всего, сменился трек: начинаем оценку заново
            _bpm = median;
        }
        else
        {
            _bpm = _bpm * 0.55 + median * 0.45;
        }
    }

    private void RecordInvalidTempo()
    {
        _tempoHistory.Add((0, 0));
        if (_tempoHistory.Count > 8) _tempoHistory.RemoveAt(0);
        _tempoStable = false;
        _tempoStableRelaxed = false;
        DecayTempo();
    }

    private bool IsStable(int need, double minConfidence, double avgConfidence, bool boundary)
    {
        if (boundary || _tempoHistory.Count < need) return false;

        var current = _tempoHistory[^1];
        if (current.Bpm <= 0 || current.Conf < minConfidence) return false;

        var sum = current.Conf;
        for (var k = 2; k <= need; k++)
        {
            var previous = _tempoHistory[^k];
            if (previous.Bpm <= 0 || previous.Conf < minConfidence) return false;
            if (Math.Abs(previous.Bpm - current.Bpm) / current.Bpm > BpmTolerance) return false;
            sum += previous.Conf;
        }

        return sum / need >= avgConfidence;
    }

    /// <summary>Свёртка BPM в диапазон 75-150: 70 и 140 - один и тот же ритм.</summary>
    private static double FoldBpm(double bpm)
    {
        if (bpm <= 0) return 0;
        while (bpm < 75) bpm *= 2;
        while (bpm > 150) bpm /= 2;
        return bpm;
    }

    private void DecayTempo()
    {
        _tempoConfidence *= 0.6;
        if (_tempoConfidence < 0.08)
        {
            _tempoConfidence = 0;
            _bpm = 0;
        }
    }

    private static double MapEnergy(double rms)
    {
        if (rms <= 1e-7) return 0;
        var db = 20.0 * Math.Log10(rms);
        return Compat.Clamp((db + 40.0) / 32.0, 0, 1); // -40 дБ → 0, -8 дБ → 1
    }
}
