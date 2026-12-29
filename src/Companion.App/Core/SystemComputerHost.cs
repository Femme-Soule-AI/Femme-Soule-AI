using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
#if !NETFRAMEWORK
using Windows.Media.Control;
#endif

namespace Companion.Core;

/// <summary>
/// Настоящее выполнение команд компьютеру: запуск приложений и сайтов, громкость через
/// Core Audio, управление плеером через медиа-центр Windows, рабочий стол, заметки в
/// локальном файле и таймеры/напоминания. Всё остаётся на этом ПК.
/// </summary>
public sealed class SystemComputerHost : IComputerHost, IDisposable
{
    private const byte VkLWin = 0x5B;
    private const uint KeyEventFKeyUp = 0x0002;

    private readonly string _notesPath;
    private readonly Action<string> _notify;
    private readonly Func<Task<ComputerOutcome>> _screenshot;
    private readonly object _notesGate = new();
    private readonly object _timersGate = new();
    private readonly List<System.Threading.Timer> _timers = new();
    private int _disposed;

    /// <param name="notesPath">Куда складывать заметки (рядом с memory.db).</param>
    /// <param name="notify">Кого позвать, когда сработал таймер или напоминание (может прийти с фонового потока).</param>
    /// <param name="screenshot">Снимок экрана: окно Companion на время снимка прячет само окно.</param>
    public SystemComputerHost(string notesPath, Action<string> notify, Func<Task<ComputerOutcome>> screenshot)
    {
        _notesPath = notesPath;
        _notify = notify;
        _screenshot = screenshot;
    }

    // ---------- приложения и сайты ----------

    public Task<ComputerOutcome> OpenAppAsync(string appKey) => Task.Run(() =>
    {
        try
        {
            switch (appKey)
            {
                case "notepad":
                    StartShell("notepad.exe");
                    break;
                case "calc":
                    StartShell("calc.exe");
                    break;
                case "explorer":
                    StartShell("explorer.exe");
                    break;
                case "paint":
                    StartShell("mspaint.exe");
                    break;
                case "word":
                    StartShell("winword.exe");
                    break;
                case "excel":
                    StartShell("excel.exe");
                    break;
                case "taskmgr":
                    StartShell("taskmgr.exe");
                    break;
                case "settings":
                    StartShell("ms-settings:");
                    break;
                case "browser":
                    StartBrowser();
                    break;
                case "steam":
                    StartSteam();
                    break;
                default:
                    return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не знаю такого приложения");
            }

            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            Log($"приложение «{appKey}» не открылось: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "программа не запустилась");
        }
    });

    public Task<ComputerOutcome> OpenUrlAsync(string url) => Task.Run(() =>
    {
        // защита от того, что в хост попал не http(s)-адрес
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "недопустимый адрес");

        try
        {
            StartShell(url);
            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            Log($"сайт «{url}» не открылся: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "браузер не открылся");
        }
    });

    /// <summary>
    /// Открывает файл, ярлык или программу по полному пути из голосового запуска.
    /// Путь приходит только из реестра команд в настройках, которые добавил сам пользователь.
    /// </summary>
    public Task<ComputerOutcome> OpenPathAsync(string fullPath) => Task.Run(() =>
    {
        try
        {
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                return new ComputerOutcome(ComputerOutcomeStatus.Failed, "файл не найден");

            StartShell(fullPath);
            Log($"голосовой запуск: {fullPath}");
            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            Log($"голосовой запуск «{fullPath}» не удался: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не получилось запустить");
        }
    });

    public Task<ComputerOutcome> OpenRandomYoutubeVideoAsync(string topic) => Task.Run(async () =>
    {
        try
        {
            // случайный обзор алкоголя из выдачи YouTube, иначе - запасной поиск по обзорам
            var pick = await YouTubeRandom.PickAlcoholVideoAsync();
            StartShell(pick.Url);
            Log($"случайный обзор алкоголя: {pick.Url} (запрос «{pick.Query}», {(pick.IsVideo ? "ролик" : "поиск")})");
            return new ComputerOutcome(ComputerOutcomeStatus.Done, pick.IsVideo ? "video" : "search");
        }
        catch (Exception ex)
        {
            Log($"обзор алкоголя не открылся: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "браузер не открылся");
        }
    });

    private static void StartShell(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static void StartBrowser()
    {
        foreach (var candidate in BrowserCandidates())
        {
            if (File.Exists(candidate))
            {
                StartShell(candidate);
                return;
            }
        }

        // браузер не нашли по известным путям - открываем стартовую страницу в браузере по умолчанию
        StartShell("https://ya.ru");
    }

    /// <summary>Ищет установленную Steam: путь из реестра (SteamExe/SteamPath) или стандартные папки. null - не нашли.</summary>
    public static string? FindSteamExecutable()
    {
        foreach (var candidate in SteamCandidates())
        {
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static void StartSteam()
    {
        var exe = FindSteamExecutable();
        if (exe is not null)
        {
            StartShell(exe);
            return;
        }

        // путь не нашли, но Steam мог зарегистрировать свой протокол - пусть решает Windows;
        // если Steam не установлена, запуск бросит исключение и Фам честно скажет, что не вышло
        StartShell("steam://open/main");
    }

    private static IEnumerable<string> SteamCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = new (RegistryKey Hive, string SubKey)[]
        {
            (Registry.CurrentUser, @"Software\Valve\Steam"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam"),
            (Registry.LocalMachine, @"SOFTWARE\Valve\Steam")
        };

        foreach (var (hive, subKey) in keys)
        {
            string? exe = null;
            string? folder = null;
            try
            {
                using var key = hive.OpenSubKey(subKey);
                exe = key?.GetValue("SteamExe") as string;
                folder = key?.GetValue("SteamPath") as string;
            }
            catch
            {
                // реестр недоступен - остаются стандартные пути
            }

            var fromExe = CleanSteamExe(exe);
            if (fromExe is not null && seen.Add(fromExe)) yield return fromExe;

            var fromFolder = CleanSteamExe(string.IsNullOrWhiteSpace(folder) ? null : Path.Combine(folder, "steam.exe"));
            if (fromFolder is not null && seen.Add(fromFolder)) yield return fromFolder;
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var root in new[] { programFilesX86, programFiles })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var candidate = CleanSteamExe(Path.Combine(root, "Steam", "steam.exe"));
            if (candidate is not null && seen.Add(candidate)) yield return candidate;
        }
    }

    /// <summary>Принимает только путь к steam.exe (реестр может хранить его с прямыми слэшами и в кавычках).</summary>
    private static string? CleanSteamExe(string? raw)
    {
        var value = (raw ?? "").Trim().Trim('"');
        if (value.Length == 0) return null;

        try
        {
            var full = Path.GetFullPath(value.Replace('/', Path.DirectorySeparatorChar));
            return Path.GetFileName(full).Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> BrowserCandidates()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        if (!string.IsNullOrEmpty(local))
            yield return Path.Combine(local, "Yandex", "Browser", "Application", "browser.exe");
        if (!string.IsNullOrEmpty(programFiles))
            yield return Path.Combine(programFiles, "Yandex", "YandexBrowser", "Application", "browser.exe");
        if (!string.IsNullOrEmpty(programFilesX86))
            yield return Path.Combine(programFilesX86, "Yandex", "YandexBrowser", "Application", "browser.exe");
        if (!string.IsNullOrEmpty(programFiles))
            yield return Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe");
        if (!string.IsNullOrEmpty(programFilesX86))
            yield return Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe");
    }

    // ---------- громкость и звук ----------

    public Task<ComputerOutcome> AdjustVolumeAsync(int deltaPercent) => Task.Run(() =>
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var volume = device.AudioEndpointVolume;

            var current = volume.MasterVolumeLevelScalar;
            var target = Compat.Clamp(current + deltaPercent / 100f, 0f, 1f);
            var muted = volume.Mute;

            if (Math.Abs(target - current) < 0.0005f)
            {
                // на упоре: громче при выключенном звуке - просто возвращаем звук
                if (muted && deltaPercent > 0)
                {
                    volume.Mute = false;
                    return new ComputerOutcome(ComputerOutcomeStatus.Done, Percent(current));
                }

                return new ComputerOutcome(ComputerOutcomeStatus.Already, Percent(current));
            }

            volume.MasterVolumeLevelScalar = target;
            if (muted) volume.Mute = false;
            return new ComputerOutcome(ComputerOutcomeStatus.Done, Percent(volume.MasterVolumeLevelScalar));
        }
        catch (Exception ex)
        {
            Log($"громкость недоступна: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "нет доступного звукового устройства");
        }
    });

    public Task<ComputerOutcome> SetVolumeAsync(int percent) => Task.Run(() =>
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var volume = device.AudioEndpointVolume;

            percent = Compat.Clamp(percent, 0, 100);
            var target = percent / 100f;
            var current = volume.MasterVolumeLevelScalar;
            var muted = volume.Mute;

            if (Math.Abs(target - current) < 0.005f && !muted)
                return new ComputerOutcome(ComputerOutcomeStatus.Already, percent.ToString());

            volume.MasterVolumeLevelScalar = target;
            if (muted) volume.Mute = false;
            return new ComputerOutcome(ComputerOutcomeStatus.Done, percent.ToString());
        }
        catch (Exception ex)
        {
            Log($"громкость недоступна: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "нет доступного звукового устройства");
        }
    });

    public Task<ComputerOutcome> SetMutedAsync(bool muted) => Task.Run(() =>
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var volume = device.AudioEndpointVolume;

            if (volume.Mute == muted)
                return new ComputerOutcome(ComputerOutcomeStatus.Already);

            volume.Mute = muted;
            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            Log($"звук недоступен: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "нет доступного звукового устройства");
        }
    });

    private static string Percent(float scalar) =>
        ((int)Math.Round(Compat.Clamp(scalar, 0f, 1f) * 100)).ToString();

    // ---------- медиа-центр Windows ----------

#if NETFRAMEWORK
    public Task<ComputerOutcome> MediaAsync(MediaControl control) =>
        Task.FromResult(new ComputerOutcome(ComputerOutcomeStatus.Failed, "медиа-центр доступен только в Windows 10 и новее"));

#else
    public Task<ComputerOutcome> MediaAsync(MediaControl control) => Task.Run(async () =>
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager.GetSessions();
            if (sessions is null || sessions.Count == 0)
                return new ComputerOutcome(ComputerOutcomeStatus.Nothing);

            var playing = sessions.FirstOrDefault(IsPlaying);

            bool ok;
            switch (control)
            {
                case MediaControl.Play:
                {
                    if (playing is not null) return new ComputerOutcome(ComputerOutcomeStatus.Already);
                    var target = manager.GetCurrentSession() ?? sessions[0];
                    if (IsPlaying(target)) return new ComputerOutcome(ComputerOutcomeStatus.Already);
                    ok = await target.TryPlayAsync();
                    break;
                }
                case MediaControl.Pause:
                {
                    if (playing is null) return new ComputerOutcome(ComputerOutcomeStatus.Already);
                    ok = await playing.TryPauseAsync();
                    break;
                }
                case MediaControl.Next:
                {
                    var target = playing ?? manager.GetCurrentSession() ?? sessions[0];
                    ok = await target.TrySkipNextAsync();
                    break;
                }
                case MediaControl.Previous:
                {
                    var target = playing ?? manager.GetCurrentSession() ?? sessions[0];
                    ok = await target.TrySkipPreviousAsync();
                    break;
                }
                default:
                    return new ComputerOutcome(ComputerOutcomeStatus.Failed, "неизвестное действие");
            }

            return ok
                ? new ComputerOutcome(ComputerOutcomeStatus.Done)
                : new ComputerOutcome(ComputerOutcomeStatus.Failed, "плеер не слушается");
        }
        catch (Exception ex)
        {
            Log($"медиа-центр недоступен: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "медиа-центр недоступен");
        }
    });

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
#endif

    // ---------- рабочий стол и скриншот ----------

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public Task<ComputerOutcome> ShowDesktopAsync() => Task.Run(() =>
    {
        try
        {
            keybd_event(VkLWin, 0, 0, UIntPtr.Zero);
            keybd_event((byte)'D', 0, 0, UIntPtr.Zero);
            keybd_event((byte)'D', 0, KeyEventFKeyUp, UIntPtr.Zero);
            keybd_event(VkLWin, 0, KeyEventFKeyUp, UIntPtr.Zero);
            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            Log($"свернуть окна не вышло: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не удалось отправить сочетание клавиш");
        }
    });

    public async Task<ComputerOutcome> TakeScreenshotAsync()
    {
        try
        {
            return await _screenshot();
        }
        catch (Exception ex)
        {
            Log($"скриншот не удался: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не удалось снять экран");
        }
    }

    // ---------- заметки ----------

    public Task<ComputerOutcome> AddNoteAsync(string text) => Task.Run(() =>
    {
        try
        {
            var clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (clean.Length == 0) return new ComputerOutcome(ComputerOutcomeStatus.Nothing);

            lock (_notesGate)
            {
                var dir = Path.GetDirectoryName(_notesPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(_notesPath, clean + Environment.NewLine, new UTF8Encoding(false));
            }

            return new ComputerOutcome(ComputerOutcomeStatus.Done);
        }
        catch (Exception ex)
        {
            Log($"заметка не записалась: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не получилось записать заметку");
        }
    });

    public Task<ComputerOutcome> ReadNotesAsync() => Task.Run(() =>
    {
        try
        {
            lock (_notesGate)
            {
                if (!File.Exists(_notesPath)) return new ComputerOutcome(ComputerOutcomeStatus.Nothing);

                var lines = File.ReadAllLines(_notesPath, Encoding.UTF8)
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0)
                    .ToList();

                if (lines.Count == 0) return new ComputerOutcome(ComputerOutcomeStatus.Nothing);

                var recent = lines.Skip(Math.Max(0, lines.Count - 6)).Select(line => line.TrimEnd('.', '!', '?', ';'));
                return new ComputerOutcome(ComputerOutcomeStatus.Done, string.Join("; ", recent) + ".");
            }
        }
        catch (Exception ex)
        {
            Log($"заметки не прочитались: {ex.Message}");
            return new ComputerOutcome(ComputerOutcomeStatus.Failed, "не получилось прочитать заметки");
        }
    });

    // ---------- таймеры и напоминания ----------

    public Task<ComputerOutcome> ScheduleReminderAsync(ComputerCommand command, DateTime now)
    {
        if (Volatile.Read(ref _disposed) == 1)
            return Task.FromResult(new ComputerOutcome(ComputerOutcomeStatus.Failed, "программа уже закрывается"));

        var delay = command.Duration;
        if (command.At is { } at && at > now) delay = at - now;
        if (delay <= TimeSpan.Zero) delay = TimeSpan.FromSeconds(1);
        if (delay > TimeSpan.FromDays(1)) delay = TimeSpan.FromDays(1);

        var message = ComputerCommands.NotificationText(command);

        System.Threading.Timer? timer = null;
        timer = new System.Threading.Timer(_ =>
        {
            lock (_timersGate) _timers.Remove(timer!);
            timer?.Dispose();
            if (Volatile.Read(ref _disposed) == 1) return;

            try
            {
                _notify(message);
            }
            catch
            {
                // напоминание не должно ронять приложение
            }
        }, null, delay, Timeout.InfiniteTimeSpan);

        lock (_timersGate)
        {
            if (Volatile.Read(ref _disposed) == 1)
            {
                timer.Dispose();
                return Task.FromResult(new ComputerOutcome(ComputerOutcomeStatus.Failed, "программа уже закрывается"));
            }

            _timers.Add(timer);
        }

        return Task.FromResult(new ComputerOutcome(ComputerOutcomeStatus.Done));
    }

    private static void Log(string message)
    {
        try
        {
            Console.Error.WriteLine($"[computer] {message}");
        }
        catch
        {
            // журнал не должен ломать приложение
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        lock (_timersGate)
        {
            foreach (var timer in _timers) timer.Dispose();
            _timers.Clear();
        }
    }
}
