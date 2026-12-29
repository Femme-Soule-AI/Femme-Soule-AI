using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Companion.Core;

public sealed record CheckersLayout(double[] Cells, double Width, double Height, long Version, DateTime AtUtc)
{
    public static CheckersLayout Empty { get; } = new(Array.Empty<double>(), 0, 0, 0, DateTime.MinValue);
}

public sealed record CheckersMouseReport(double X, double Y, long Seq, DateTime AtUtc)
{
    public static CheckersMouseReport None { get; } = new(0, 0, 0, DateTime.MinValue);
}

/// <summary>
/// Локальный HTTP-сервер только на 127.0.0.1: отдаёт страницу шашек в браузер,
/// принимает клики по клеткам, координаты клеток и движения мыши. Все запросы
/// требуют случайный токен из ссылки; наружу ничего не открывается.
/// </summary>
public sealed class CheckersServer : IDisposable
{
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxBodyBytes = 64 * 1024;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _acceptThread;
    private readonly object _sync = new();
    private readonly CheckersGame _game = new();
    private readonly string _token;
    private readonly byte[] _html;

    private CheckersLayout _layout = CheckersLayout.Empty;
    private CheckersMouseReport _lastMouse = CheckersMouseReport.None;
    private long _layoutVersion;
    private long _mouseSeq;
    private int _disposed;
    private int _hasPage;

    public int Port { get; }
    public string BaseUrl { get; }
    public string PageUrl { get; }
    public string Token => _token;
    public Action<string>? Log { get; set; }

    /// <summary>Страница хоть раз успешно обращалась к этому серверу (токен принят).</summary>
    public bool HasPage => Volatile.Read(ref _hasPage) != 0;

    public CheckersServer()
    {
        _token = Compat.ToHexString(Compat.RandomBytes(12));
        _html = LoadHtml();

        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUrl = $"http://127.0.0.1:{Port}/";
        PageUrl = $"{BaseUrl}?k={_token}";

        _acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = "CheckersServer"
        };
        _acceptThread.Start();
    }

    public bool AssignHumanColor(CheckersColor human)
    {
        lock (_sync) return _game.AssignHumanColor(human);
    }

    public void Reset()
    {
        lock (_sync) _game.Reset();
    }

    public CheckersView GetView()
    {
        lock (_sync) return _game.GetView();
    }

    public CheckersLayout GetLayout()
    {
        lock (_sync) return _layout;
    }

    public CheckersMouseReport GetLastMouse()
    {
        lock (_sync) return _lastMouse;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _cts.Cancel();
        try { _listener.Stop(); } catch { /* уже остановлен */ }
        try { _acceptThread.Join(500); } catch { /* поток фоновый */ }
        _cts.Dispose();
    }

    private static byte[] LoadHtml()
    {
        var assembly = typeof(CheckersServer).Assembly;
        const string resourceName = "Companion.Web.checkers.html";
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Не найден встроенный ресурс {resourceName}");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private void AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception)
            {
                break;
            }

            ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
        }
    }

    private void HandleClient(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 4000;
                client.SendTimeout = 4000;

                using var stream = client.GetStream();
                var request = ReadRequest(stream);
                if (request is null)
                {
                    Send(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Bad Request"));
                    return;
                }

                var (method, path, query, body) = request.Value;

                query.TryGetValue("k", out var token);
                if (!string.Equals(token, _token, StringComparison.Ordinal))
                {
                    Send(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                    return;
                }

                Volatile.Write(ref _hasPage, 1);

                if (path is "/" or "/index.html" or "/checkers")
                {
                    if (method != "GET")
                    {
                        Send(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method Not Allowed"));
                        return;
                    }

                    Send(stream, 200, "OK", "text/html; charset=utf-8", _html);
                    return;
                }

                if (path == "/favicon.ico")
                {
                    SendNoContent(stream);
                    return;
                }

                if (path == "/api/state" && method == "GET")
                {
                    var view = GetView();
                    Send(stream, 200, "OK", "application/json; charset=utf-8", BuildStateJson(view));
                    return;
                }

                if (path == "/api/click" && method == "POST")
                {
                    if (!TryParseIntProperty(body, "square", out var square))
                    {
                        Send(stream, 400, "Bad Request", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":false}"));
                        return;
                    }

                    bool changed;
                    CheckersView view;
                    lock (_sync)
                    {
                        changed = _game.Click(square);
                        view = _game.GetView();
                    }

                    Send(stream, 200, "OK", "application/json; charset=utf-8", BuildStateJson(view, changed));
                    return;
                }

                if (path == "/api/layout" && method == "POST")
                {
                    if (!TryParseLayout(body, out var layout))
                    {
                        Send(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Bad Layout"));
                        return;
                    }

                    lock (_sync)
                    {
                        _layout = new CheckersLayout(layout.Cells, layout.Width, layout.Height, ++_layoutVersion, DateTime.UtcNow);
                    }

                    SendNoContent(stream);
                    return;
                }

                if (path == "/api/mouse" && method == "POST")
                {
                    if (!TryParseMouse(body, out var x, out var y))
                    {
                        Send(stream, 400, "Bad Request", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Bad Mouse"));
                        return;
                    }

                    lock (_sync)
                    {
                        _lastMouse = new CheckersMouseReport(x, y, ++_mouseSeq, DateTime.UtcNow);
                    }

                    SendNoContent(stream);
                    return;
                }

                if (path == "/api/reset" && method == "POST")
                {
                    CheckersView view;
                    lock (_sync)
                    {
                        _game.Reset();
                        view = _game.GetView();
                    }

                    Log?.Invoke("шашки: новая партия из браузера");
                    Send(stream, 200, "OK", "application/json; charset=utf-8", BuildStateJson(view));
                    return;
                }

                Send(stream, 404, "Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
            }
        }
        catch
        {
            // браузер мог закрыть вкладку или оборвать запрос - это не повод падать
        }
    }

    private static Request? ReadRequest(NetworkStream stream)
    {
        var buffer = new byte[MaxHeaderBytes];
        var length = 0;
        var headerEnd = -1;

        while (length < buffer.Length)
        {
            var read = stream.Read(buffer, length, buffer.Length - length);
            if (read <= 0) break;
            length += read;
            headerEnd = FindHeaderEnd(buffer, length);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0) return null;

        var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        var method = parts[0].ToUpperInvariant();
        var target = parts[1];

        var contentLength = 0;
        for (var i = 1; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) continue;
            var value = lines[i]["Content-Length:".Length..].Trim();
            if (!int.TryParse(value, out contentLength) || contentLength < 0 || contentLength > MaxBodyBytes) return null;
        }

        var headerBytes = headerEnd + 4;
        var already = Math.Max(0, length - headerBytes);
        var body = new byte[contentLength];
        var have = Math.Min(already, contentLength);
        if (have > 0) Array.Copy(buffer, headerBytes, body, 0, have);

        while (have < contentLength)
        {
            var read = stream.Read(body, have, contentLength - have);
            if (read <= 0) break;
            have += read;
        }

        if (have < contentLength) return null;

        var queryIndex = target.IndexOf('?');
        var path = queryIndex >= 0 ? target[..queryIndex] : target;
        var queryString = queryIndex >= 0 ? target[(queryIndex + 1)..] : "";
        var query = ParseQuery(queryString);

        return new Request(method, path, query, body);
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                return i;
        }

        return -1;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            var value = eq >= 0 ? pair[(eq + 1)..] : "";
            try
            {
                key = Uri.UnescapeDataString(key.Replace('+', ' '));
                value = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch
            {
                // битое кодирование - оставляем как есть
            }

            result[key] = value;
        }

        return result;
    }

    private static void Send(NetworkStream stream, int status, string reason, string contentType, byte[] body)
    {
        var header =
            $"HTTP/1.1 {status} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n";

        var headerBytes = Encoding.ASCII.GetBytes(header);
        stream.Write(headerBytes, 0, headerBytes.Length);
        if (body.Length > 0) stream.Write(body, 0, body.Length);
        stream.Flush();
    }

    private static void SendNoContent(NetworkStream stream)
    {
        var header = Encoding.ASCII.GetBytes(
            "HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        stream.Write(header, 0, header.Length);
        stream.Flush();
    }

    private static bool TryParseIntProperty(byte[] body, string name, out int value)
    {
        value = 0;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(name, out var prop) &&
                   prop.ValueKind == JsonValueKind.Number &&
                   prop.TryGetInt32(out value);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseMouse(byte[] body, out double x, out double y)
    {
        x = 0;
        y = 0;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("x", out var px) || !root.TryGetProperty("y", out var py)) return false;
            if (px.ValueKind != JsonValueKind.Number || py.ValueKind != JsonValueKind.Number) return false;
            if (!px.TryGetDouble(out x) || !py.TryGetDouble(out y)) return false;
            return Compat.IsFinite(x) && Compat.IsFinite(y);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseLayout(byte[] body, out (double[] Cells, double Width, double Height) layout)
    {
        layout = (Array.Empty<double>(), 0, 0);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("cells", out var cellsEl) || cellsEl.ValueKind != JsonValueKind.Array) return false;

            var values = new double[cellsEl.GetArrayLength()];
            if (values.Length != CheckersRules.Squares * 2) return false;

            var i = 0;
            foreach (var item in cellsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var number) ||
                    !Compat.IsFinite(number)) return false;
                values[i++] = number;
            }

            var width = root.TryGetProperty("w", out var wEl) && wEl.ValueKind == JsonValueKind.Number &&
                        wEl.TryGetDouble(out var w) && Compat.IsFinite(w) ? w : 0;
            var height = root.TryGetProperty("h", out var hEl) && hEl.ValueKind == JsonValueKind.Number &&
                         hEl.TryGetDouble(out var h) && Compat.IsFinite(h) ? h : 0;
            layout = (values, width, height);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    public static byte[] BuildStateJson(CheckersView view, bool? ok = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();

            if (ok.HasValue) writer.WriteBoolean("ok", ok.Value);

            writer.WriteNumber("version", view.Version);
            writer.WriteNumber("gameNumber", view.GameNumber);
            writer.WriteString("status", view.Status switch
            {
                CheckersStatus.WaitingSides => "waitingSides",
                CheckersStatus.Playing => "playing",
                CheckersStatus.HumanWon => "humanWon",
                CheckersStatus.HerWon => "herWon",
                _ => "draw"
            });
            writer.WriteBoolean("sidesSet", view.SidesSet);
            WriteColor(writer, "humanColor", view.HumanColor);
            WriteColor(writer, "herColor", view.HerColor);
            writer.WriteString("turn", view.Turn == CheckersColor.White ? "white" : "black");

            writer.WriteStartArray("board");
            foreach (var piece in view.Board)
            {
                if (piece is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    var color = piece.Value.Color == CheckersColor.White ? 'w' : 'b';
                    var kind = piece.Value.King ? 'k' : 'm';
                    writer.WriteStringValue(new string(new[] { color, kind }));
                }
            }
            writer.WriteEndArray();

            writer.WriteNumber("selected", view.Selected);
            writer.WriteBoolean("inProgress", view.InProgress);

            writer.WriteStartArray("targets");
            foreach (var target in view.Targets) writer.WriteNumberValue(target);
            writer.WriteEndArray();

            writer.WriteStartArray("lastMove");
            foreach (var square in view.LastMove) writer.WriteNumberValue(square);
            writer.WriteEndArray();

            writer.WriteString("lastMoveText", view.LastMoveText);
            writer.WriteNumber("ply", view.Ply);
            writer.WriteNumber("quietPlies", view.QuietPlies);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteColor(Utf8JsonWriter writer, string name, CheckersColor? color)
    {
        if (color is null) writer.WriteNull(name);
        else writer.WriteString(name, color.Value == CheckersColor.White ? "white" : "black");
    }

    private readonly record struct Request(string Method, string Path, Dictionary<string, string> Query, byte[] Body);
}
