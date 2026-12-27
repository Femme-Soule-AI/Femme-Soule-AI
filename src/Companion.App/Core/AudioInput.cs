using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Companion.Core;

/// <summary>
/// Список микрофонов для меню и выбор устройства.
/// Пользователь может указать имя устройства в настройках; пусто - берём устройство
/// связи (communications) из Windows, а если его не удалось сопоставить - первое в списке.
/// </summary>
public static class AudioInput
{
    public sealed record Device(int Number, string Name, bool IsDefault);

    public static List<Device> List()
    {
        var result = new List<Device>();

        try
        {
            var count = WaveInEvent.DeviceCount;
            var defaultNumber = Resolve("");
            var friendlyNames = FriendlyCaptureNames();
            for (var i = 0; i < count; i++)
            {
                string name;
                try
                {
                    name = (WaveInEvent.GetCapabilities(i).ProductName ?? "").Trim();
                }
                catch
                {
                    name = $"Устройство {i + 1}";
                }

                if (name.Length == 0) name = $"Устройство {i + 1}";

                // WinMM обрезает имя до 31 символа - подставляем полное из MMDevice, если нашли пару
                var full = friendlyNames.FirstOrDefault(f => Matches(name, f));
                if (!string.IsNullOrWhiteSpace(full)) name = full.Trim();

                result.Add(new Device(i, name, i == defaultNumber));
            }
        }
        catch
        {
            // нет доступа к звуковой подсистеме - меню просто останется с «Автоматически»
        }

        return result;
    }

    private static List<string> FriendlyCaptureNames()
    {
        var names = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    if (!string.IsNullOrWhiteSpace(device.FriendlyName)) names.Add(device.FriendlyName.Trim());
                }
            }
        }
        catch
        {
            // полные имена необязательны
        }

        return names;
    }

    /// <summary>Номер устройства для NAudio WaveInEvent по сохранённому имени (или автоопределение).</summary>
    public static int Resolve(string? configured)
    {
        var count = 0;
        try
        {
            count = WaveInEvent.DeviceCount;
        }
        catch
        {
            return 0;
        }

        if (count <= 0) return 0;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            for (var i = 0; i < count; i++)
            {
                if (Matches(ProductName(i), configured)) return i;
            }
        }

        var fallback = DefaultCaptureName();
        if (!string.IsNullOrWhiteSpace(fallback))
        {
            for (var i = 0; i < count; i++)
            {
                if (Matches(ProductName(i), fallback)) return i;
            }
        }

        return 0;
    }

    /// <summary>Человеческое имя выбранного устройства для журнала и облачка.</summary>
    public static string Describe(string? configured)
    {
        var number = Resolve(configured);
        foreach (var device in List())
            if (device.Number == number) return device.Name;

        return string.IsNullOrWhiteSpace(configured) ? "устройство по умолчанию" : configured;
    }

    private static string ProductName(int index)
    {
        try
        {
            return (WaveInEvent.GetCapabilities(index).ProductName ?? "").Trim();
        }
        catch
        {
            return "";
        }
    }

    private static string? DefaultCaptureName()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();

            MMDevice? device = null;
            try
            {
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            catch
            {
                // устройства связи нет - пробуем обычное мультимедийное
            }

            if (device is null)
            {
                try
                {
                    device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                }
                catch
                {
                    return null;
                }
            }

            using (device)
            {
                return device?.FriendlyName;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// WinMM отдаёт имя устройства обрезанным до 31 символа, а MMDevice - полное,
    /// поэтому сравниваем по префиксу.
    /// </summary>
    private static bool Matches(string productName, string other)
    {
        var a = (productName ?? "").Trim();
        var b = (other ?? "").Trim();
        if (a.Length == 0 || b.Length == 0) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return true;
        if (b.StartsWith(a, StringComparison.OrdinalIgnoreCase)) return true;

        var trimmed = a.TrimEnd('.', '…').Trim();
        return trimmed.Length >= 8 && b.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase);
    }
}
