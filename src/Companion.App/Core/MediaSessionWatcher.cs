using System.IO;
#if !NETFRAMEWORK
using Windows.Media.Control;
#endif

namespace Companion.Core;

/// <summary>Что сейчас играет в медиаплеере или браузере (из системного медиа-центра Windows).</summary>
public sealed class MediaInfo
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string App { get; init; } = "";
    public bool IsPlaying { get; init; }

    public bool HasTrack => Title.Length > 0 || Artist.Length > 0;

    /// <summary>
    /// Доверенный музыкальный плеер (Spotify, VLC, Яндекс Музыка и т. п.).
    /// Браузеры, Telegram и неизвестные приложения - нет: там под видом «трека» часто идёт
    /// видео с речью или разговор, и доверять одному названию нельзя.
    /// </summary>
    public bool IsTrustedMusicApp => IsTrustedMusicAppName(App);

    public static bool IsTrustedMusicAppName(string? app) => app switch
    {
        "Spotify" or "VLC" or "Медиаплеер" or "Apple Music" or "Яндекс Музыка" or
        "foobar2000" or "AIMP" or "музыкальный плеер" or "MusicBee" or "Winamp" or "MediaMonkey" => true,
        _ => false
    };

    /// <summary>«Название» - Исполнитель</summary>
    public string Display
    {
        get
        {
            if (Title.Length > 0 && Artist.Length > 0) return $"«{Title}» - {Artist}";
            if (Title.Length > 0) return $"«{Title}»";
            return Artist;
        }
    }

    public string TrackKey => Title + "\u001f" + Artist + "\u001f" + Album + "\u001f" + App;
}

#if NETFRAMEWORK
/// <summary>
/// В Windows 8 / 8.1 системного медиа-центра (GSMTC, Windows 10 1809+) ещё нет:
/// класс-заглушка, чтобы остальное приложение работало без музыки.
/// </summary>
public sealed class MediaSessionWatcher : IDisposable
{
    public event Action<MediaInfo?>? TrackChanged;

    public MediaInfo? Current => null;

    public string? Error => "Медиа-центр Windows 10 в этой системе недоступен.";

    public MediaSessionWatcher()
    {
        _ = TrackChanged;
    }

    public void Refresh()
    {
    }

    public void Dispose()
    {
    }
}
#else
/// <summary>
/// Читает сведения о текущем треке через Global System Media Transport Controls
/// (Windows 10 1809+): название, исполнителя, альбом, приложение-источник и
/// играет ли оно сейчас. Работает с браузерами (Яндекс Музыка, YouTube и т. п.),
/// Spotify, VLC и другими плеерами, которые показывают трек в медиа-центре Windows.
/// </summary>
public sealed class MediaSessionWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly string _logPath = Path.Combine(AppContext.BaseDirectory, "music.log");
    private int _busy;
    private int _disposed;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private MediaInfo? _current;
    private string _lastKey = "";
    private string _lastError = "";

    /// <summary>Сменился трек или статус (играет/пауза). Приходит с фонового потока.</summary>
    public event Action<MediaInfo?>? TrackChanged;

    public MediaInfo? Current
    {
        get { lock (_gate) return _current; }
    }

    public string? Error { get; private set; }

    public MediaSessionWatcher()
    {
        _timer = new Timer(_ => _ = Task.Run(RefreshAsync), null, TimeSpan.FromSeconds(1.2), TimeSpan.FromSeconds(1.5));
    }

    /// <summary>Внеочередное обновление (например, когда заиграла музыка).</summary>
    public void Refresh() => _ = Task.Run(RefreshAsync);

    private async Task RefreshAsync()
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            var manager = _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager.GetSessions();

            // берём текущую сессию; если она на паузе, а в другой что-то играет - выбираем играющую
            var pick = manager.GetCurrentSession();

            if (pick is null)
                pick = sessions.FirstOrDefault(s => IsPlaying(s)) ?? sessions.FirstOrDefault();
            else if (!IsPlaying(pick))
                pick = sessions.FirstOrDefault(s => IsPlaying(s)) ?? pick;

            MediaInfo? info = null;

            if (pick is not null)
            {
                var props = await pick.TryGetMediaPropertiesAsync();
                var title = props?.Title?.Trim() ?? "";
                var artist = props?.Artist?.Trim() ?? "";
                var album = props?.AlbumTitle?.Trim() ?? "";

                if (title.Length > 0 || artist.Length > 0)
                {
                    info = new MediaInfo
                    {
                        Title = title,
                        Artist = artist,
                        Album = album,
                        App = FriendlyApp(pick.SourceAppUserModelId),
                        IsPlaying = IsPlaying(pick)
                    };
                }
            }

            var key = info is null ? "" : info.TrackKey + "\u001f" + (info.IsPlaying ? "1" : "0");

            if (key != _lastKey)
            {
                _lastKey = key;
                lock (_gate) _current = info;

                if (Error is not null)
                {
                    Error = null;
                    _lastError = "";
                }

                TrackChanged?.Invoke(info);
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            if (ex.Message != _lastError)
            {
                _lastError = ex.Message;
                Log($"медиа-центр недоступен: {ex.Message}");
            }
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo()?.PlaybackStatus ==
                   GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch
        {
            return false;
        }
    }

    private static string FriendlyApp(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";

        var lower = id.ToLowerInvariant();

        if (lower.Contains("yandex")) return lower.Contains("music") ? "Яндекс Музыка" : "Яндекс Браузер";
        if (lower.Contains("chrome")) return "Chrome";
        if (lower.Contains("msedge") || lower.Contains("microsoftedge")) return "Edge";
        if (lower.Contains("firefox")) return "Firefox";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("zune") || lower.Contains("mediaplayer") || lower.Contains("wmplayer")) return "Медиаплеер";
        if (lower.Contains("applemusic") || lower.Contains("itunes")) return "Apple Music";
        if (lower.Contains("telegram")) return "Telegram";
        if (lower.Contains("foobar")) return "foobar2000";
        if (lower.Contains("aimp")) return "AIMP";
        if (lower.Contains("musicbee")) return "MusicBee";
        if (lower.Contains("winamp")) return "Winamp";
        if (lower.Contains("mediamonkey")) return "MediaMonkey";
        if (lower.Contains("music")) return "музыкальный плеер";

        var cut = id.Split('!')[0];
        var dot = cut.LastIndexOf('.');
        var name = dot >= 0 && dot + 1 < cut.Length ? cut[(dot + 1)..] : cut;
        var underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];
        return name;
    }

    private void Log(string message)
    {
        try
        {
            var info = new FileInfo(_logPath);
            if (info.Exists && info.Length > 200_000) File.Delete(_logPath);
            File.AppendAllText(_logPath, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // журнал не должен ломать приложение
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _timer.Dispose();
    }
}
#endif
