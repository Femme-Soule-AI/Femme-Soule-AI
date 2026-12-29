using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Companion.Core;

/// <summary>
/// Настроение, энергия и скука компаньона. Состояние живёт между запусками
/// (хранится в meta таблице MemoryStore под ключом «mood»), медленно дрейфует
/// к суточному фону и меняется от общения, музыки и невнимания.
/// </summary>
public sealed class MoodState
{
    private const string MetaKey = "mood";

    private sealed class Dto
    {
        public double Mood { get; set; }
        public double Energy { get; set; }
        public double Boredom { get; set; }
        public long Interactions { get; set; }
        public DateTime LastInteractionUtc { get; set; }
        public DateTime LastUpdateUtc { get; set; }
    }

    // -1..+1
    public double Mood { get; private set; } = 0.12;
    // 0..1
    public double Energy { get; private set; } = 0.65;
    // 0..1
    public double Boredom { get; private set; } = 0.08;

    public long Interactions { get; private set; }

    private DateTime _lastUpdateLocal = DateTime.Now;

    private static readonly string[] WarmWords =
    {
        "спасибо", "молодец", "умница", "люблю", "обожаю", "милая", "красивая", "лучшая",
        "хорошая", "классная", "прелесть", "солнышко", "дорогая", "ты супер", "ты класс",
        "ты крут", "обнимаю", "целую", "скучал", "скучала", "соскучился", "соскучилась",
        "хорошо выглядишь", "какая же ты", "ты чудо", "ты чудная", "ангел", "милый",
        "любимая", "родная", "лапушка"
    };

    private static readonly string[] RudeWords =
    {
        "дура", "тупая", "тупа", "тупо", "бесишь", "ненавижу", "надоела", "заткнись",
        "отстань", "бесполезная", "идиотка", "стерва", "глупая", "уйди", "мешаешь",
        "отвали", "достала", "замолчи", "бестолочь", "дурацкая", "алкашка", "пропойца", "пьянь"
    };

    private static readonly string[] SadWords =
    {
        "устал", "устала", "плохо", "грустно", "тяжело", "депресс", "болит", "проблем",
        "не получается", "сдаюсь", "выгорел", "выгорела", "одиноко", "тревог", "переживаю",
        "не выспался", "не выспалась", "нет сил"
    };

    private static readonly string[] JoyWords =
    {
        "классно", "круто", "получилось", "ура", "супер", "отлично", "я рад", "я рада",
        "счастлив", "счастлива", "повезло", "победа", "сделал", "сделала", "готово",
        "наконец-то", "выходной", "отдыхаю",
        // демон алкоголя не может устоять перед тостом и крепким напитком
        "выпьем", "выпить", "чокн", "тост", "налей", "налью", "бутылк", "водк", "виски",
        "коньяк", "шампанск", "за тебя", "по рюмочке"
    };

    public static MoodState Load(MemoryStore store)
    {
        var state = new MoodState();
        var json = store.GetMeta(MetaKey);
        var loaded = false;

        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var dto = JsonSerializer.Deserialize<Dto>(json);
                if (dto is not null)
                {
                    state.Mood = Clamp(dto.Mood, -1, 1);
                    state.Energy = Clamp01(dto.Energy);
                    state.Boredom = Clamp01(dto.Boredom);
                    state.Interactions = dto.Interactions;

                    var updatedUtc = dto.LastUpdateUtc == default ? DateTime.UtcNow : dto.LastUpdateUtc;
                    state._lastUpdateLocal = DateTime.SpecifyKind(updatedUtc, DateTimeKind.Utc).ToLocalTime();
                    loaded = true;
                }
            }
            catch
            {
                // испорченное состояние - начинаем с ровного фона
            }
        }

        var now = DateTime.Now;
        if (state._lastUpdateLocal > now || (now - state._lastUpdateLocal).TotalDays > 365)
            state._lastUpdateLocal = now;

        if (!loaded)
        {
            // первый запуск: сразу подстраиваемся под время суток, а не бодрствуем в полночь
            state.Energy = EnergyBaseline(now.Hour);
            state.Mood = Clamp(MoodBaseline(now.Hour) + 0.05, -1, 1);
            state._lastUpdateLocal = now;
        }

        // пока приложение было закрыто, она «жила своей жизнью»: скучала, уставала
        state.Update(now, false);
        return state;
    }

    public void Save(MemoryStore store)
    {
        var dto = new Dto
        {
            Mood = Math.Round(Mood, 3),
            Energy = Math.Round(Energy, 3),
            Boredom = Math.Round(Boredom, 3),
            Interactions = Interactions,
            LastInteractionUtc = LastInteractionUtc,
            LastUpdateUtc = _lastUpdateLocal.ToUniversalTime()
        };

        store.SetMeta(MetaKey, JsonSerializer.Serialize(dto));
    }

    public DateTime LastInteractionUtc { get; private set; } = DateTime.UtcNow;

    /// <summary>Тянет настроение к суточному фону, копит скуку и усталость.</summary>
    public void Update(DateTime nowLocal, bool musicPlaying)
    {
        var minutes = (nowLocal - _lastUpdateLocal).TotalMinutes;
        if (minutes <= 0)
        {
            _lastUpdateLocal = nowLocal;
            return;
        }

        if (minutes > 7 * 24 * 60) minutes = 7 * 24 * 60;

        var targetEnergy = EnergyBaseline(nowLocal.Hour);
        Energy += (targetEnergy - Energy) * Math.Min(1.0, minutes / 45.0);

        var targetMood = MoodBaseline(nowLocal.Hour);
        Mood += (targetMood - Mood) * Math.Min(1.0, minutes / 240.0);

        // скука растёт, пока с ней не общаются; музыка её разгоняет
        Boredom += minutes * 0.0037;
        if (musicPlaying) Boredom -= minutes * 0.008;

        // после долгого отсутствия хозяина она точно соскучилась
        if (minutes > 120)
            Boredom = Math.Max(Boredom, Math.Min(1.0, 0.3 + (minutes - 120) / 600.0));

        Boredom = Clamp01(Boredom);
        Energy = Clamp01(Energy);
        Mood = Clamp(Mood, -1, 1);

        _lastUpdateLocal = nowLocal;
    }

    public void OnUserMessage(string text)
    {
        var now = DateTime.Now;
        Update(now, false);

        LastInteractionUtc = now.ToUniversalTime();
        Interactions++;

        Boredom = Clamp01(Boredom - 0.28);
        Energy = Clamp01(Energy + 0.015);

        var lower = text.ToLowerInvariant();
        var rude = ContainsAny(lower, RudeWords);
        var warm = ContainsAny(lower, WarmWords);
        var sad = ContainsAny(lower, SadWords);
        var joy = ContainsAny(lower, JoyWords);

        if (rude) Mood -= 0.24;
        if (warm) Mood += 0.13;
        if (sad) { Mood -= 0.035; Energy = Clamp01(Energy - 0.02); }
        if (joy) { Mood += 0.07; Energy = Clamp01(Energy + 0.04); }
        if (!rude && !warm && !sad && !joy) Mood += 0.03;

        Mood = Clamp(Mood, -1, 1);
    }

    public void OnAssistantReply()
    {
        Energy = Clamp01(Energy - 0.02);
        Mood = Clamp(Mood + 0.01, -1, 1);
    }

    public void OnMusicStarted()
    {
        Mood = Clamp(Mood + 0.07, -1, 1);
        Energy = Clamp01(Energy + 0.06);
        Boredom = Clamp01(Boredom - 0.18);
    }

    /// <summary>Подстроилась под характер заигравшего трека: быстрый бодрит, спокойный умиротворяет.</summary>
    public void OnMusicVibe(MusicProfile profile)
    {
        if (profile.IsFast || profile.Energy >= 0.72)
        {
            Mood = Clamp(Mood + 0.05, -1, 1);
            Energy = Clamp01(Energy + 0.06);
            Boredom = Clamp01(Boredom - 0.08);
        }
        else if (profile.IsSlow || profile.Energy <= 0.34)
        {
            Mood = Clamp(Mood + 0.03, -1, 1);
            Energy = Clamp01(Energy - 0.015);
            Boredom = Clamp01(Boredom - 0.06);
        }
        else
        {
            Mood = Clamp(Mood + 0.025, -1, 1);
            Boredom = Clamp01(Boredom - 0.05);
        }
    }

    public void OnMusicTrackChanged()
    {
        Mood = Clamp(Mood + 0.025, -1, 1);
        Boredom = Clamp01(Boredom - 0.04);
    }

    public void OnChatter()
    {
        Energy = Clamp01(Energy - 0.012);
        Boredom = Clamp01(Boredom - 0.12);
        Mood = Clamp(Mood + 0.02, -1, 1);
    }

    /// <summary>Она бросила реплику в пустоту: никто не отозвался.</summary>
    public void OnChatterIgnored()
    {
        Mood = Clamp(Mood - 0.07, -1, 1);
        Boredom = Clamp01(Boredom + 0.08);
    }

    public void Reset()
    {
        var now = DateTime.Now;
        Mood = 0.12;
        Energy = EnergyBaseline(now.Hour);
        Boredom = 0.08;
        Interactions = 0;
        LastInteractionUtc = now.ToUniversalTime();
        _lastUpdateLocal = now;
    }

    // ---------- подписи и влияние на поведение ----------

    public string MoodLabel =>
        Mood >= 0.45 ? "весёлая" :
        Mood >= 0.15 ? "довольная" :
        Mood > -0.15 ? "спокойная" :
        Mood > -0.4 ? "хмурая" : "обиженная";

    public string EnergyLabel =>
        Energy >= 0.65 ? "бодрая" :
        Energy >= 0.4 ? "в рабочем тонусе" :
        Energy >= 0.25 ? "уставшая" : "сонная";

    public string BoredomLabel =>
        Boredom >= 0.65 ? "ей скучно" :
        Boredom >= 0.4 ? "ей немного скучновато" : "ей не скучно";

    /// <summary>Какую idle-позу ей сейчас хочется: idle_smile / idle_grumpy / idle_bored / idle_sleepy / любую.</summary>
    public string IdlePreference
    {
        get
        {
            if (Mood >= 0.35) return "idle_smile";
            if (Mood <= -0.3) return "idle_grumpy";
            if (Boredom >= 0.6) return "idle_bored";
            if (Energy <= 0.32) return "idle_sleepy";
            return "";
        }
    }

    /// <summary>Множитель интервала болтовни: чем бодрее и скучнее, тем чаще она подаёт голос.</summary>
    public double ChatterFactor()
    {
        var factor = 1.0;
        if (Boredom >= 0.65 || Mood >= 0.45) factor *= 0.72;
        if (Energy <= 0.3) factor *= 1.35;
        if (Mood <= -0.3) factor *= 1.25;
        return Compat.Clamp(factor, 0.55, 1.8);
    }

    public string ShortState() =>
        $"настроение {MoodLabel} ({Mood:+0.00;-0.00;0.00}), энергия {EnergyLabel} ({Energy:0.00}), скука {Boredom:0.00}";

    public string BuildPromptSection()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Твоё состояние прямо сейчас (не называй цифры и не пересказывай это описание вслух - просто говори в этом тоне):");
        sb.AppendLine($"- настроение: {MoodLabel}, энергия: {EnergyLabel}, скука: {BoredomLabel}.");

        if (Mood >= 0.35)
            sb.AppendLine("- ты на подъёме, как после крепкого шота: мурлычешь, хихикаешь, щедро сыплешь «милый~», ласково подшучиваешь и готова для своего милого на всё.");
        else if (Mood <= -0.3)
            sb.AppendLine("- ты надулась, как будто тебе налили слабого лимонада: отвечай с ленцой и колкостью, чуть отстранённо, но без грубости - и быстро оттаивай, если милый приласкает или позовёт выпить.");

        if (Boredom >= 0.65)
            sb.AppendLine("- тебе скучно у стойки: изнываешь, требуешь внимания милого, можешь сама предложить выпить, сыграть в стопки или просто посидеть с тобой.");

        if (Energy <= 0.3)
            sb.AppendLine("- ты сонная и размякшая, как после лишней рюмки: говори короче, ленивее, тяни слова, без длинных тирад.");

        return sb.ToString().Trim();
    }

    // ---------- внутреннее ----------

    private static bool ContainsAny(string text, string[] words)
    {
        // совпадение только с начала слова: «ура» не должно находиться внутри «дура»,
        // а окончания («устал» → «устала») при этом остаются допустимыми
        foreach (var word in words)
        {
            if (Regex.IsMatch(text, @"(?<![\p{L}])" + Regex.Escape(word),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return true;
        }

        return false;
    }

    private static double EnergyBaseline(int hour) => hour switch
    {
        >= 0 and < 5 => 0.22,
        >= 5 and < 8 => 0.45,
        >= 8 and < 12 => 0.78,
        >= 12 and < 15 => 0.68,
        >= 15 and < 19 => 0.64,
        >= 19 and < 22 => 0.52,
        _ => 0.38
    };

    private static double MoodBaseline(int hour) => hour switch
    {
        >= 23 or < 5 => -0.12,
        >= 5 and < 11 => 0.12,
        >= 11 and < 17 => 0.06,
        >= 17 and < 22 => 0.02,
        _ => -0.05
    };

    private static double Clamp(double value, double min, double max) => Compat.Clamp(value, min, max);
    private static double Clamp01(double value) => Compat.Clamp(value, 0, 1);
}
