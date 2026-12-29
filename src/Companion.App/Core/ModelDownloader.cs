using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>Снимок прогресса скачивания модели из Ollama для полосы прогресса в настройках.</summary>
public sealed record ModelPullProgress(string Status, long Completed, long Total)
{
    public bool HasTotal => Total > 0;

    public int Percent => Total > 0 ? (int)Compat.Clamp(Completed * 100 / Total, 0, 100) : 0;
}

/// <summary>Итог скачивания модели: успех, отмена или текст ошибки для человека.</summary>
public sealed record ModelPullResult(bool Success, bool Cancelled, string Detail)
{
    public static ModelPullResult Ok(string detail = "success") => new(true, false, detail);
    public static ModelPullResult Canceled() => new(false, true, "Скачивание отменено.");
    public static ModelPullResult Fail(string detail) => new(false, false, detail);
}

/// <summary>
/// Разбирает вывод «ollama pull» в обоих видах: JSON-строки прогресса (stdout новых версий) и
/// текстовые строки прогресса с ANSI-кодами и спиннером (stderr этого CLI). Completed/Total
/// суммируются по разным слоям, чтобы полоса не прыгала назад, когда слоёв несколько.
/// Чистая логика без процессов - проверяется тестами.
/// </summary>
public sealed class ModelPullParser
{
    private static readonly Regex AnsiCsi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex AnsiOther = new(@"\x1B[@-_]", RegexOptions.Compiled);

    // «pulling c5396e06af29: 100% ▕████▏ 397 MB» или «pulling 96c4:  45% ▕██░░▏ 1.8 GB/ 4.0 GB  10 MB/s»
    private static readonly Regex LayerText = new(@"^pulling\s+(?<id>\S+?):\s+(?<pct>\d{1,3})\s*%", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SizesText = new(@"(?<done>\d+(?:[.,]\d+)?)\s*(?<doneUnit>[KMGT]?B)\s*/\s*(?<total>\d+(?:[.,]\d+)?)\s*(?<totalUnit>[KMGT]?B)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly Dictionary<string, long> _completed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _total = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hasBytes = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _pending = new();

    public string Status { get; private set; } = "";
    public string? Error { get; private set; }
    public bool IsSuccess { get; private set; }
    public long Completed => _completed.Values.Sum();
    public long Total => _total.Values.Sum();

    public ModelPullProgress Snapshot() => new(Status, Completed, Total);

    /// <summary>
    /// Принимает очередную порцию вывода (stdout или stderr) как есть - с ANSI-кодами, \r, \n
    /// и разрывами посреди строки. Незаконченная строка ждёт следующей порции или Flush().
    /// </summary>
    public void ApplyChunk(string? chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;
        _pending.Append(chunk);
        Drain(flush: false);
    }

    /// <summary>Обработать остаток буфера после конца вывода процесса.</summary>
    public void Flush() => Drain(flush: true);

    /// <summary>Одна законченная строка вывода (без хвоста буфера).</summary>
    public void ApplyLine(string? line)
    {
        var text = Clean(line);
        if (text.Length == 0) return;

        if (text.StartsWith("{", StringComparison.Ordinal) && TryApplyJson(text)) return;

        if (text.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
        {
            var message = text["Error:".Length..].Trim();
            if (message.Length > 0) Error = message;
            return;
        }

        if (text.StartsWith("success", StringComparison.OrdinalIgnoreCase))
        {
            Status = "success";
            IsSuccess = true;
            return;
        }

        if (text.StartsWith("pulling manifest", StringComparison.OrdinalIgnoreCase))
        {
            // stdout и stderr читаются параллельно: запоздавший JSON «pulling manifest» не должен
            // перетирать статус слоёв, которые уже вовсю качаются
            if (_hasBytes.Count == 0) Status = "pulling manifest";
            return;
        }

        var layer = LayerText.Match(text);
        if (layer.Success)
        {
            var shortId = layer.Groups["id"].Value;
            var key = "text:" + shortId.ToLowerInvariant();
            var percent = Compat.Clamp(int.Parse(layer.Groups["pct"].Value, CultureInfo.InvariantCulture), 0, 100);
            Status = "pulling " + shortId;

            var sizes = SizesText.Match(text, layer.Length);
            if (sizes.Success &&
                TryParseBytes(sizes.Groups["done"].Value, sizes.Groups["doneUnit"].Value, out var done) &&
                TryParseBytes(sizes.Groups["total"].Value, sizes.Groups["totalUnit"].Value, out var total) &&
                total > 0)
            {
                _completed[key] = Compat.Clamp(done, 0, total);
                _total[key] = total;
                _hasBytes.Add(key);
            }
            else if (_hasBytes.Contains(key))
            {
                // 100%-я строка в этом CLI печатает только размер без «/total» - сохраняем полный размер слоя
                var knownTotal = _total[key];
                _completed[key] = percent >= 100 ? knownTotal : knownTotal * percent / 100;
            }
            else
            {
                // размеров ещё не было - считаем процент как условные 100 байт слоя
                _completed[key] = percent;
                _total[key] = 100;
            }
            return;
        }

        if (text.StartsWith("verifying", StringComparison.OrdinalIgnoreCase))
        {
            Status = "verifying";
            return;
        }
        if (text.StartsWith("writing manifest", StringComparison.OrdinalIgnoreCase))
        {
            Status = "writing manifest";
            return;
        }
        if (text.StartsWith("removing unused", StringComparison.OrdinalIgnoreCase))
        {
            Status = "removing unused layers";
            return;
        }

        // незнакомая строка: сохраняем как статус, обрезая мусор от спиннера и рамок прогресс-бара
        var status = ShortenStatus(text);
        if (status.Length > 0) Status = status;
    }

    private void Drain(bool flush)
    {
        if (_pending.Length == 0) return;

        var text = _pending.ToString();
        var cut = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];

            if (ch == '\r' || ch == '\n')
            {
                Emit(text, cut, i - cut);
                cut = i + 1;
                continue;
            }

            // ESC[1G и ESC[G - возврат в начало строки: терминал перерисовывает строку заново,
            // для нас это граница между кадрами спиннера/прогресса
            if (ch == '\u001b' && i + 2 < text.Length && text[i + 1] == '[')
            {
                var j = i + 2;
                while (j < text.Length && char.IsDigit(text[j])) j++;
                if (j < text.Length && text[j] == 'G' && (j == i + 2 || (j == i + 3 && text[i + 2] == '1')))
                {
                    Emit(text, cut, i - cut);
                    cut = j + 1;
                    i = j;
                }
            }
        }

        if (flush)
        {
            Emit(text, cut, text.Length - cut);
            _pending.Clear();
        }
        else if (cut > 0)
        {
            _pending.Remove(0, cut);
        }
    }

    private void Emit(string text, int start, int length)
    {
        if (length <= 0) return;
        ApplyLine(text.Substring(start, length));
    }

    private bool TryApplyJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            {
                var message = (error.GetString() ?? "").Trim();
                if (message.Length > 0) Error = message;
                return true;
            }

            var status = root.TryGetProperty("status", out var statusElement) && statusElement.ValueKind == JsonValueKind.String
                ? (statusElement.GetString() ?? "").Trim()
                : "";
            if (status.Length > 0)
            {
                var staleManifest = status.Equals("pulling manifest", StringComparison.OrdinalIgnoreCase) && _hasBytes.Count > 0;
                if (!staleManifest) Status = status;
                if (status.Equals("success", StringComparison.OrdinalIgnoreCase)) IsSuccess = true;
            }

            var digest = root.TryGetProperty("digest", out var digestElement) && digestElement.ValueKind == JsonValueKind.String
                ? (digestElement.GetString() ?? "").Trim().ToLowerInvariant()
                : "";
            if (digest.Length == 0) digest = "json:default";

            var total = ReadLong(root, "total");
            if (total > 0)
            {
                _total[digest] = total;
                _completed[digest] = Compat.Clamp(ReadLong(root, "completed"), 0, total);
                _hasBytes.Add(digest);
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Clean(string? line)
    {
        var text = line ?? "";
        if (text.Length == 0) return "";
        if (text.IndexOf('\u001b') >= 0)
        {
            text = AnsiCsi.Replace(text, "");
            text = AnsiOther.Replace(text, "");
        }
        return text.Replace("\uFEFF", "").Trim();
    }

    private static string ShortenStatus(string text)
    {
        var builder = new StringBuilder();
        foreach (var ch in text)
        {
            if (ch >= '\u2800' && ch <= '\u28FF') break; // шрифт Брайля - кадры спиннера
            if (ch is '▕' or '▏' or '█' or '▓' or '▒' or '░') break; // рамка и заливка полосы
            builder.Append(ch);
        }
        var status = builder.ToString().Trim();
        return status.Length <= 80 ? status : status[..80] + "…";
    }

    private static long ReadLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : 0;

    private static bool TryParseBytes(string number, string unit, out long bytes)
    {
        bytes = 0;
        if (!double.TryParse(number.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
            return false;

        var multiplier = unit.ToUpperInvariant() switch
        {
            "B" => 1d,
            "KB" => 1024d,
            "MB" => 1024d * 1024d,
            "GB" => 1024d * 1024d * 1024d,
            "TB" => 1024d * 1024d * 1024d * 1024d,
            _ => 0d
        };
        if (multiplier <= 0) return false;

        bytes = (long)Math.Round(value * multiplier);
        return true;
    }
}

/// <summary>
/// Скачивание локальных моделей Ollama: проверка, что уже лежит на диске (GET /api/tags),
/// запуск «ollama.exe pull» с прогрессом и отменой. Ничего не удаляет и не трогает чужие процессы.
/// </summary>
public static class ModelDownloader
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan TagsTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Имя модели в одном регистре и с явным тегом: «llama3» и «llama3:latest» - одно и то же.</summary>
    public static string NormalizeName(string? name)
    {
        var id = (name ?? "").Trim().ToLowerInvariant();
        if (id.Length == 0) return "";

        var slash = id.LastIndexOf('/');
        var colon = id.LastIndexOf(':');
        if (colon <= slash) id += ":latest";
        return id;
    }

    public static bool MatchesInstalledName(string? installedName, string? wanted) =>
        NormalizeName(installedName) is { Length: > 0 } normalized && normalized == NormalizeName(wanted);

    public static bool IsInstalled(IEnumerable<string>? installedNames, string? wanted)
    {
        var normalized = NormalizeName(wanted);
        if (normalized.Length == 0 || installedNames is null) return false;
        return installedNames.Any(name => NormalizeName(name) == normalized);
    }

    /// <summary>Имена моделей из ответа /api/tags. null - это не JSON с массивом models.</summary>
    public static IReadOnlyList<string>? ParseInstalledNames(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("models", out var models) ||
                models.ValueKind != JsonValueKind.Array)
                return null;

            var names = new List<string>();
            foreach (var item in models.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = item.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString()
                    : item.TryGetProperty("model", out var modelElement) && modelElement.ValueKind == JsonValueKind.String
                        ? modelElement.GetString()
                        : null;
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name!.Trim());
            }
            return names;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Список моделей из локальной Ollama (GET /api/tags). null - сервер не ответил или ответ не разобран.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> ListInstalledAsync(string? ollamaUrl, CancellationToken ct = default)
    {
        var url = (ollamaUrl ?? "").Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TagsTimeout);
            using var response = await Http.GetAsync(url + "/api/tags", cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return ParseInstalledNames(body);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Запускает «ollama.exe pull &lt;model&gt;» и читает прогресс из stdout и stderr. Отмена убивает
    /// только запущенный нами процесс pull: уже скачанные части Ollama сохранит и продолжит с них.
    /// </summary>
    public static async Task<ModelPullResult> PullAsync(
        string ollamaExe,
        string model,
        IProgress<ModelPullProgress>? progress = null,
        CancellationToken ct = default)
    {
        var id = (model ?? "").Trim();
        if (id.Length == 0) return ModelPullResult.Fail("Не указано имя модели.");
        if (string.IsNullOrWhiteSpace(ollamaExe) || !File.Exists(ollamaExe))
            return ModelPullResult.Fail("ollama.exe не найден. Укажи путь к нему в настройках, раздел «Модель и сервер».");
        if (ct.IsCancellationRequested) return ModelPullResult.Canceled();

        var info = new ProcessStartInfo(ollamaExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(ollamaExe) ?? ""
        };
        info.Arguments = Compat.JoinArguments(new[] { "pull", id });

        using var process = new Process { StartInfo = info };
        try
        {
            if (!process.Start()) return ModelPullResult.Fail("Не удалось запустить ollama.exe.");
        }
        catch (Exception ex)
        {
            return ModelPullResult.Fail("Не удалось запустить ollama.exe: " + ex.Message);
        }

        using var registration = ct.Register(() => Compat.KillTree(process));

        var parser = new ModelPullParser();
        var gate = new object();

        void Feed(string chunk)
        {
            ModelPullProgress snapshot;
            lock (gate)
            {
                parser.ApplyChunk(chunk);
                snapshot = parser.Snapshot();
            }
            progress?.Report(snapshot);
        }

        // читаем оба потока сырыми порциями: строки прогресса могут разделяться не только \n, но и \r и ESC[1G
        var outPump = PumpAsync(process.StandardOutput, Feed);
        var errPump = PumpAsync(process.StandardError, Feed);

        try
        {
            await Compat.WaitForExitAsync(process).ConfigureAwait(false);
            await Task.WhenAll(outPump, errPump).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Compat.KillTree(process);

            return ct.IsCancellationRequested
                ? ModelPullResult.Canceled()
                : ModelPullResult.Fail("Скачивание прервалось: " + ex.Message);
        }

        bool isSuccess;
        string? parserError;
        string parserStatus;
        lock (gate)
        {
            parser.Flush();
            isSuccess = parser.IsSuccess;
            parserError = parser.Error;
            parserStatus = parser.Status;
        }

        if (ct.IsCancellationRequested) return ModelPullResult.Canceled();

        if (process.ExitCode == 0 && parserError is null)
            return ModelPullResult.Ok(isSuccess ? "success" : "Готово");

        var detail = parserError;
        if (string.IsNullOrWhiteSpace(detail)) detail = $"ollama pull завершился с кодом {process.ExitCode}.";
        else if (parserStatus.Length > 0) detail = $"{detail} ({parserStatus})";
        return ModelPullResult.Fail(detail);
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> feed)
    {
        var buffer = new char[1024];
        while (true)
        {
            var read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (read <= 0) break;
            feed(new string(buffer, 0, read));
        }
    }

}

/// <summary>
/// Понятные фразы Фам вместо сырых ошибок модели: когда модели нет в Ollama или у облачного
/// провайдера, когда не пустил ключ или просят подождать. Чистый текст - проверяется тестами.
/// </summary>
public static class ModelErrors
{
    public static string ExplainReplyFailure(string? reply, string? model, string? provider)
    {
        var text = (reply ?? "").Trim();
        var id = (model ?? "").Trim();
        var cloud = string.Equals((provider ?? "").Trim(), "cloud", StringComparison.OrdinalIgnoreCase);

        if (text.Length == 0)
            return "Ой, милый, модель ничего не ответила. Попробуй ещё разок или загляни в настройки модели.";

        var lower = text.ToLowerInvariant();
        var looksNotFound = text.StartsWith("[404]", StringComparison.Ordinal) ||
                            lower.Contains("not found") || lower.Contains("does not exist") ||
                            lower.Contains("pull model manifest");
        if (looksNotFound && id.Length > 0)
        {
            return cloud
                ? $"Облачная модель «{id}» не нашлась у провайдера, милый. Проверь название в настройках, раздел «Модель и сервер»: выбери модель из списка или укажи точное имя."
                : $"В Ollama нет разговорной модели «{id}», милый. Открой настройки, раздел «Модель и сервер»: под списком есть кнопка «Скачать модель» - или скачай вручную: ollama pull {id}";
        }

        if (text.StartsWith("[401]", StringComparison.Ordinal) || text.StartsWith("[403]", StringComparison.Ordinal))
            return "Облачный сервис не пустил запрос, милый: проверь API-ключ в настройках, раздел «Модель и сервер».";
        if (text.StartsWith("[429]", StringComparison.Ordinal))
            return "Облачный сервис просит подождать, милый: слишком много запросов подряд. Попробуй чуть позже.";

        // таймаут и «Нет связи с моделью» уже говорят по-русски
        return text;
    }
}
