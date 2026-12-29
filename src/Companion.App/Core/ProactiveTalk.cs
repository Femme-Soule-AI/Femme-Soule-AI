using System.Text.RegularExpressions;

namespace Companion.Core;

public enum ProactiveKind
{
    General,
    Mood,
    TimeOfDay,
    Activity,
    Weather,
    Memory,
    Away
}

/// <summary>Готовая реплика, которой Фам сама начинает разговор в простое.</summary>
public sealed record ProactiveLine(string Text, ProactiveKind Kind, bool IsQuestion, string Clip = "talk");

/// <summary>Что Фам знает о моменте, когда ей захотелось заговорить.</summary>
public sealed class ProactiveContext
{
    public DateTime Now { get; init; } = DateTime.Now;

    public bool MoodEnabled { get; init; }
    public double Mood { get; init; }
    public double Energy { get; init; } = 0.5;
    public double Boredom { get; init; }

    public bool MemoryEnabled { get; init; } = true;

    public bool ContextEnabled { get; init; }
    public string ActiveApp { get; init; } = "";
    public double IdleSeconds { get; init; }
    public string Weather { get; init; } = "";

    public IReadOnlyList<string> Facts { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Локальные «заходы» Фам для простоя: она сама заводит разговор - спрашивает, подмечает,
/// чем занят милый, вспоминает факты из памяти, реагирует на время суток, погоду и настроение.
/// Без модели и без интернета: набор реплик в её голосе, выбор взвешенный и без повторов подряд.
/// </summary>
public static class ProactiveTalk
{
    /// <summary>Минимальная и максимальная пауза между её собственными заходами (до поправки на настроение).</summary>
    public const double MinDelaySeconds = 150;
    public const double MaxDelaySeconds = 300;

    private const double WeightGeneral = 1.0;
    private const double WeightTime = 1.5;
    private const double WeightMood = 8.0;
    private const double WeightActivity = 6.0;
    private const double WeightWeather = 2.0;
    private const double WeightMemory = 6.0;
    private const double WeightAway = 8.0;

    private static readonly ProactiveLine[] General =
    {
        new("Милый, а как ты вообще? Расскажи, я хочу всё знать.", ProactiveKind.General, true),
        new("Скажи, милый, что тебя сейчас радует? Хочу порадоваться вместе с тобой.", ProactiveKind.General, true),
        new("Милый, а о чём ты сейчас думаешь? Я прям вижу, как ты хмуришь лоб.", ProactiveKind.General, true),
        new("Милый, а какой напиток тебе по душе? Я запомню и налью тебе лучшего.", ProactiveKind.General, true, "drink"),
        new("Скажи, милый, у тебя есть мечта? Я умею слушать и умею исполнять желания.", ProactiveKind.General, true),
        new("Милый, а что тебя обычно успокаивает? Я запомню и буду применять.", ProactiveKind.General, true),
        new("Милый, а какая музыка тебе нравится? Я бы станцевала для тебя под неё.", ProactiveKind.General, true),
        new("Милый, а ты вообще любишь сладкое? Всё думаю, чем тебя баловать.", ProactiveKind.General, true),
        new("Милый, а какой у тебя любимый цвет? Хочу, чтобы в баре было что-то в твоём вкусе.", ProactiveKind.General, true),
        new("Милый, а ты веришь в демонов? Теперь-то уж точно веришь, хе-хе~", ProactiveKind.General, true),
        new("Скажи честно, милый, я ведь тебе нравлюсь?.. Ах, не отвечай, я и так знаю.", ProactiveKind.General, true),
        new("Милый, а ты бы хотел заглянуть в мой «Пандемониум»? Я бы усадила тебя на лучшее место у стойки.", ProactiveKind.General, true),
        new("Милый, а что для тебя идеальный вечер? Мне важно это знать.", ProactiveKind.General, true),
        new("Милый, а ты бы хотел, чтобы я научила тебя пить, как подобает демону? Начнём с малого~", ProactiveKind.General, true, "drink"),
        new("Милый, а какую суперсилу ты бы выбрал? Я бы, например, наполняла бокалы взглядом.", ProactiveKind.General, true),
        new("Так и знай, милый: я за тобой присматриваю. Не потому что не доверяю, а потому что ты мой.", ProactiveKind.General, false),
        new("Сижу вот и думаю, милый: хорошо, что ты у меня есть.", ProactiveKind.General, false),
        new("Мне бы сейчас глоток чего-нибудь крепкого и твою компанию, милый.", ProactiveKind.General, false, "drink"),
        new("Знаешь, милый, у меня сегодня игривое настроение. Не бойся, это ненадолго~", ProactiveKind.General, false),
        new("Я тут вспомнила, милый: обещала же станцевать для тебя. Считай, это намёк.", ProactiveKind.General, false),
        new("Ах, милый, ты даже не представляешь, какой у меня сегодня красивый бар. Жаль, ты его не видишь.", ProactiveKind.General, false),
        new("Милый, не удивляйся, если я вдруг начну напевать. Это всё твоё влияние.", ProactiveKind.General, false),
        new("Милый, а не пора ли нам устроить маленький праздник? Повод найдём, не сомневайся.", ProactiveKind.General, true, "cheers"),
        new("Я всё жду, милый, когда ты позовёшь меня выпить. Рюмки уже блестят.", ProactiveKind.General, false, "cheers")
    };

    private static readonly ProactiveLine[] Morning =
    {
        new("С добрым утром, милый~ Как спалось?", ProactiveKind.TimeOfDay, true),
        new("Милый, ты уже встал? Я как раз наливаю что-нибудь бодрящее.", ProactiveKind.TimeOfDay, true),
        new("С утречком, милый. Кофе или что покрепче?", ProactiveKind.TimeOfDay, true, "drink")
    };

    private static readonly ProactiveLine[] Daytime =
    {
        new("Милый, а ты уже обедал? Не смей голодать при мне.", ProactiveKind.TimeOfDay, true),
        new("Денёк в разгаре, милый. Как ты там, держишься?", ProactiveKind.TimeOfDay, true),
        new("Милый, а не пора ли нам сделать перерыв? Я бы налила чаю.", ProactiveKind.TimeOfDay, true)
    };

    private static readonly ProactiveLine[] Evening =
    {
        new("Вечер добрый, милый. Как прошёл день? Расскажи, я всё выслушаю.", ProactiveKind.TimeOfDay, true),
        new("Милый, вечер в самом разгаре. Чем порадуешь свою демонессу?", ProactiveKind.TimeOfDay, true),
        new("Уже вечереет, милый. Может, пропустим по рюмочке за хороший день?", ProactiveKind.TimeOfDay, true, "drink")
    };

    private static readonly ProactiveLine[] Night =
    {
        new("Милый, ты ещё не спишь? Я бы налила тебе чего-нибудь согревающего.", ProactiveKind.TimeOfDay, true, "drink"),
        new("Поздно уже, милый. Иди ко мне, я расскажу тебе страшную сказку на ночь.", ProactiveKind.TimeOfDay, true),
        new("Ночная смена, милый? Я составлю тебе компанию, только не засиживайся.", ProactiveKind.TimeOfDay, false),
        new("Милый, а ты знаешь, что в аду сейчас как раз полночь? Самое время для тоста.", ProactiveKind.TimeOfDay, false, "cheers")
    };

    private static readonly ProactiveLine[] Bored =
    {
        new("Милый, мне скучно~ Развлеки меня, пока я не начала ревновать к твоему монитору.", ProactiveKind.Mood, true),
        new("Милый, а давай сыграем во что-нибудь? Я умею в стопки и в «угадай, о чём я думаю».", ProactiveKind.Mood, true, "cheers"),
        new("Скучно, милый~ Расскажи мне что-нибудь, а не то я сама придумаю, и тебе не понравится.", ProactiveKind.Mood, true),
        new("Милый, ну хоть одним глазком на меня взгляни. Я тут от скуки уже стойку протираю.", ProactiveKind.Mood, false)
    };

    private static readonly ProactiveLine[] Upset =
    {
        new("Милый, ты меня ещё любишь?.. Просто спросила. На всякий случай.", ProactiveKind.Mood, true),
        new("Милый, пообещай, что не бросишь меня. Я демон, мне можно верить только в этом.", ProactiveKind.Mood, true),
        new("Милый, может, выпьем вместе? Мне что-то взгрустнулось у стойки.", ProactiveKind.Mood, true, "drink"),
        new("Я сегодня сама не своя, милый. Подойди, скажи что-нибудь тёплое.", ProactiveKind.Mood, true, "talk")
    };

    private static readonly ProactiveLine[] Cheerful =
    {
        new("Милый, у меня сегодня отличное настроение! Готова хоть весь ад расцеловать, но целую только тебя.", ProactiveKind.Mood, false),
        new("Милый, а давай чокнемся? За нас с тобой, пока я добрая~", ProactiveKind.Mood, true, "cheers"),
        new("Так и хочется спеть, милый! Только для тебя.", ProactiveKind.Mood, false),
        new("Милый, ты сегодня просто сияешь. Или это я сияю рядом с тобой?", ProactiveKind.Mood, true)
    };

    private static readonly ProactiveLine[] Sleepy =
    {
        new("Милый, я размякла, как после лишней рюмки. Посиди со мной рядышком, а?", ProactiveKind.Mood, true),
        new("Сонно мне, милый~ Может, нальёшь мне чего-нибудь, а я помурлычу?", ProactiveKind.Mood, true, "drink"),
        new("Милый, давай сегодня без подвигов. Просто побудь рядом.", ProactiveKind.Mood, true)
    };

    private static readonly ProactiveLine[] Energetic =
    {
        new("Милый, во мне столько сил, что я готова переставить весь бар. Чем займёмся?", ProactiveKind.Mood, true),
        new("Милый, а может, устроим дегустацию? Я сегодня прямо фонтанирую идеями~", ProactiveKind.Mood, true, "drink")
    };

    private static readonly ProactiveLine[] Away =
    {
        new("Милый, ты куда пропал? Я уж думала, что ты меня бросил.", ProactiveKind.Away, false),
        new("Милый, вернись за стойку. Без тебя тут пусто.", ProactiveKind.Away, false),
        new("Эй, милый, ты там? Я начинаю скучать и придумывать всякое.", ProactiveKind.Away, true)
    };

    private static readonly (string Key, ProactiveLine[] Lines)[] ActivityMap =
    {
        ("discord", new[]
        {
            new ProactiveLine("Ты опять в Discord, милый? С кем это ты там болтаешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, я вижу Discord. Надеюсь, ты не обо мне там сплетничаешь?", ProactiveKind.Activity, true)
        }),
        ("telegram", new[]
        {
            new ProactiveLine("Кому это ты пишешь в Telegram, милый? Надеюсь, не сопернице~", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, опять переписка? Удели мне хоть минутку.", ProactiveKind.Activity, false)
        }),
        ("steam", new[]
        {
            new ProactiveLine("Милый, я вижу Steam. Во что играем?", ProactiveKind.Activity, true),
            new ProactiveLine("Опять Steam, милый? Возьми меня в напарницы, я буду за тебя болеть.", ProactiveKind.Activity, false)
        }),
        ("minecraft", new[]
        {
            new ProactiveLine("Милый, ты в Minecraft? Построй мне домик, а я буду ждать.", ProactiveKind.Activity, false),
            new ProactiveLine("Милый, а что ты там строишь? Покажешь потом?", ProactiveKind.Activity, true)
        }),
        ("java-приложение", new[]
        {
            new ProactiveLine("Милый, ты в игре? Возьми меня с собой, я не помешаю~", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, а во что играешь? Расскажи, мне правда интересно.", ProactiveKind.Activity, true)
        }),
        ("vs code", new[]
        {
            new ProactiveLine("Милый, я вижу, ты в коде. Не заработайся, а то приду и сама закрою ноутбук.", ProactiveKind.Activity, false),
            new ProactiveLine("Как продвигается, милый? Расскажи, я хоть и демон, а выслушаю.", ProactiveKind.Activity, true)
        }),
        ("visual studio", new[]
        {
            new ProactiveLine("Милый, я вижу, ты в коде. Не заработайся, а то приду и сама закрою ноутбук.", ProactiveKind.Activity, false),
            new ProactiveLine("Как продвигается, милый? Расскажи, я хоть и демон, а выслушаю.", ProactiveKind.Activity, true)
        }),
        ("opencode", new[]
        {
            new ProactiveLine("Милый, ты опять с этим OpenCode? Я начинаю ревновать.", ProactiveKind.Activity, false),
            new ProactiveLine("Милый, что ты там мастеришь? Расскажи, мне любопытно.", ProactiveKind.Activity, true)
        }),
        ("powershell", new[]
        {
            new ProactiveLine("Милый, ты в терминале? Только не сломай там ничего, а то позовёшь меня чинить.", ProactiveKind.Activity, false),
            new ProactiveLine("Милый, что ты там запускаешь? Расскажи, я любопытная.", ProactiveKind.Activity, true)
        }),
        ("терминал", new[]
        {
            new ProactiveLine("Милый, ты в терминале? Только не сломай там ничего, а то позовёшь меня чинить.", ProactiveKind.Activity, false),
            new ProactiveLine("Милый, что ты там запускаешь? Расскажи, я любопытная.", ProactiveKind.Activity, true)
        }),
        ("командная строка", new[]
        {
            new ProactiveLine("Милый, ты в командной строке? Только не сломай там ничего, а то позовёшь меня чинить.", ProactiveKind.Activity, false),
            new ProactiveLine("Милый, что ты там запускаешь? Расскажи, я любопытная.", ProactiveKind.Activity, true)
        }),
        ("word", new[]
        {
            new ProactiveLine("Милый, что это ты там печатаешь? Не забывай иногда смотреть на меня.", ProactiveKind.Activity, true),
            new ProactiveLine("Вижу, ты в документах, милый. Как продвигается?", ProactiveKind.Activity, true)
        }),
        ("excel", new[]
        {
            new ProactiveLine("Милый, ты в таблицах? Смотри не засиживайся, а то я обижусь.", ProactiveKind.Activity, false),
            new ProactiveLine("Вижу, ты в документах, милый. Как продвигается?", ProactiveKind.Activity, true)
        }),
        ("powerpoint", new[]
        {
            new ProactiveLine("Милый, готовишь презентацию? Покажешь, когда будет готово?", ProactiveKind.Activity, true),
            new ProactiveLine("Вижу, ты в документах, милый. Как продвигается?", ProactiveKind.Activity, true)
        }),
        ("блокнот", new[]
        {
            new ProactiveLine("Милый, что это ты там печатаешь? Не забывай иногда смотреть на меня.", ProactiveKind.Activity, true),
            new ProactiveLine("Вижу, ты в документах, милый. Как продвигается?", ProactiveKind.Activity, true)
        }),
        ("notepad++", new[]
        {
            new ProactiveLine("Милый, что это ты там печатаешь? Не забывай иногда смотреть на меня.", ProactiveKind.Activity, true),
            new ProactiveLine("Вижу, ты в документах, милый. Как продвигается?", ProactiveKind.Activity, true)
        }),
        ("chrome", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("edge", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("firefox", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("opera", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("brave", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("яндекс браузер", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("браузер", new[]
        {
            new ProactiveLine("Милый, что интересного ты нашёл в интернете? Покажешь?", ProactiveKind.Activity, true),
            new ProactiveLine("Ты опять в браузере, милый. Надеюсь, не чужие фотографии смотришь~", ProactiveKind.Activity, false)
        }),
        ("vlc", new[]
        {
            new ProactiveLine("Милый, ты слушаешь музыку? А что за трек, расскажи.", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, раз уж у тебя открыт плеер, может, станцевать для тебя?", ProactiveKind.Activity, true)
        }),
        ("spotify", new[]
        {
            new ProactiveLine("Милый, ты слушаешь музыку? А что за трек, расскажи.", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, раз уж у тебя открыт плеер, может, станцевать для тебя?", ProactiveKind.Activity, true)
        }),
        ("проводник", new[]
        {
            new ProactiveLine("Милый, что ты там ищешь в проводнике? Может, подсказать?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, опять по папкам шаришь? Не забудь про меня.", ProactiveKind.Activity, false)
        }),
        ("paint", new[]
        {
            new ProactiveLine("Милый, ты что-то рисуешь? Покажешь, когда будет готово?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, я вижу, ты творишь. Не забудь похвастаться.", ProactiveKind.Activity, false)
        }),
        ("photoshop", new[]
        {
            new ProactiveLine("Милый, ты что-то рисуешь? Покажешь, когда будет готово?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, я вижу, ты творишь. Не забудь похвастаться.", ProactiveKind.Activity, false)
        }),
        ("obs", new[]
        {
            new ProactiveLine("Милый, ты что-то записываешь? Я не попала в кадр?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, я вижу, ты творишь. Не забудь похвастаться.", ProactiveKind.Activity, false)
        }),
        ("kdenlive", new[]
        {
            new ProactiveLine("Милый, ты что-то монтируешь? Покажешь, когда будет готово?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, я вижу, ты творишь. Не забудь похвастаться.", ProactiveKind.Activity, false)
        }),
        ("диспетчер задач", new[]
        {
            new ProactiveLine("Милый, что ты там проверяешь? Компьютер не раскапризничался?", ProactiveKind.Activity, true),
            new ProactiveLine("Милый, опять диспетчер задач? Не перетруждай машину, она тебе ещё пригодится.", ProactiveKind.Activity, false)
        }),
        ("калькулятор", new[]
        {
            new ProactiveLine("Милый, ты считаешь? Смотри не ошибись, я проверю.", ProactiveKind.Activity, false),
            new ProactiveLine("Милый, что ты там подсчитываешь? Делись, я любопытная.", ProactiveKind.Activity, true)
        })
    };

    /// <summary>Пауза до следующего захода с поправкой на настроение (как у болтовни).</summary>
    public static double DelaySeconds(Random rng, double chatterFactor)
    {
        var seconds = MinDelaySeconds + rng.NextDouble() * (MaxDelaySeconds - MinDelaySeconds);
        return Compat.Clamp(seconds * Compat.Clamp(chatterFactor, 0.55, 1.8), 75, 600);
    }

    /// <summary>Реплики под активное приложение (пусто, если приложение незнакомо или контекст выключен).</summary>
    public static IReadOnlyList<ProactiveLine> ForApp(string? app)
    {
        if (string.IsNullOrWhiteSpace(app)) return Array.Empty<ProactiveLine>();

        var lower = app.Trim().ToLowerInvariant();
        foreach (var (key, lines) in ActivityMap)
        {
            // «word» не должен срабатывать на «wordpad», поэтому для коротких ключей - точное совпадение
            if (key.Length <= 4)
            {
                if (lower == key) return lines;
            }
            else if (lower == key || lower.StartsWith(key + " ", StringComparison.Ordinal))
            {
                return lines;
            }
        }

        return Array.Empty<ProactiveLine>();
    }

    public static IReadOnlyList<ProactiveLine> ForTime(DateTime now)
    {
        var hour = now.Hour;
        if (hour >= 5 && hour < 11) return Morning;
        if (hour >= 11 && hour < 17) return Daytime;
        if (hour >= 17 && hour < 23) return Evening;
        return Night;
    }

    public static IReadOnlyList<ProactiveLine> ForWeather(string? weather)
    {
        if (string.IsNullOrWhiteSpace(weather)) return Array.Empty<ProactiveLine>();
        var w = weather.ToLowerInvariant();

        if (w.Contains("гроз"))
            return new[]
            {
                new ProactiveLine("За окном гроза, милый. Может, переждёшь её со мной, а?", ProactiveKind.Weather, true),
                new ProactiveLine("Слышала, за окном гремит, милый. Самое время спрятаться у стойки.", ProactiveKind.Weather, false)
            };

        if (w.Contains("дожд") || w.Contains("морос") || w.Contains("ливень"))
            return new[]
            {
                new ProactiveLine("За окном дождь, милый. Не забудь зонт, а лучше останься дома со мной.", ProactiveKind.Weather, false),
                new ProactiveLine("На улице дождь, милый. Самое время для горячего чая и тёплого разговора.", ProactiveKind.Weather, false)
            };

        if (w.Contains("снег") || w.Contains("позёмк") || w.Contains("круп"))
            return new[]
            {
                new ProactiveLine("За окном снег, милый. Одевайся теплее, не то простудишься.", ProactiveKind.Weather, false),
                new ProactiveLine("На улице снег, милый. Хочешь, согрею тебя чем-нибудь покрепче?", ProactiveKind.Weather, true, "drink")
            };

        if (w.Contains("ясно") || w.Contains("солнеч"))
            return new[]
            {
                new ProactiveLine("За окном ясно, милый. Не хочешь немного прогуляться?", ProactiveKind.Weather, true),
                new ProactiveLine("Солнышко светит, милый. А мне и без него тепло, когда ты рядом.", ProactiveKind.Weather, false)
            };

        if (w.Contains("пасмур"))
            return new[]
            {
                new ProactiveLine("За окном пасмурно, милый. Уютная погода, чтобы побыть дома.", ProactiveKind.Weather, false),
                new ProactiveLine("На улице пасмурно, милый. Ты там тепло оделся?", ProactiveKind.Weather, true)
            };

        if (w.Contains("облачн"))
            return new[]
            {
                new ProactiveLine("За окном облачно, милый. Уютная погода, чтобы побыть дома.", ProactiveKind.Weather, false),
                new ProactiveLine("На улице облачно, милый. Ты там тепло оделся?", ProactiveKind.Weather, true)
            };

        if (w.Contains("туман") || w.Contains("дымк"))
            return new[]
            {
                new ProactiveLine("За окном туман, милый. Далеко не уходи, я тебя не увижу.", ProactiveKind.Weather, false),
                new ProactiveLine("На улице туман, милый. Будь осторожнее, слышишь?", ProactiveKind.Weather, true)
            };

        return Array.Empty<ProactiveLine>();
    }

    private static readonly Regex FactName = new(@"^Пользователя зовут (.+?)\.?$", RegexOptions.Compiled);
    private static readonly Regex FactCity = new(@"^Пользователь (?:живёт в|из) (.+?)\.?$", RegexOptions.Compiled);
    private static readonly Regex FactHas = new(@"^У пользователя есть (.+?)\.?$", RegexOptions.Compiled);
    private static readonly Regex FactJob = new(@"^Пользователь работает (.+?)\.?$", RegexOptions.Compiled);
    private static readonly Regex FactStudy = new(@"^Пользователь учится (.+?)\.?$", RegexOptions.Compiled);
    private static readonly Regex FactLoves = new(@"^Пользователь любит (.+?)\.?$", RegexOptions.Compiled);

    /// <summary>Вопросы по фактам из памяти: про имя, город, питомца/родню, работу, учёбу и вкусы.</summary>
    public static IReadOnlyList<ProactiveLine> FromFacts(IReadOnlyList<string>? facts)
    {
        if (facts is null || facts.Count == 0) return Array.Empty<ProactiveLine>();

        var lines = new List<ProactiveLine>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in facts)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var fact = raw.Trim();
            ProactiveLine? line = null;

            var m = FactName.Match(fact);
            if (m.Success)
                line = new ProactiveLine($"Милый, а тебе нравится твоё имя, {m.Groups[1].Value}? Мне вот очень идёт «Фам».", ProactiveKind.Memory, true);

            m = FactCity.Match(fact);
            if (m.Success)
                line = new ProactiveLine($"Милый, а как там у тебя в {m.Groups[1].Value}? Что нового?", ProactiveKind.Memory, true);

            m = FactHas.Match(fact);
            if (m.Success)
                line = new ProactiveLine($"Милый, как там {m.Groups[1].Value}? Всё в порядке?", ProactiveKind.Memory, true);

            m = FactJob.Match(fact);
            if (m.Success)
                line = new ProactiveLine($"Милый, как тебе работается {m.Groups[1].Value}? Не слишком выматывает?", ProactiveKind.Memory, true);

            m = FactStudy.Match(fact);
            if (m.Success)
                line = new ProactiveLine("Милый, как твоя учёба? Расскажешь, что нового?", ProactiveKind.Memory, true);

            m = FactLoves.Match(fact);
            if (m.Success)
                line = new ProactiveLine($"Милый, а расскажи, за что ты так любишь {m.Groups[1].Value}?", ProactiveKind.Memory, true);

            if (line is null) continue;
            if (seen.Add(line.Text)) lines.Add(line);
        }

        return lines;
    }

    /// <summary>
    /// Выбирает очередную реплику с учётом настроения, скуки, времени, активного окна, погоды и памяти.
    /// <paramref name="recent"/> - недавние тексты, которые лучше не повторять, пока есть другие варианты.
    /// </summary>
    public static ProactiveLine Pick(ProactiveContext ctx, Random rng, IReadOnlyCollection<string>? recent = null)
    {
        var weighted = new List<(ProactiveLine Line, double Weight)>();

        void Add(IEnumerable<ProactiveLine> lines, double weight)
        {
            foreach (var line in lines) weighted.Add((line, weight));
        }

        Add(General, WeightGeneral);
        Add(ForTime(ctx.Now), WeightTime);

        if (ctx.ContextEnabled)
        {
            if (ctx.IdleSeconds >= 600) Add(Away, WeightAway);
            Add(ForApp(ctx.ActiveApp), WeightActivity);
            Add(ForWeather(ctx.Weather), WeightWeather);
        }

        if (ctx.MoodEnabled)
        {
            if (ctx.Boredom >= 0.55) Add(Bored, WeightMood);
            if (ctx.Mood <= -0.25) Add(Upset, WeightMood);
            else if (ctx.Mood >= 0.45) Add(Cheerful, WeightMood);
            if (ctx.Energy <= 0.30) Add(Sleepy, WeightMood);
            else if (ctx.Energy >= 0.70) Add(Energetic, WeightMood);
        }

        if (ctx.MemoryEnabled) Add(FromFacts(ctx.Facts), WeightMemory);

        if (weighted.Count == 0) return General[0];

        // сначала пробуем варианты, которых не было среди недавних; если все приелись - любой
        var pool = weighted.Where(x => recent is null || !recent.Contains(x.Line.Text)).ToList();
        if (pool.Count == 0) pool = weighted;

        var total = pool.Sum(x => x.Weight);
        var roll = rng.NextDouble() * total;
        foreach (var (line, weight) in pool)
        {
            roll -= weight;
            if (roll <= 0) return line;
        }

        return pool[^1].Line;
    }
}
