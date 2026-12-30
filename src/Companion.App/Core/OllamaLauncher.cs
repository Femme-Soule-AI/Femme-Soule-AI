using System.Diagnostics;
using System.IO;

namespace Companion.Core;

/// <summary>
/// Поднимает локальную Ollama, если она ещё не отвечает: после перезагрузки Windows её сервер
/// мог не успеть запуститься, а без него не работают ни текстовые ответы, ни взгляд на экран.
/// Запускает только локальный ollama.exe из OllamaPath или PATH и никогда не трогает чужие процессы.
/// </summary>
public static class OllamaLauncher
{
    /// <summary>Сколько ждём /api/tags после запуска сервера (загрузка моделей тут не учитывается).</summary>
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Полный путь к ollama.exe из настройки (файл или папка с ним) либо найденный в PATH.
    /// null - не нашли. Другие исполняемые файлы не принимаются.
    /// </summary>
    public static string? FindExecutable(string? configuredPath, bool checkDefaultLocations = true)
    {
        var configured = (configuredPath ?? "").Trim().Trim('"');
        if (configured.Length > 0)
        {
            try
            {
                configured = Environment.ExpandEnvironmentVariables(configured);
                if (Directory.Exists(configured))
                {
                    var inDir = Path.Combine(configured, "ollama.exe");
                    if (File.Exists(inDir)) return Path.GetFullPath(inDir);
                }
                else if (File.Exists(configured) &&
                         Path.GetFileName(configured).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetFullPath(configured);
                }
            }
            catch
            {
                // некорректный путь в настройке - пробуем найти в PATH
            }
        }

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var trimmed = dir.Trim().Trim('"');
                if (trimmed.Length == 0) continue;
                var candidate = Path.Combine(trimmed, "ollama.exe");
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch
            {
                // пропускаем битые записи PATH
            }
        }

        if (!checkDefaultLocations) return null;

        // только что установленная Ollama может ещё не попасть в PATH уже запущенного приложения
        var defaults = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Ollama", "ollama.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Ollama", "ollama.exe")
        };
        foreach (var candidate in defaults)
        {
            try
            {
                if (candidate.Length > 0 && File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch
            {
                // StandardFolder может вернуть пустой путь - пропускаем
            }
        }

        return null;
    }

    /// <summary>
    /// Если локальная Ollama не отвечает - запускает ollama.exe serve в фоне и ждёт, пока /api/tags
    /// начнёт отвечать. Возвращает true, если сервер доступен (сразу или после запуска).
    /// Для нелокального OllamaUrl ничего не запускает.
    /// </summary>
    public static async Task<bool> EnsureRunningAsync(
        LlmClient llm,
        AppSettings settings,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (await llm.IsAvailableAsync(ct)) return true;

        if (!LlmClient.IsLocalAddress(settings.OllamaUrl))
        {
            log?.Invoke($"Ollama: {settings.OllamaUrl} не отвечает, но адрес не локальный - автозапуск не трогаю");
            return false;
        }

        var exe = FindExecutable(settings.OllamaPath);
        if (exe is null)
        {
            log?.Invoke("Ollama: локальный сервер не отвечает, а ollama.exe не найден (укажи OllamaPath в settings.json или добавь его в PATH)");
            return false;
        }

        try
        {
            var info = new ProcessStartInfo(exe, "serve")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
            };
            var process = Process.Start(info);
            log?.Invoke($"Ollama: сервер не отвечал - запускаю {exe} serve" +
                        (process is null ? "" : $" (pid {process.Id})"));
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ollama: не удалось запустить {exe}: {ex.Message}");
            return false;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            while (sw.Elapsed < StartupTimeout)
            {
                await Task.Delay(500, ct);
                if (await llm.IsAvailableAsync(ct))
                {
                    log?.Invoke($"Ollama: сервер поднялся за {sw.Elapsed.TotalSeconds:0.0} с");
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        log?.Invoke($"Ollama: сервер не ответил за {StartupTimeout.TotalSeconds:0} с после запуска");
        return false;
    }
}
