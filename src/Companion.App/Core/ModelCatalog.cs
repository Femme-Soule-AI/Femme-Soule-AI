using System.Globalization;

namespace Companion.Core;

/// <summary>Для чего предназначен вариант модели в выпадающем списке настроек.</summary>
public enum ModelPurpose
{
    Chat,
    Vision,
    Cloud
}

/// <summary>
/// Один вариант в списке моделей: точное имя для API, требования к железу и краткое назначение.
/// </summary>
public sealed record ModelOption(
    string Id,
    string Title,
    double VramGb,
    double RamGb,
    double DiskGb,
    string Description,
    ModelPurpose Purpose)
{
    /// <summary>Модель из settings.json, которой нет в каталоге рекомендаций.</summary>
    public bool IsCustom { get; init; }

    /// <summary>Пустой черновик: показываем подсказку вместо модели.</summary>
    public bool IsPlaceholder { get; init; }

    public bool IsCloud => Purpose == ModelPurpose.Cloud;

    public string DiskLabel => DiskGb.ToString("0.0", CultureInfo.InvariantCulture) + " ГБ";

    /// <summary>Строка про железо для подробной подсказки под списком.</summary>
    public string Hardware
    {
        get
        {
            if (IsPlaceholder) return "Модель пока не выбрана";
            if (IsCloud) return "Облако · интернет + API-ключ · без нагрузки на ПК";
            if (IsCustom) return "Своя модель · требования зависят от размера и квантования";
            return $"Видеокарта от {VramGb.ToString("0.#", CultureInfo.InvariantCulture)} ГБ · " +
                   $"ОЗУ от {RamGb.ToString("0.#", CultureInfo.InvariantCulture)} ГБ · на диске {DiskLabel}";
        }
    }

    /// <summary>Короткая строка про железо для закрытого списка.</summary>
    public string HardwareShort
    {
        get
        {
            if (IsPlaceholder) return "выбери модель из списка";
            if (IsCustom) return $"{Id} · требования зависят от размера";
            if (IsCloud) return "Облако · без нагрузки на ПК";
            return $"{VramGb.ToString("0.#", CultureInfo.InvariantCulture)}+ ГБ видеопамяти · " +
                   $"{RamGb.ToString("0.#", CultureInfo.InvariantCulture)}+ ГБ ОЗУ · диск {DiskLabel}";
        }
    }

    /// <summary>Последняя строка подсказки: как скачать локальную модель или где взять ключ для облака.</summary>
    public string Hint
    {
        get
        {
            if (IsPlaceholder) return "Выбери модель из списка: для каждой указано железо и назначение.";
            if (IsCloud) return "Адрес и API-ключ - в полях выше. Модель должна быть доступна у твоего провайдера.";
            if (IsCustom) return $"Проверь, что модель скачана: ollama pull {Id}";
            return $"Скачать один раз: ollama pull {Id}";
        }
    }
}

/// <summary>
/// Каталог моделей для выпадающих списков окна настроек: разговорные локальные, зрячие локальные
/// и облачные. У каждого варианта есть точное имя для API, требования к железу и краткое описание,
/// для чего модель лучше подходит. Чистые данные без WPF - проверяются тестами.
/// </summary>
public static class ModelCatalog
{
    public static readonly IReadOnlyList<ModelOption> LocalChat = new ModelOption[]
    {
        new("qwen2.5:3b-instruct", "Qwen2.5 3B Instruct", 4, 8, 1.9,
            "Рекомендуется Фам: лучший баланс скорости и качества для 4-8 ГБ видеопамяти.",
            ModelPurpose.Chat),
        new("qwen2.5:0.5b-instruct", "Qwen2.5 0.5B Instruct", 2, 8, 0.4,
            "Самая лёгкая и быстрая: для слабых ПК и ноутбуков. Хороша для коротких реплик, но путается в сложных вопросах.",
            ModelPurpose.Chat),
        new("qwen2.5:1.5b-instruct", "Qwen2.5 1.5B Instruct", 3, 8, 1.0,
            "Быстрая и неприхотливая для видеокарт от 4 ГБ. Понимает простые просьбы, но уступает 3B в связности.",
            ModelPurpose.Chat),
        new("llama3.2:3b", "Llama 3.2 3B", 4, 8, 2.0,
            "Быстрая и лёгкая модель от Meta для коротких живых реплик; русский понимает чуть хуже Qwen.",
            ModelPurpose.Chat),
        new("qwen3:4b-instruct", "Qwen3 4B Instruct", 6, 12, 2.5,
            "Новее Qwen2.5: лучше следует инструкциям и рассуждает; советуется видеокарта от 6 ГБ.",
            ModelPurpose.Chat),
        new("gemma3:4b", "Gemma 3 4B", 6, 12, 3.4,
            "Аккуратно следует инструкциям и понимает русский; умеет смотреть картинки, но для экрана лучше отдельная зрячая модель.",
            ModelPurpose.Chat),
        new("qwen2.5:7b-instruct", "Qwen2.5 7B Instruct", 8, 16, 4.7,
            "Заметно умнее и связнее ведёт диалог; нужна видеокарта от 8 ГБ.",
            ModelPurpose.Chat),
        new("llama3.1:8b", "Llama 3.1 8B", 8, 16, 4.9,
            "Универсальная модель для разговоров и вопросов; нужна видеокарта от 8 ГБ.",
            ModelPurpose.Chat),
        new("mistral:7b-instruct", "Mistral 7B Instruct", 8, 16, 4.4,
            "Классика для текста и коротких ответов; хорошо держит инструкции на 8 ГБ видеопамяти.",
            ModelPurpose.Chat),
        new("qwen2.5:14b-instruct", "Qwen2.5 14B Instruct", 12, 24, 9.0,
            "Ещё умнее и лучше держит контекст; для видеокарт 12+ ГБ, например RTX 3060 12 ГБ.",
            ModelPurpose.Chat)
    };

    public static readonly IReadOnlyList<ModelOption> LocalVision = new ModelOption[]
    {
        new("qwen3-vl:8b-instruct", "Qwen3-VL 8B Instruct", 8, 16, 6.2,
            "Рекомендуется Фам: лучше всех читает текст и детали скриншотов, понимает игры; советуется видеокарта 8-12 ГБ.",
            ModelPurpose.Vision),
        new("qwen3-vl:2b-instruct", "Qwen3-VL 2B Instruct", 4, 8, 1.9,
            "Самая лёгкая зрячая модель: опишет крупные объекты и простой экран, но мелкий текст может не разобрать.",
            ModelPurpose.Vision),
        new("granite3.2-vision:2b", "Granite 3.2 Vision 2B", 4, 8, 2.4,
            "Лёгкая модель для слабых ПК: подойдёт для общего описания картинки, а не для чтения текста.",
            ModelPurpose.Vision),
        new("qwen2.5vl:3b", "Qwen2.5-VL 3B", 5, 8, 3.2,
            "Компактная и быстрая для 6-8 ГБ видеопамяти: находит объекты, но мелкий текст читает хуже Qwen3-VL.",
            ModelPurpose.Vision),
        new("qwen3-vl:4b-instruct", "Qwen3-VL 4B Instruct", 6, 12, 3.3,
            "Быстрая и умеренная: читает надписи интерфейса и описывает игры на видеокартах 6-8 ГБ.",
            ModelPurpose.Vision),
        new("gemma3:4b", "Gemma 3 4B", 6, 12, 3.4,
            "Быстрая универсальная модель: неплохо опишет картинку, но мелкий текст на экране читает хуже Qwen3-VL.",
            ModelPurpose.Vision),
        new("llava:7b", "LLaVA 7B", 6, 12, 4.7,
            "Классическая зрячая модель для простого описания; текст с экрана читает заметно хуже новых.",
            ModelPurpose.Vision),
        new("qwen2.5vl:7b", "Qwen2.5-VL 7B", 8, 16, 6.0,
            "Хорошо видит детали и читает текст; надёжный вариант для 8-10 ГБ видеопамяти.",
            ModelPurpose.Vision),
        new("minicpm-v:8b", "MiniCPM-V 8B", 8, 16, 5.5,
            "Заточена под распознавание текста и документов: полезна, если нужно читать надписи на экране.",
            ModelPurpose.Vision),
        new("llama3.2-vision:11b", "Llama 3.2 Vision 11B", 12, 16, 7.8,
            "Мощная и подробная, но медленнее; нужна видеокарта от 12 ГБ.",
            ModelPurpose.Vision)
    };

    public static readonly IReadOnlyList<ModelOption> CloudChat = new ModelOption[]
    {
        new("gpt-4o-mini", "GPT-4o mini", 0, 0, 0,
            "Дёшево и быстро для повседневных разговоров; хороший старт в облаке.",
            ModelPurpose.Cloud),
        new("gpt-4.1-mini", "GPT-4.1 mini", 0, 0, 0,
            "Умнее и лучше держит длинный контекст при умеренной цене.",
            ModelPurpose.Cloud),
        new("gpt-4.1-nano", "GPT-4.1 nano", 0, 0, 0,
            "Самая быстрая и дешёвая в линейке GPT-4.1 - для простых коротких реплик.",
            ModelPurpose.Cloud),
        new("gpt-4o", "GPT-4o", 0, 0, 0,
            "Флагман OpenAI: самое сильное качество ответов, но дороже.",
            ModelPurpose.Cloud),
        new("deepseek-chat", "DeepSeek V3", 0, 0, 0,
            "Сильна в рассуждениях, фактах и коде; недорогая и популярна у OpenAI-совместимых провайдеров.",
            ModelPurpose.Cloud),
        new("gemini-2.0-flash", "Gemini 2.0 Flash", 0, 0, 0,
            "Быстрая и недорогая модель Google для фактов и повседневных вопросов.",
            ModelPurpose.Cloud),
        new("claude-3-5-haiku-latest", "Claude 3.5 Haiku", 0, 0, 0,
            "Быстрая и аккуратная модель Anthropic для разговоров.",
            ModelPurpose.Cloud)
    };

    /// <summary>Список разговорных моделей для выбранного провайдера: local - Ollama, cloud - API.</summary>
    public static IReadOnlyList<ModelOption> ChatFor(string? provider) =>
        IsCloud(provider) ? CloudChat : LocalChat;

    public static ModelOption? FindChat(string? model, string? provider = "local")
    {
        var id = (model ?? "").Trim();
        if (id.Length == 0) return null;
        return ChatFor(provider).FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public static ModelOption? FindVision(string? model)
    {
        var id = (model ?? "").Trim();
        if (id.Length == 0) return null;
        return LocalVision.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Варианты для списка «Модель для разговора»: каталог выбранного провайдера,
    /// а если текущее значение из settings.json не из каталога - оно остаётся первой строкой «Своя модель».
    /// </summary>
    public static IReadOnlyList<ModelOption> ChatChoices(string? current, string? provider)
    {
        var cloud = IsCloud(provider);
        var list = cloud ? CloudChat : LocalChat;
        var id = (current ?? "").Trim();
        var purpose = cloud ? ModelPurpose.Cloud : ModelPurpose.Chat;

        if (id.Length == 0)
            return new[] { Placeholder(purpose) }.Concat(list).ToArray();

        return list.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
            ? list
            : new[] { Custom(id, purpose, cloud) }.Concat(list).ToArray();
    }

    /// <summary>Варианты для списка «Зрячая модель»: каталог плюс текущее значение, если его нет в каталоге.</summary>
    public static IReadOnlyList<ModelOption> VisionChoices(string? current)
    {
        var id = (current ?? "").Trim();
        if (id.Length == 0)
            return new[] { Placeholder(ModelPurpose.Vision) }.Concat(LocalVision).ToArray();

        return LocalVision.Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
            ? LocalVision
            : new[] { Custom(id, ModelPurpose.Vision, cloud: false) }.Concat(LocalVision).ToArray();
    }

    private static bool IsCloud(string? provider) =>
        string.Equals((provider ?? "").Trim(), "cloud", StringComparison.OrdinalIgnoreCase);

    private static ModelOption Placeholder(ModelPurpose purpose) =>
        new("", "Модель не выбрана", 0, 0, 0,
            "Выбери модель из списка - для каждой указано, сколько нужно железа и для чего она лучше.",
            purpose)
        {
            IsPlaceholder = true
        };

    private static ModelOption Custom(string id, ModelPurpose purpose, bool cloud) =>
        new(id, "Своя модель", 0, 0, 0,
            cloud
                ? "Этой модели нет среди облачных рекомендаций. Выбери модель из списка или проверь, что она доступна у твоего провайдера."
                : purpose == ModelPurpose.Vision
                    ? "Этой модели нет среди зрячих рекомендаций. Проверь, что она скачана в Ollama и умеет смотреть картинки."
                    : "Этой модели нет среди локальных рекомендаций. Выбери модель из списка или проверь, что она скачана в Ollama.",
            purpose)
        {
            IsCustom = true
        };
}
