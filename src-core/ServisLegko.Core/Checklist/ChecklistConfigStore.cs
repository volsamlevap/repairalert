using System.Text.Json;

namespace ServisLegko.Core.Checklist;

/// <summary>Загрузка списка пунктов из checklist.config.json рядом с EXE (ТЗ раздел 4).
/// Файла нет или он повреждён — создаём с набором по умолчанию (18 пунктов, 7 групп).</summary>
public static class ChecklistConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Файл могут править вручную: регистр ключей не должен ломать загрузку
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Прочитать конфиг; при отсутствии или повреждении создать файл с набором
    /// по умолчанию и вернуть его. Сопоставление пунктов везде идёт по id.</summary>
    public static ChecklistConfig LoadOrCreateDefault(string path)
    {
        var text = TextFileStore.TryReadAllText(path);
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                var config = JsonSerializer.Deserialize<ChecklistConfig>(text, JsonOptions);
                if (config is not null && config.Groups.Count > 0) return config;
            }
            catch { }
        }
        var fallback = CreateDefault();
        try
        {
            TextFileStore.WriteAllTextAtomic(path,
                JsonSerializer.Serialize(fallback, JsonOptions));
        }
        catch { }
        return fallback;
    }

    /// <summary>Набор по умолчанию — таблица раздела 4 ТЗ: 18 пунктов в 7 группах,
    /// «Диагностика устройства» обязательная первая. Пунктов «Сеть/связь», «Найти iPhone»,
    /// MagSafe и приложений здесь сознательно нет (ТЗ раздел 17).</summary>
    public static ChecklistConfig CreateDefault() => new()
    {
        Version = 1,
        Groups = new List<ChecklistGroupConfig>
        {
            new()
            {
                Id = "diag", Title = "Диагностика устройства", Mandatory = true, BulkOk = false,
                Items = new List<ChecklistItemConfig>
                {
                    new()
                    {
                        Id = "diag.reboot", Title = "Перезагрузка", AllowNa = false,
                        Hint = "Выключить и включить устройство. Грузится без зависаний и самоперезагрузок."
                    },
                    new()
                    {
                        Id = "diag.parts", Title = "Детали и обслуживание",
                        Hint = "Настройки → Основные → Об этом устройстве → «Детали и обслуживание»"
                    },
                    new()
                    {
                        Id = "diag.crash", Title = "Журналы сбоев (краш-репорты)",
                        Hint = "Настройки → Конфиденциальность и безопасность → Аналитика и улучшения → Данные аналитики. Смотреть panic-full и повторяющиеся сбои."
                    }
                }
            },
            new()
            {
                Id = "body", Title = "Внешний вид",
                Items = new List<ChecklistItemConfig>
                {
                    new() { Id = "body.frame", Title = "Корпус и рамка", Hint = "Вмятины, сколы, царапины" },
                    new() { Id = "body.back", Title = "Задняя панель", Hint = "Трещины, сколы" },
                    new() { Id = "body.camglass", Title = "Стёкла камер", Hint = "Трещины, царапины" }
                }
            },
            new()
            {
                Id = "screen", Title = "Экран и сенсор",
                Items = new List<ChecklistItemConfig>
                {
                    new() { Id = "screen.image", Title = "Изображение и стекло", Hint = "Пятна, полосы, битые пиксели, яркость, True Tone" },
                    new() { Id = "screen.touch", Title = "Сенсор (touch)" },
                    new() { Id = "screen.biometric", Title = "Face ID / Touch ID" }
                }
            },
            new()
            {
                Id = "power", Title = "Питание",
                Items = new List<ChecklistItemConfig>
                {
                    new() { Id = "power.wired", Title = "Зарядка по кабелю" },
                    new() { Id = "power.wireless", Title = "Беспроводная зарядка", Hint = "Только заряд. Магниты MagSafe здесь не проверяются." }
                }
            },
            new()
            {
                Id = "audio", Title = "Звук и вибрация",
                Items = new List<ChecklistItemConfig>
                {
                    new() { Id = "audio.speakers", Title = "Динамики", Hint = "Нижний и разговорный" },
                    new() { Id = "audio.vibro", Title = "Вибромотор" }
                }
            },
            new()
            {
                Id = "cam", Title = "Камеры и микрофоны",
                Items = new List<ChecklistItemConfig>
                {
                    new()
                    {
                        Id = "cam.all", Title = "Камеры",
                        Info = "Снять короткое видео на каждый объектив и просмотреть: запуск, фокус, нет мусора и пятен",
                        Parts = new List<string> { "Основная", "Ультраширик", "Телефото", "Фронтальная" }
                    },
                    new()
                    {
                        Id = "cam.mic", Title = "Микрофоны",
                        Info = "Голосовая заметка; видео на фронтальную и основную камеры; прослушать",
                        Parts = new List<string> { "Нижний", "Фронтальный", "Задний" }
                    },
                    new()
                    {
                        Id = "cam.flash", Title = "Вспышка и фонарик",
                        Hint = "Фонарик из шторки, снимок со вспышкой"
                    }
                }
            },
            new()
            {
                Id = "ctrl", Title = "Кнопки и датчики",
                Items = new List<ChecklistItemConfig>
                {
                    new() { Id = "ctrl.buttons", Title = "Кнопки и переключатель", Hint = "Питание, громкость, переключатель звука / Action Button" },
                    new() { Id = "ctrl.sensors", Title = "Датчики", Hint = "Приближения, ориентации" }
                }
            }
        }
    };
}
