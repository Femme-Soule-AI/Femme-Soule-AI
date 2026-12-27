using System.Text;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// «Взгляд на экран»: понимает, когда реплика просит посмотреть на экран или подсказать
/// по игре, узнаёт игры по активному окну и собирает задание для зрячей модели
/// (Ollama + qwen3-vl или похожая). Снимок экрана делает <see cref="ScreenCapture"/>,
/// запрос - <see cref="LlmClient.ChatWithImageAsync"/>.
/// </summary>
public static class ScreenVision
{
    private static readonly Regex ScreenWords = new(
        @"(на\s+экране|экран|скриншот|посмотри|глянь|взгляни|погляди|зацени" +
        @"|видишь|видно\s+ли|что\s+(сейчас\s+)?(происходит|творится|делается)" +
        @"|что\s+там\s+(на\s+экране|происходит|творится|делается)" +
        @"|(^|\s)что\s+там\s*[\?\!\.]*$" +
        @"|разбери(\s|$|[,.?!])|оцени(\s|$|[,.?!]))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly string[] BrowserLike =
    {
        "chrome", "chromium", "edge", "msedge", "firefox", "opera", "yandex", "яндекс", "brave", "vivaldi",
        "browser", "браузер", "telegram", "discord", "steam", "explorer", "проводник"
    };

    private static readonly Regex GameWords = new(
        @"(подскажи|помоги|что\s+(мне\s+)?делать|как\s+(мне\s+)?(играть|поступить|действовать|быть)" +
        @"|куда\s+(мне\s+)?(идти|бежать|двигаться)|что\s+по\s+игре|где\s+(враг|враги|противник|противники)" +
        @"|как\s+(я\s+)?играю|моя\s+игра|мой\s+ход|мой\s+раунд)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly (string Key, string Name)[] Games =
    {
        ("counter-strike", "Counter-Strike 2"),
        ("cs2", "Counter-Strike 2"),
        ("cs:go", "Counter-Strike 2"),
        ("cs go", "Counter-Strike 2"),
        ("dota", "Dota 2"),
        ("valorant", "Valorant"),
        ("minecraft", "Minecraft"),
        ("overwatch", "Overwatch"),
        ("apex legends", "Apex Legends"),
        ("fortnite", "Fortnite"),
        ("pubg", "PUBG"),
        ("call of duty", "Call of Duty"),
        ("warzone", "Call of Duty: Warzone"),
        ("grand theft auto", "GTA"),
        ("gta", "GTA"),
        ("world of warcraft", "World of Warcraft"),
        ("league of legends", "League of Legends"),
        ("rocket league", "Rocket League"),
        ("escape from tarkov", "Escape from Tarkov"),
        ("tarkov", "Escape from Tarkov"),
        ("brawl stars", "Brawl Stars"),
        ("hearthstone", "Hearthstone"),
        ("world of tanks", "World of Tanks"),
        ("war thunder", "War Thunder"),
        ("battlefield", "Battlefield"),
        ("fifa", "FIFA / EA Sports FC"),
        ("ea sports", "EA Sports FC"),
        ("the witcher", "The Witcher"),
        ("cyberpunk", "Cyberpunk 2077"),
        ("stalker", "S.T.A.L.K.E.R."),
        ("skyrim", "Skyrim"),
        ("fallout", "Fallout"),
        ("terraria", "Terraria"),
        ("roblox", "Roblox"),
        ("genshin", "Genshin Impact"),
        ("lost ark", "Lost Ark"),
        ("path of exile", "Path of Exile"),
        ("diablo", "Diablo"),
        ("baldur", "Baldur's Gate 3"),
        ("helldivers", "Helldivers 2"),
        ("elden ring", "Elden Ring"),
        ("dark souls", "Dark Souls"),
        ("red dead", "Red Dead Redemption"),
        ("rdr2", "Red Dead Redemption 2"),
        ("the sims", "The Sims"),
        ("sims 4", "The Sims 4"),
        ("phasmophobia", "Phasmophobia"),
        ("lethal company", "Lethal Company"),
        ("palworld", "Palworld"),
        ("rust", "Rust")
    };

    /// <summary>
    /// Просит ли реплика посмотреть на экран. Явные слова («экран», «посмотри», «что происходит»,
    /// «что там») срабатывают всегда; «подскажи», «что делать», «где враг» - только когда
    /// в активном окне игра, чтобы не тащить на зрячую модель обычный разговор.
    /// </summary>
    public static bool WantsScreenLook(string text, string activeApp = "", string activeTitle = "")
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        var normalized = Normalize(text);
        if (ScreenWords.IsMatch(normalized)) return true;
        return IsGameWindow(activeApp, activeTitle) && GameWords.IsMatch(normalized);
    }

    /// <summary>Похоже ли активное окно на игру (CS2, Dota 2, Valorant, Minecraft и т. п.).</summary>
    public static bool IsGameWindow(string app, string title) => GameName(app, title).Length > 0;

    /// <summary>
    /// Название игры по окну/заголовку или пусто, если это не игра. Браузеры, Telegram и Discord
    /// играми не считаются, даже если в заголовке вкладки мелькает название игры (видео, стрим).
    /// </summary>
    public static string GameName(string app, string title)
    {
        var appText = (app ?? "").Trim().ToLowerInvariant();
        var titleText = (title ?? "").Trim().ToLowerInvariant();
        if (appText.Length == 0 && titleText.Length == 0) return "";

        if (appText.Length > 0)
        {
            if (BrowserLike.Any(b => appText.Contains(b, StringComparison.Ordinal))) return "";
            var fromApp = MatchGame(appText);
            if (fromApp.Length > 0) return fromApp;
        }

        return MatchGame(titleText);
    }

    private static string MatchGame(string text)
    {
        if (text.Length == 0) return "";
        foreach (var (key, name) in Games)
        {
            if (IsWordMatch(text, key)) return name;
        }

        return "";
    }

    /// <summary>
    /// Задание для зрячей модели: кто она, что видит вокруг и что нужно ответить.
    /// Промпт короткий намеренно: каждая лишняя строка - это лишние токены перед картинкой,
    /// а ответ нужен за секунды.
    /// </summary>
    public static string BuildPrompt(string userText, string activeApp = "", string activeTitle = "")
    {
        var sb = new StringBuilder();
        sb.Append("Ты - Фам Суль, демон алкоголя из бара «Пандемониум». Посмотри на снимок экрана и ответь милому по-русски коротко: 1-3 простыми предложениями (до 35 слов), без markdown, списков и эмодзи; обращайся «милый».");

        var app = activeApp.Trim();
        var title = activeTitle.Trim();
        if (app.Length > 0 || title.Length > 0)
        {
            var window = app.Length > 0 ? app : "окно";
            if (title.Length > 0) window += $" - «{title}»";
            sb.Append($" Сейчас активно окно: {window}.");
        }

        var game = GameName(app, title);
        if (game == "Counter-Strike 2")
        {
            sb.Append(" На экране шутер Counter-Strike 2: скажи, что видишь (раунд и счёт, здоровье и броня, оружие, позиция, миникарта, бомба, таймер), и дай один-два конкретных совета, что делать сейчас. Опирайся только на снимок, не выдумывай врагов и цифры; если экран не про игру - честно скажи, что видишь.");
        }
        else if (game == "Dota 2")
        {
            sb.Append(" На экране Dota 2: скажи, что видишь (герой, здоровье и мана, уровень, предметы, время игры, счёт, миникарта), и дай один-два конкретных совета, что делать сейчас. Опирайся только на снимок, не выдумывай врагов и цифры; если экран не про игру - честно скажи, что видишь.");
        }
        else if (game.Length > 0)
        {
            sb.Append($" На экране игра {game}: коротко скажи, что видишь, и дай один-два совета, что делать сейчас. Опирайся только на снимок, не выдумывай врагов, цифры и события; если экран не про игру - честно скажи, что видишь.");
        }
        else
        {
            sb.Append(" Коротко скажи, что видно на снимке экрана, и помоги по сути, если это работа, учёба, браузер или видео; опирайся только на снимок, не выдумывай невидимое.");
        }

        if (!string.IsNullOrWhiteSpace(userText))
            sb.Append($" Милый сказал: «{userText.Trim()}».");

        return sb.ToString().Trim();
    }

    private static string Normalize(string text)
    {
        var lower = text.Trim().ToLowerInvariant().Replace('ё', 'е');
        while (lower.Contains("  ")) lower = lower.Replace("  ", " ");
        return lower;
    }

    private static bool IsWordMatch(string text, string key)
    {
        // короткие ключи вроде «rust» и «gta» ищем только как отдельное слово,
        // чтобы «rust» не срабатывал на «rusty» и т. п.
        if (key.Length <= 4)
        {
            var index = 0;
            while ((index = text.IndexOf(key, index, StringComparison.Ordinal)) >= 0)
            {
                var before = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
                var after = index + key.Length >= text.Length || !char.IsLetterOrDigit(text[index + key.Length]);
                if (before && after) return true;
                index += key.Length;
            }

            return false;
        }

        return text.Contains(key, StringComparison.Ordinal);
    }
}
