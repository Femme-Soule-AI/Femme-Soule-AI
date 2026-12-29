using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Companion.Core;

/// <summary>
/// Мелочи, которых не хватает в .NET Framework 4.6.2 (сборка для Windows 8 / 8.1), и общие
/// помощники, чтобы один и тот же код собирался и под .NET 8, и под .NET Framework.
/// </summary>
public static class Compat
{
    public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
    public static long Clamp(long value, long min, long max) => value < min ? min : value > max ? max : value;
    public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
    public static double Clamp(double value, double min, double max) => value < min ? min : value > max ? max : value;
    public static decimal Clamp(decimal value, decimal min, decimal max) => value < min ? min : value > max ? max : value;

    public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    public static Random SharedRandom { get; } = new LockedRandom();

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    public static long TickCount64 => Clock.ElapsedMilliseconds;

    public static string ProcessPath
    {
        get
        {
            try
            {
                return Process.GetCurrentProcess().MainModule?.FileName ?? "";
            }
            catch
            {
                return "";
            }
        }
    }

    public static int ProcessId
    {
        get
        {
            try
            {
                return Process.GetCurrentProcess().Id;
            }
            catch
            {
                return 0;
            }
        }
    }

    public static string ToHexString(byte[] bytes) =>
        BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

    public static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
#if NETFRAMEWORK
        using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
#else
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
#endif
        return bytes;
    }

    public static double Log2(double value) => Math.Log(value) / Math.Log(2.0);

    public static string ReplaceIgnoreCase(string text, string oldValue, string newValue)
    {
        if (string.IsNullOrEmpty(oldValue)) return text;
        var builder = new StringBuilder(text.Length);
        var start = 0;
        while (true)
        {
            var index = text.IndexOf(oldValue, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            builder.Append(text, start, index - start).Append(newValue);
            start = index + oldValue.Length;
        }
        builder.Append(text, start, text.Length - start);
        return builder.ToString();
    }

    public static async Task WriteAllBytesAsync(string path, byte[] bytes)
    {
#if NETFRAMEWORK
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
#else
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
#endif
    }

    public static string GetRelativePath(string relativeTo, string path)
    {
        var basePath = Path.GetFullPath(relativeTo);
        if (!basePath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            basePath += Path.DirectorySeparatorChar;

        var baseUri = new Uri(basePath);
        var targetUri = new Uri(Path.GetFullPath(path));
        var relative = Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString());
        return relative.Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>Дождаться завершения процесса: в .NET Framework нет WaitForExitAsync.</summary>
    public static async Task WaitForExitAsync(Process process, CancellationToken ct = default)
    {
#if NETFRAMEWORK
        _ = ct;
        await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
#else
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
#endif
    }

    /// <summary>Остановить процесс (и его дочерние, если платформа умеет).</summary>
    public static void KillTree(Process process)
    {
        try
        {
            if (process.HasExited) return;
#if NETFRAMEWORK
            process.Kill();
#else
            process.Kill(entireProcessTree: true);
#endif
        }
        catch
        {
            // процесс уже завершился
        }
    }

    /// <summary>Собрать командную строку Windows из отдельных аргументов (как ArgumentList).</summary>
    public static string JoinArguments(IEnumerable<string> arguments) =>
        string.Join(" ", arguments.Select(QuoteArgument));

    private static string QuoteArgument(string argument)
    {
        if (argument.Length == 0) return "\"\"";
        if (argument.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return argument;

        var builder = new StringBuilder();
        builder.Append('"');
        var backslashes = 0;
        foreach (var ch in argument)
        {
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', backslashes * 2 + 1);
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            if (backslashes > 0)
            {
                builder.Append('\\', backslashes);
                backslashes = 0;
            }

            builder.Append(ch);
        }

        if (backslashes > 0) builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }

#if NETFRAMEWORK
    /// <summary>В .NET Framework у HttpContent нет перегрузки с CancellationToken - ждём без неё.</summary>
    public static Task<string> ReadAsStringAsync(this HttpContent content, CancellationToken ct) => content.ReadAsStringAsync();
#endif

    private sealed class LockedRandom : Random
    {
        private readonly Random _inner = new();
        private readonly object _gate = new();

        public override int Next()
        {
            lock (_gate) return _inner.Next();
        }

        public override int Next(int maxValue)
        {
            lock (_gate) return _inner.Next(maxValue);
        }

        public override int Next(int minValue, int maxValue)
        {
            lock (_gate) return _inner.Next(minValue, maxValue);
        }

        public override void NextBytes(byte[] buffer)
        {
            lock (_gate) _inner.NextBytes(buffer);
        }

        public override double NextDouble()
        {
            lock (_gate) return _inner.NextDouble();
        }

        protected override double Sample()
        {
            lock (_gate) return _inner.NextDouble();
        }
    }
}

/// <summary>
/// В .NET Framework 4.6.2 нет string.Contains(string, StringComparison) (добавлен только в 4.8).
/// На .NET 8 срабатывает встроенный метод, на 4.6.2 - этот.
/// </summary>
internal static class StringCompatExtensions
{
    public static bool Contains(this string text, string value, StringComparison comparison) =>
        text.IndexOf(value, comparison) >= 0;
}
