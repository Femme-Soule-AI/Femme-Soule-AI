using System.IO;
using Microsoft.Win32;

namespace Companion.Core;

/// <summary>
/// Автозапуск при входе в Windows - запись в HKCU\...\Run.
/// Реестр, а не папка «Автозагрузка»: не зависит от языка системы и не создаёт копию exe.
/// </summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DesktopCompanion";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value && value.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return;

            if (enabled)
                key.SetValue(ValueName, $"\"{ExecutablePath()}\"");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[autostart] {ex.Message}");
        }
    }

    private static string ExecutablePath()
    {
        var exe = Environment.ProcessPath;

        if (string.IsNullOrEmpty(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            exe = Path.Combine(AppContext.BaseDirectory, "Companion.exe");

        return exe;
    }
}
