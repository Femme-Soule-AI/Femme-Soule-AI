using System.IO;
using System.Text.Json;

namespace Companion.Core;

/// <summary>
/// Р РµРїР»РёРєР° В«Р±РѕР»С‚РѕРІРЅРёВ» РІ РїСЂРѕСЃС‚РѕРµ: С„Р°Р№Р» Р±Р°СЂРєР° Рё С‚РµРєСЃС‚ СЃ РїРµСЂРµРІРѕРґРѕРј,
/// С‡С‚РѕР±С‹ РѕР±Р»Р°С‡РєРѕ РЅРµ РІРёСЃРµР»Рѕ РїСѓСЃС‚С‹Рј, РїРѕРєР° РѕРЅР° РіРѕРІРѕСЂРёС‚ РїРѕ-СЏРїРѕРЅСЃРєРё.
/// </summary>
public sealed class ChatterLine
{
    public string File { get; set; } = "";
    public string Jp { get; set; } = "";
    public string Ru { get; set; } = "";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static List<ChatterLine> Load(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return new List<ChatterLine>();

            var list = JsonSerializer.Deserialize<List<ChatterLine>>(System.IO.File.ReadAllText(path), Options);

            return list?.Where(line => !string.IsNullOrWhiteSpace(line.File)).ToList()
                   ?? new List<ChatterLine>();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[chatter] {ex.Message}");
            return new List<ChatterLine>();
        }
    }
}

