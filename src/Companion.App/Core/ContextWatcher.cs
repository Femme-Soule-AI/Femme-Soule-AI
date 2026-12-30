using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace Companion.Core;

/// <summary>
/// Наблюдает за окружением за компьютером: какое окно активно, сколько
/// пользователь бездействует, который час, громкость системы и (по желанию)
/// погода за окном через wttr.in. Всё это кратко подмешивается в системный
/// промпт, чтобы она понимала, что происходит вокруг, а не жила в вакууме.
/// </summary>
public sealed class ContextWatcher : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetTickCount();

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    private static readonly Dictionary<string, string> FriendlyApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["firefox"] = "Firefox",
        ["browser"] = "браузер",
        ["yandex"] = "Яндекс Браузер",
        ["opera"] = "Opera",
        ["brave"] = "Brave",
        ["code"] = "VS Code",
        ["devenv"] = "Visual Studio",
        ["explorer"] = "Проводник",
        ["telegram"] = "Telegram",
        ["discord"] = "Discord",
        ["steam"] = "Steam",
        ["steamwebhelper"] = "Steam",
        ["winword"] = "Word",
        ["excel"] = "Excel",
        ["powerpnt"] = "PowerPoint",
        ["notepad"] = "Блокнот",
        ["notepad++"] = "Notepad++",
        ["vlc"] = "VLC",
        ["spotify"] = "Spotify",
        ["obs64"] = "OBS",
        ["obs32"] = "OBS",
        ["windowsterminal"] = "терминал",
        ["powershell"] = "PowerShell",
        ["pwsh"] = "PowerShell",
        ["cmd"] = "командная строка",
        ["opencode"] = "OpenCode",
        ["taskmgr"] = "Диспетчер задач",
        ["mspaint"] = "Paint",
        ["photoshop"] = "Photoshop",
        ["kdenlive"] = "Kdenlive",
        ["minecraft"] = "Minecraft",
        ["cs2"] = "Counter-Strike 2",
        ["dota2"] = "Dota 2",
        ["valorant"] = "Valorant",
        ["overwatch"] = "Overwatch",
        ["r5apex"] = "Apex Legends",
        ["fortnite"] = "Fortnite",
        ["gta5"] = "GTA V",
        ["tslgame"] = "PUBG",
        ["leagueclient"] = "League of Legends",
        ["wow"] = "World of Warcraft",
        ["wowclassic"] = "World of Warcraft",
        ["dayz"] = "DayZ",
        ["escapefromtarkov"] = "Escape from Tarkov",
        ["javaw"] = "Java-приложение",
        ["femmesouleai"] = "Femme Soule AI",
        ["companion"] = "Femme Soule AI",
        ["calc"] = "Калькулятор",
        ["snippingtool"] = "Ножницы",
        ["searchhost"] = "Поиск Windows",
        ["applicationframehost"] = "приложение Windows"
    };

    private static readonly string[] Weekdays =
    {
        "воскресенье", "понедельник", "вторник", "среда", "четверг", "пятница", "суббота"
    };

    private static readonly Dictionary<string, string> WeatherRu = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sunny"] = "ясно",
        ["clear"] = "ясно",
        ["partly cloudy"] = "переменная облачность",
        ["cloudy"] = "облачно",
        ["overcast"] = "пасмурно",
        ["mist"] = "дымка",
        ["fog"] = "туман",
        ["freezing fog"] = "ледяной туман",
        ["patchy rain possible"] = "местами возможен дождь",
        ["patchy rain nearby"] = "местами небольшой дождь",
        ["patchy light rain"] = "местами небольшой дождь",
        ["light drizzle"] = "морось",
        ["light rain"] = "небольшой дождь",
        ["moderate rain"] = "умеренный дождь",
        ["heavy rain"] = "сильный дождь",
        ["light rain shower"] = "небольшой ливень",
        ["moderate or heavy rain shower"] = "сильный ливень",
        ["light snow"] = "небольшой снег",
        ["moderate snow"] = "умеренный снег",
        ["heavy snow"] = "сильный снег",
        ["light sleet"] = "небольшой мокрый снег",
        ["thundery outbreaks possible"] = "возможна гроза",
        ["thundery outbreaks in nearby"] = "местами гроза",
        ["blowing snow"] = "позёмка",
        ["ice pellets"] = "ледяная крупа",
        ["patchy snow possible"] = "местами снег",
        ["patchy sleet possible"] = "местами мокрый снег",
        ["patchy light rain with thunder"] = "местами дождь с грозой"
    };

    private readonly object _gate = new();
    private readonly uint _ownPid = (uint)Compat.ProcessId;
    private readonly string _logPath = Path.Combine(AppContext.BaseDirectory, "context.log");
    private readonly Timer _weatherTimer;
    private int _weatherBusy;
    private bool _disposed;

    private string _app = "";
    private string _title = "";
    private string _process = "";
    private double _idleSeconds;
    private double _volume;
    private string? _weather;
    private string _lastLoggedKey = "";

    public bool WeatherEnabled { get; set; } = true;

    public ContextWatcher()
    {
        // первый прогноз - почти сразу, потом раз в полчаса
        _weatherTimer = new Timer(_ => _ = FetchWeatherAsync(), null, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(30));
    }

    /// <summary>Быстрое обновление: активное окно, простой, громкость. Дёшево, можно раз в 5 секунд.</summary>
    public void Refresh()
    {
        if (_disposed) return;

        string app = "";
        string title = "";
        string process = "";

        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero)
            {
                var buffer = new StringBuilder(512);
                GetWindowText(hwnd, buffer, buffer.Capacity);
                GetWindowThreadProcessId(hwnd, out var pid);

                // если она сама сейчас в фокусе (по ней кликнули) - не теряем последнее чужое окно
                if (pid != _ownPid)
                {
                    title = CleanTitle(buffer.ToString());
                    process = ProcessName(pid);
                    app = FriendlyName(process, title);
                }
            }
        }
        catch
        {
            // контекст не должен ломать приложение
        }

        var idle = ReadIdleSeconds();
        var volume = ReadVolume();
        string? logLine = null;

        lock (_gate)
        {
            if (app.Length > 0 || title.Length > 0)
            {
                _app = app;
                _title = title;
                _process = process;
            }

            _idleSeconds = idle;
            _volume = volume;

            if (_app.Length > 0)
            {
                var key = _app + "|" + _title;
                if (key != _lastLoggedKey)
                {
                    _lastLoggedKey = key;
                    logLine = $"{DateTime.Now:HH:mm:ss} окно: {_app}{(_title.Length > 0 ? " - " + _title : "")}";
                }
            }
        }

        if (logLine is not null) Log(logLine);
    }

    public string? Weather
    {
        get { lock (_gate) return _weather; }
    }

    /// <summary>Человеческое имя активного приложения (Chrome, Discord, Steam…) или пусто.</summary>
    public string ActiveApp
    {
        get { lock (_gate) return _app; }
    }

    /// <summary>Заголовок активного окна или пусто.</summary>
    public string ActiveTitle
    {
        get { lock (_gate) return _title; }
    }

    /// <summary>Сколько секунд пользователь не трогал мышь и клавиатуру.</summary>
    public double IdleSeconds
    {
        get { lock (_gate) return _idleSeconds; }
    }

    public string BuildPromptSection()
    {
        string app, title, weather;
        double idle, volume;

        lock (_gate)
        {
            app = _app;
            title = _title;
            weather = _weather ?? "";
            idle = _idleSeconds;
            volume = _volume;
        }

        if (app.Length == 0 && weather.Length == 0) return "";

        var now = DateTime.Now;
        var sb = new StringBuilder();
        sb.AppendLine("Что сейчас происходит вокруг (ты подмечаешь это краем глаза из-за стойки; используй, только если это уместно, и не пересказывай список вслух):");
        sb.AppendLine($"- Сейчас {now:HH:mm}, {Weekdays[(int)now.DayOfWeek]}, {PartOfDay(now.Hour)}.");

        if (app.Length > 0)
        {
            var window = $"- Активное окно: {app}";
            if (title.Length > 0) window += $" - «{title}»";
            sb.AppendLine(window + ".");
        }

        if (idle >= 600)
            sb.AppendLine($"- Пользователя нет за компьютером уже {idle / 60:0} мин.");
        else if (idle >= 90)
            sb.AppendLine($"- Пользователь не двигает мышью уже {idle / 60:0} мин.");
        else
            sb.AppendLine("- Пользователь сейчас за компьютером.");

        sb.AppendLine($"- Громкость системы: {volume * 100:0}%.");

        if (weather.Length > 0)
            sb.AppendLine($"- Погода за окном: {weather}.");

        return sb.ToString().Trim();
    }

    public string ShortState()
    {
        lock (_gate)
        {
            var window = _app.Length > 0 ? _app + (_title.Length > 0 ? " - " + _title : "") : "окно неизвестно";
            return $"окно: {window}; простой {_idleSeconds:0} с; громкость {_volume * 100:0}%" +
                   (_weather is { Length: > 0 } w ? $"; погода: {w}" : "");
        }
    }

    // ---------- погода ----------

    private async Task FetchWeatherAsync()
    {
        if (!WeatherEnabled || _disposed) return;
        if (Interlocked.Exchange(ref _weatherBusy, 1) == 1) return;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://wttr.in/?format=j1&lang=ru");
            request.Headers.TryAddWithoutValidation("User-Agent", "curl/8.0");
            request.Headers.TryAddWithoutValidation("Accept-Language", "ru");

            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                Log($"{DateTime.Now:HH:mm:ss} погода: HTTP {(int)response.StatusCode}");
                return;
            }

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var current = root.GetProperty("current_condition")[0];
            var temp = current.GetProperty("temp_C").GetString() ?? "";
            var feels = current.TryGetProperty("FeelsLikeC", out var feelsEl) ? feelsEl.GetString() : null;
            var humidity = current.TryGetProperty("humidity", out var humEl) ? humEl.GetString() : null;

            var desc = "";
            if (current.TryGetProperty("lang_ru", out var langRu) && langRu.GetArrayLength() > 0)
                desc = langRu[0].GetProperty("value").GetString() ?? "";
            if (desc.Length == 0 && current.TryGetProperty("weatherDesc", out var wd) && wd.GetArrayLength() > 0)
                desc = wd[0].GetProperty("value").GetString() ?? "";
            if (WeatherRu.TryGetValue(desc.Trim(), out var russianDesc)) desc = russianDesc;

            var city = "";
            if (root.TryGetProperty("nearest_area", out var area) && area.GetArrayLength() > 0)
            {
                var first = area[0];
                if (first.TryGetProperty("areaName", out var name) && name.GetArrayLength() > 0)
                    city = name[0].GetProperty("value").GetString() ?? "";
            }

            var parts = new List<string>();
            if (city.Length > 0) parts.Add(city);
            parts.Add($"{temp}°C");
            if (!string.IsNullOrEmpty(feels) && feels != temp) parts.Add($"(ощущается как {feels}°C)");
            if (desc.Length > 0) parts.Add(desc.ToLowerInvariant());
            if (!string.IsNullOrEmpty(humidity)) parts.Add($"влажность {humidity}%");

            var text = string.Join(", ", parts);

            lock (_gate) _weather = text;
            Log($"{DateTime.Now:HH:mm:ss} погода: {text}");
        }
        catch (Exception ex)
        {
            Log($"{DateTime.Now:HH:mm:ss} погода не получена: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _weatherBusy, 0);
        }
    }

    // ---------- железо и окна ----------

    private static string ProcessName(uint pid)
    {
        try
        {
            return Process.GetProcessById((int)pid).ProcessName;
        }
        catch
        {
            return "";
        }
    }

    private static string FriendlyName(string process, string title)
    {
        if (process.Length == 0) return title.Length > 0 ? "неизвестное окно" : "";

        if (process.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
            (title.Length == 0 || title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase)))
            return "Рабочий стол";

        if (FriendlyApps.TryGetValue(process, out var friendly)) return friendly;

        return char.ToUpperInvariant(process[0]) + process[1..];
    }

    private static string CleanTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";

        var sb = new StringBuilder(title.Length);
        var space = false;
        foreach (var ch in title.Trim())
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(ch);
        }

        var clean = sb.ToString();
        return clean.Length > 90 ? clean[..90].TrimEnd() + "…" : clean;
    }

    private static double ReadIdleSeconds()
    {
        try
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info)) return 0;
            var elapsed = unchecked(GetTickCount() - info.Time);
            return elapsed / 1000.0;
        }
        catch
        {
            return 0;
        }
    }

    private static double ReadVolume()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return device.AudioEndpointVolume.MasterVolumeLevelScalar;
        }
        catch
        {
            return 0;
        }
    }

    private static string PartOfDay(int hour) => hour switch
    {
        >= 5 and < 11 => "утро",
        >= 11 and < 17 => "день",
        >= 17 and < 23 => "вечер",
        _ => "ночь"
    };

    private void Log(string message)
    {
        try
        {
            var info = new FileInfo(_logPath);
            if (info.Exists && info.Length > 200_000) info.Delete();
            File.AppendAllText(_logPath, message + Environment.NewLine);
        }
        catch
        {
            // журнал не должен ломать приложение
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _weatherTimer.Dispose();
    }
}
