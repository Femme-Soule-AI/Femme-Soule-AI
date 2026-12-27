namespace Companion.Core;

/// <summary>
/// Решает, когда звук с устройства вывода считается музыкой, а когда - речью или игровыми звуками.
/// Раньше хватало двух секунд любой громкости, поэтому разговор в Discord и звуки игры запускали
/// танец. Теперь для старта нужно, чтобы звук не только был громким, но и походил на музыку
/// (устойчивый темп с достаточной уверенностью, живая активность онсетов и тональная структура -
/// см. <see cref="MusicProfile.LooksLikeMusic"/>), причём держался таким пару секунд подряд.
/// Речь с паузами и без устойчивого ритма не накапливает этот счётчик.
/// </summary>
public sealed class MusicGate
{
    /// <summary>Сколько подряд звук должен походить на музыку, если источник неизвестен (браузер, Telegram, игра).</summary>
    public const double StartMusicLikeSeconds = 2.0;

    /// <summary>То же, если Windows сообщает о треке из доверенного музыкального плеера.</summary>
    public const double StartWithTrackSeconds = 1.2;

    /// <summary>Сколько должно молчать, чтобы перестать танцевать.</summary>
    public const double StopAfterSeconds = 2.2;

    /// <summary>Сколько подряд громкий звук может не походить на музыку, чтобы танец остановился (музыка сменилась разговором).</summary>
    public const double StopNonMusicSeconds = 4.0;

    /// <summary>
    /// Сколько времени после смены трека в плеере танец не прерывается, пока анализатор заново
    /// накапливает окно 10 с и устойчивые оценки темпа (первая устойчивая оценка - примерно через 5-6 с).
    /// </summary>
    public const double GraceAfterTrackChangeSeconds = 9.0;

    private double _quietSeconds;
    private double _musicLikeSeconds;
    private double _nonMusicSeconds;
    private double _graceSeconds;

    public bool IsMusic { get; private set; }

    public double MusicLikeSeconds => _musicLikeSeconds;
    public double QuietSeconds => _quietSeconds;
    public double NonMusicSeconds => _nonMusicSeconds;

    public void Reset()
    {
        IsMusic = false;
        _quietSeconds = 0;
        _musicLikeSeconds = 0;
        _nonMusicSeconds = 0;
        _graceSeconds = 0;
    }

    /// <summary>
    /// После сброса анализатора (смена трека) даём несколько секунд, чтобы новый трек снова
    /// набрал устойчивый темп и танец не прервался на полуслове.
    /// </summary>
    public void GrantMusicGrace(double seconds = GraceAfterTrackChangeSeconds)
    {
        _graceSeconds = Math.Max(_graceSeconds, seconds);
        _nonMusicSeconds = 0;
    }

    /// <summary>
    /// Добавляет очередной кусок звука. <paramref name="loud"/> - громче порога,
    /// <paramref name="musicLike"/> - похоже на музыку по ритму и тональности,
    /// <paramref name="knownTrack"/> - медиа-центр Windows знает о треке из доверенного плеера.
    /// Возвращает текущее состояние; <paramref name="changed"/> - было ли переключение.
    /// </summary>
    public bool Update(double seconds, bool loud, bool musicLike, bool knownTrack, out bool changed)
    {
        changed = false;
        if (seconds <= 0 || double.IsNaN(seconds)) return IsMusic;

        if (!IsMusic)
        {
            if (loud && musicLike)
            {
                _quietSeconds = 0;
                _musicLikeSeconds += seconds;
                _nonMusicSeconds = 0;
            }
            else if (loud)
            {
                _quietSeconds = 0;
                _nonMusicSeconds += seconds;
                _musicLikeSeconds = Math.Max(0, _musicLikeSeconds - seconds * 1.5);
            }
            else
            {
                _quietSeconds += seconds;
                _musicLikeSeconds = Math.Max(0, _musicLikeSeconds - seconds * 1.5);
                _nonMusicSeconds = 0;
            }

            var need = knownTrack ? StartWithTrackSeconds : StartMusicLikeSeconds;
            if (_musicLikeSeconds >= need)
            {
                IsMusic = true;
                changed = true;
                _quietSeconds = 0;
                _musicLikeSeconds = 0;
                _nonMusicSeconds = 0;
                _graceSeconds = 0;
            }
        }
        else
        {
            if (loud && musicLike)
            {
                _quietSeconds = 0;
                _nonMusicSeconds = 0;
            }
            else if (loud)
            {
                _quietSeconds = 0;
                if (_graceSeconds > 0)
                {
                    _graceSeconds = Math.Max(0, _graceSeconds - seconds);
                }
                else
                {
                    _nonMusicSeconds += seconds;
                }
            }
            else
            {
                _quietSeconds += seconds;
                _nonMusicSeconds = 0;
                _graceSeconds = Math.Max(0, _graceSeconds - seconds);
            }

            if (_quietSeconds >= StopAfterSeconds || _nonMusicSeconds >= StopNonMusicSeconds)
            {
                IsMusic = false;
                changed = true;
                _quietSeconds = 0;
                _musicLikeSeconds = 0;
                _nonMusicSeconds = 0;
                _graceSeconds = 0;
            }
        }

        return IsMusic;
    }
}
