using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Companion.Core;

public readonly record struct ChatMessage(string Role, string Content);

/// <summary>
/// Один код на оба режима: локальный сервер и облако говорят
/// на OpenAI-совместимом /chat/completions.
/// </summary>
public sealed class LlmClient
{
    // Таймаут у каждого запроса свой (через CancellationTokenSource): холодная загрузка моделей
    // с HDD занимает больше минуты, а зависший чат не должен ждать вечно.
    private static readonly HttpClient Http = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan ChatTimeout = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan ImageTimeout = TimeSpan.FromMinutes(7);
    private static readonly TimeSpan PreloadTimeout = TimeSpan.FromMinutes(6);

    // Взгляд на экран должен отвечать за секунды: маленький контекст (хватает с запасом на промпт ~1500
    // токенов и ответ до 120) экономит видеопамять, а короткий лимит генерации не даёт модели «растекаться».
    public const int VisionNumCtx = 2048;
    public const int VisionNumPredict = 120;
    private const string VisionKeepAlive = "24h";

    private readonly AppSettings _settings;

    public LlmClient(AppSettings settings) => _settings = settings;

    public Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct = default) =>
        ChatAsync(messages, _settings.Temperature, _settings.MaxTokens, ct);

    /// <summary>Тот же запрос, но с явными температурой и лимитом токенов (для служебной выжимки памяти).</summary>
    public async Task<string> ChatAsync(
        IReadOnlyList<ChatMessage> messages,
        double temperature,
        int maxTokens,
        CancellationToken ct = default)
    {
        var url = _settings.BaseUrl.TrimEnd('/') + "/chat/completions";

        var payload = new
        {
            model = _settings.Model,
            temperature,
            max_tokens = maxTokens,
            stream = false,
            messages = Prepare(messages)
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };

        if (!string.IsNullOrWhiteSpace(_settings.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ChatTimeout);

        try
        {
            using var response = await Http.SendAsync(request, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);

            if (!response.IsSuccessStatusCode)
                return $"[{(int)response.StatusCode}] {Shorten(body)}";

            using var document = JsonDocument.Parse(body);
            var content = document.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            return string.IsNullOrWhiteSpace(content) ? "(пустой ответ)" : content!.Trim();
        }
        catch (OperationCanceledException)
        {
            return "Модель не ответила вовремя.";
        }
        catch (Exception ex)
        {
            return ConnectionFailure(ex, _settings.BaseUrl);
        }
    }

    /// <summary>
    /// Понятная ошибка: чаще всего «отверг запрос» значит, что локальная Ollama просто не запущена.
    /// Начало «Нет связи с моделью» важно для распознавания сбоя в приложении.
    /// </summary>
    public static string ConnectionFailure(Exception ex, string url)
    {
        url = (url ?? "").Trim();
        if (url.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("localhost", StringComparison.OrdinalIgnoreCase))
        {
            var where = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Authority : url;
            return $"Нет связи с моделью: локальная Ollama не запущена или не отвечает ({where}). Запусти её и повтори, милый.";
        }

        return $"Нет связи с моделью: {ex.Message}";
    }

    /// <summary>
    /// Спрашивает зрячую модель в локальной Ollama (нативный /api/chat): прикладывает JPEG-снимок
    /// экрана и текстовое задание. Облачный BaseUrl здесь не используется - скриншоты остаются на ПК.
    /// </summary>
    public async Task<string> ChatWithImageAsync(string prompt, byte[] jpeg, string model, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model)) model = _settings.Model;

        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["stream"] = false,
            ["keep_alive"] = VisionKeepAlive,
            ["messages"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["content"] = prompt,
                    ["images"] = new[] { Convert.ToBase64String(jpeg) }
                }
            },
            ["options"] = new Dictionary<string, object>
            {
                ["temperature"] = 0.4,
                ["num_predict"] = VisionNumPredict,
                ["num_ctx"] = VisionNumCtx
            }
        };

        // у гибридных qwen3-vl без суффикса instruct «размышление» выключаем, иначе ответ ждём в разы дольше
        if (IsHybridThinkingModel(model))
            payload["think"] = false;

        var url = _settings.OllamaUrl.TrimEnd('/') + "/api/chat";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ImageTimeout);

        try
        {
            using var response = await Http.SendAsync(request, cts.Token);
            var body = await response.Content.ReadAsStringAsync(cts.Token);

            if (!response.IsSuccessStatusCode)
                return $"[{(int)response.StatusCode}] {Shorten(body)}";

            using var document = JsonDocument.Parse(body);
            var content = document.RootElement
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            return string.IsNullOrWhiteSpace(content) ? "(пустой ответ)" : content!.Trim();
        }
        catch (OperationCanceledException)
        {
            return "Модель не ответила вовремя.";
        }
        catch (Exception ex)
        {
            return ConnectionFailure(ex, _settings.OllamaUrl);
        }
    }

    /// <summary>
    /// Заранее загружает зрячую модель в Ollama с тем же num_ctx, с каким её спрашивает взгляд на экран:
    /// тогда первый взгляд не ждёт загрузки модели (в простое это ~9 с, а под запущенной игрой - намного дольше).
    /// </summary>
    public async Task<bool> PreloadVisionModelAsync(string model, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;

        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["keep_alive"] = VisionKeepAlive,
            ["options"] = new Dictionary<string, object> { ["num_ctx"] = VisionNumCtx }
        };
        if (IsHybridThinkingModel(model))
            payload["think"] = false;

        var url = _settings.OllamaUrl.TrimEnd('/') + "/api/generate";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(PreloadTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
            using var response = await Http.SendAsync(request, cts.Token);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Выгружает модель из памяти Ollama (keep_alive = 0), чтобы освободить видеопамять.
    /// Нужно перед взглядом на экран: текстовая и зрячая модели вместе под запущенной игрой
    /// не помещаются в VRAM, и расчёт уходит на процессор - ответ ждётся минутами.
    /// </summary>
    public async Task UnloadModelAsync(string model, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model)) return;

        var url = _settings.OllamaUrl.TrimEnd('/') + "/api/generate";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new Dictionary<string, object?> { ["model"] = model, ["keep_alive"] = 0 })
            };
            using var response = await Http.SendAsync(request, cts.Token);
        }
        catch
        {
            // выгрузка - не критичный шаг: если Ollama недоступна, сам запрос взгляда вернёт понятную ошибку
        }
    }

    /// <summary>
    /// Загружена ли модель прямо сейчас (GET /api/ps). Нужно, чтобы отличить быстрый ответ
    /// прогретой зрячей модели от её первой холодной загрузки с диска.
    /// </summary>
    public async Task<bool> IsModelLoadedAsync(string model, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;

        var url = _settings.OllamaUrl.TrimEnd('/') + "/api/ps";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await Http.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode) return false;

            var body = await response.Content.ReadAsStringAsync(cts.Token);
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("models", out var models) ||
                models.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var item in models.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var name) &&
                    string.Equals(name.GetString(), model, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (item.TryGetProperty("model", out var modelName) &&
                    string.Equals(modelName.GetString(), model, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Отвечает ли локальная Ollama (GET /api/tags) - с коротким таймаутом.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        var url = _settings.OllamaUrl.TrimEnd('/') + "/api/tags";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await Http.GetAsync(url, cts.Token);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Локальный ли адрес (localhost, 127.0.0.1, ::1) - только для таких имеет смысл поднимать Ollama.</summary>
    public static bool IsLocalAddress(string? url) =>
        Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var uri) && uri.IsLoopback;

    private static bool IsHybridThinkingModel(string model) =>
        model.Contains("qwen3", StringComparison.OrdinalIgnoreCase) &&
        !model.Contains("instruct", StringComparison.OrdinalIgnoreCase);

    private static string Shorten(string text) =>
        text.Length <= 200 ? text : text[..200] + "…";

    /// <summary>
    /// Qwen3 по умолчанию пишет длинную цепочку размышлений - для компаньона это
    /// лишние секунды до ответа. Мягкий выключатель у него - «/no_think» в системном промпте.
    /// </summary>
    private object[] Prepare(IReadOnlyList<ChatMessage> messages)
    {
        var thinking = _settings.Model.Contains("qwen3", StringComparison.OrdinalIgnoreCase);

        return messages
            .Select(m => new
            {
                role = m.Role,
                content = thinking && m.Role == "system" ? m.Content + " /no_think" : m.Content
            })
            .ToArray<object>();
    }
}
