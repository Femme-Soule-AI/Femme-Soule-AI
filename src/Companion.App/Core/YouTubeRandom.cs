using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// Случайный обзор алкоголя для просьбы «включи видео на ютубе» без названия: берёт
/// обычную выдачу YouTube по запросам-обзорам, оставляет только ролики с обзором
/// алкогольных напитков, выбирает случайный и отдаёт ссылку на просмотр. Если сеть
/// или выдача недоступны - возвращает ссылку на поиск YouTube по обзорам алкоголя.
/// </summary>
public static class YouTubeRandom
{
    public const string AlcoholTopic = "алкоголь";

    /// <summary>Запросы для случайного видео: только обзоры алкоголя (напитков и видов).</summary>
    public static readonly IReadOnlyList<string> AlcoholQueries = new[]
    {
        "обзор алкоголя",
        "обзор алкогольных напитков",
        "обзор алкогольной продукции",
        "обзор крепкого алкоголя",
        "обзор алкогольных коктейлей",
        "обзор виски",
        "обзор пива",
        "обзор вина",
        "обзор водки",
        "обзор коньяка",
        "обзор рома",
        "обзор ликера",
        "обзор шампанского"
    };

    public const string SearchPrefix = "https://www.youtube.com/results?search_query=";
    private const string SearchSuffix = "&sp=EgIQAQ%253D%253D&hl=ru&gl=RU";
    private const string WatchPrefix = "https://www.youtube.com/watch?v=";

    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    // основной вид выдачи - videoRenderer; общий videoId оставлен запасным на смену разметки YouTube
    private static readonly Regex VideoRendererRegex = new(
        @"""videoRenderer""\s*:\s*\{\s*""videoId""\s*:\s*""(?<id>[A-Za-z0-9_-]{11})""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VideoIdRegex = new(
        @"""videoId""\s*:\s*""(?<id>[A-Za-z0-9_-]{11})""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RendererStartRegex = new(
        @"""videoRenderer""\s*:\s*\{",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TitleRegex = new(
        @"""title""\s*:\s*\{\s*""runs""\s*:\s*\[\s*\{\s*""text""\s*:\s*""(?<title>(?:\\.|[^""\\])*)""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex VideoIdShape = new(
        @"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // маркеры того, что ролик - обзор/рейтинг/сравнение/дегустация, а не просто видео про алкоголь
    private static readonly Regex ReviewTitleRegex = new(
        @"\b(?:обзор[а-я]*|обозр[а-я]*|рейтинг[а-я]*|сравнен[а-я]*|сравни[а-я]*|" +
        @"дегустац[а-я]*|дегустир[а-я]*|(?:по)?пробуем|попробовал[а-я]*|пробуют|" +
        @"тест(?:ы|а|ов)?|выбираем|выбирайте|что\s+(?:стоит\s+)?пить|" +
        @"как(?:ой|ая|ое|ие)\s+(?:алкогол|вин|пив|виски|водк|коньяк|ром|джин|ликер|шампанск|игрист|спиртн|напитк)[а-я]*\s+" +
        @"(?:лучш[а-я]*|сам[а-я]+|выбрать|брать|пить|стоит)|топ\b|топ[\s\-:]?\d+|лучш[а-я]+)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // сам напиток: общее слово «алкоголь» или конкретный алкогольный напиток
    private static readonly Regex AlcoholTitleRegex = new(
        @"\b(?:алкогол(?:ь|я|ю|ем|е)|алкогольн[а-я]*|алко|спиртн[а-я]*|пив[а-я]*|" +
        @"вин(?:о|а|у|е|ом|ы|ам|ами|ах|н(?:ый|ая|ое|ые|ых|ого|ому|ым|ыми|ую|ой)|ишк[а-я]*|цо)|" +
        @"виски|водк[а-я]*|коньяк[а-я]*|ром(?:а|у|ом|е|ы|ов|ам|ами|ах)?|" +
        @"джин(?:а|у|ом|е|ы|ов|ам|ами|ах)?|ликер[а-я]*|шампанск[а-я]*|игрист[а-я]*|" +
        @"портвейн[а-я]*|вермут[а-я]*|абсент[а-я]*|самогон[а-я]*|настойк[а-я]*|" +
        @"наливк[а-я]*|текил[а-я]*|медовух[а-я]*|сидр[а-я]*|байцзю|маотай|креплен[а-я]*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // что не считаем обзором алкоголя: цены/магазины/здоровье/реклама/безалкогольное и т. п.
    private static readonly Regex ExcludedTitleRegex = new(
        @"(?:безалкогольн|алкоголизм|алкоголик|нарколог|зависимост|как\s+бросить|трезв|" +
        @"вредн|вред\s+от\s+алкогол|польз[аы]?\s+алкогол|безопасн|организм|здоров|" +
        @"концентрат|приготов|рецепт|протеинов|школьн|\bцен[аы]?\b|стоимость|сколько\s+стоит|" +
        @"обзор\s+цен|ассортимент|реклам|\bзакон[а-я]*\b|штраф|отрав|смертельн|пьян[а-я]*|" +
        @"похмел|как\s+не\s+пить|бросить\s+пить)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const int MaxCandidates = 25;

    /// <summary>Ролик из выдачи: id и заголовок (если его удалось достать).</summary>
    public sealed record VideoEntry(string VideoId, string? Title);

    /// <summary>Что выбрали: ссылка на ролик (IsVideo) или запасной поиск по обзорам.</summary>
    public sealed record Pick(string Url, bool IsVideo, string? VideoId, string Query);

    /// <summary>Ссылка на поиск YouTube с фильтром «видео» по запросу.</summary>
    public static string SearchUrl(string query) =>
        SearchPrefix + Uri.EscapeDataString(query) + SearchSuffix;

    /// <summary>Ссылка на просмотр ролика; принимает только настоящий 11-символьный id.</summary>
    public static string WatchUrl(string videoId)
    {
        if (!IsVideoId(videoId))
            throw new ArgumentException("Некорректный id видео YouTube", nameof(videoId));
        return WatchPrefix + videoId;
    }

    public static bool IsVideoId(string? value) => value is not null && VideoIdShape.IsMatch(value);

    /// <summary>Заголовок похож на обзор именно алкоголя (а не цен, здоровья или другого напитка).</summary>
    public static bool IsAlcoholReviewTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        var text = title.ToLowerInvariant().Replace('ё', 'е');
        return ReviewTitleRegex.IsMatch(text) &&
               AlcoholTitleRegex.IsMatch(text) &&
               !ExcludedTitleRegex.IsMatch(text);
    }

    /// <summary>Достаёт id роликов из HTML выдачи YouTube: без повторов, в порядке выдачи.</summary>
    public static IReadOnlyList<string> ParseVideoIds(string? html)
    {
        var ids = new List<string>();
        if (string.IsNullOrEmpty(html)) return ids;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        AddMatches(VideoRendererRegex, html, ids, seen);
        if (ids.Count == 0) AddMatches(VideoIdRegex, html, ids, seen);
        return ids;
    }

    /// <summary>Достаёт ролики выдачи вместе с заголовками: без повторов, в порядке выдачи.</summary>
    public static IReadOnlyList<VideoEntry> ParseVideoEntries(string? html)
    {
        var entries = new List<VideoEntry>();
        if (string.IsNullOrEmpty(html)) return entries;

        var starts = RendererStartRegex.Matches(html);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < starts.Count && entries.Count < MaxCandidates; i++)
        {
            var start = starts[i].Index;
            var end = i + 1 < starts.Count ? starts[i + 1].Index : html.Length;
            if (end <= start) continue;

            var idMatch = VideoIdRegex.Match(html, start, end - start);
            if (!idMatch.Success || !seen.Add(idMatch.Groups["id"].Value)) continue;

            string? title = null;
            var titleMatch = TitleRegex.Match(html, idMatch.Index, end - idMatch.Index);
            if (titleMatch.Success) title = DecodeJsonString(titleMatch.Groups["title"].Value);

            entries.Add(new VideoEntry(idMatch.Groups["id"].Value, title));
        }

        return entries;
    }

    private static string DecodeJsonString(string raw)
    {
        try
        {
            return JsonSerializer.Deserialize<string>("\"" + raw + "\"") ?? raw;
        }
        catch (JsonException)
        {
            return raw;
        }
    }

    private static void AddMatches(Regex regex, string html, List<string> ids, HashSet<string> seen)
    {
        foreach (Match match in regex.Matches(html))
        {
            if (ids.Count >= MaxCandidates) return;
            var id = match.Groups["id"].Value;
            if (seen.Add(id)) ids.Add(id);
        }
    }

    /// <summary>Случайный id из выдачи; null - если в HTML не нашлось ни одного ролика.</summary>
    public static string? PickVideoId(string? html, Random? random = null)
    {
        var ids = ParseVideoIds(html);
        if (ids.Count == 0) return null;
        return ids[(random ?? Compat.SharedRandom).Next(ids.Count)];
    }

    /// <summary>Id только тех роликов выдачи, чей заголовок - обзор алкоголя.</summary>
    public static IReadOnlyList<string> ParseReviewVideoIds(string? html) =>
        ParseVideoEntries(html)
            .Where(entry => IsAlcoholReviewTitle(entry.Title))
            .Select(entry => entry.VideoId)
            .ToList();

    /// <summary>Случайный id обзора алкоголя из выдачи; null - если подходящих роликов нет.</summary>
    public static string? PickReviewVideoId(string? html, Random? random = null)
    {
        var ids = ParseReviewVideoIds(html);
        if (ids.Count == 0) return null;
        return ids[(random ?? Compat.SharedRandom).Next(ids.Count)];
    }

    /// <summary>
    /// Найти случайный обзор алкоголя. Сеть не роняет команду: при сбое или если
    /// в выдаче нет обзоров, вернётся запасная ссылка на поиск YouTube по обзорам.
    /// </summary>
    public static async Task<Pick> PickAlcoholVideoAsync(Random? random = null, CancellationToken ct = default)
    {
        var rng = random ?? Compat.SharedRandom;
        var query = AlcoholQueries[rng.Next(AlcoholQueries.Count)];

        try
        {
            var html = await FetchSearchAsync(query, ct);
            var id = PickReviewVideoId(html, rng);
            if (id is not null)
                return new Pick(WatchUrl(id), IsVideo: true, VideoId: id, Query: query);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // сеть недоступна или YouTube ответил не так - ниже откроем поиск по обзорам
        }

        return new Pick(SearchUrl(query), IsVideo: false, VideoId: null, Query: query);
    }

    private static async Task<string> FetchSearchAsync(string query, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SearchUrl(query));
        request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        request.Headers.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.6");
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"YouTube HTTP {(int)response.StatusCode}");

        return await response.Content.ReadAsStringAsync(ct);
    }
}
