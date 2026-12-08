namespace ServisLegko.Core.Checklist;

/// <summary>Состояние пункта чеклиста (ТЗ раздел 6): пусто — не отмечено,
/// Ok — ✓ исправно, Bad — ✕ неисправно, Na — — не проверить.</summary>
public enum ItemState
{
    Empty = 0,
    Ok,
    Bad,
    Na
}

/// <summary>Датчики влаги (ТЗ раздел 5): три взаимоисключающих варианта.</summary>
public enum LiquidIndicator
{
    /// <summary>Ремонт без вскрытия: статус влаги не актуален, в сравнении не участвует.</summary>
    NotOpened = 0,
    /// <summary>Датчики влаги не сработали.</summary>
    Clean,
    /// <summary>Датчики влаги сработали.</summary>
    Triggered
}

// ---------- Конфигурация чеклиста (checklist.config.json, ТЗ раздел 10.1) ----------

public sealed class ChecklistConfig
{
    public int Version { get; set; } = 1;
    public List<ChecklistGroupConfig> Groups { get; set; } = new();

    /// <summary>Плоский список всех пунктов в порядке групп.</summary>
    public IEnumerable<ChecklistItemConfig> AllItems() => Groups.SelectMany(group => group.Items);

    public ChecklistItemConfig? FindItem(string itemId) =>
        AllItems().FirstOrDefault(item => item.Id == itemId);

    /// <summary>Обязательная группа «Диагностика устройства» — всегда первая (ТЗ раздел 4).</summary>
    public ChecklistGroupConfig? DiagGroup => Groups.FirstOrDefault(group => group.Mandatory);
}

public sealed class ChecklistGroupConfig
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Группа «Диагностика устройства»: всегда первая, пункты по порядку,
    /// «Всё исправно» на неё не действует (ТЗ раздел 6).</summary>
    public bool Mandatory { get; set; }
    /// <summary>Разрешена ли ссылка «Всё исправно» (ставит ✓ непомеченным пунктам группы).</summary>
    public bool BulkOk { get; set; } = true;
    public List<ChecklistItemConfig> Items { get; set; } = new();
}

public sealed class ChecklistItemConfig
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Серый текст-подсказка под пунктом.</summary>
    public string Hint { get; set; } = "";
    /// <summary>Текст значка «i» (например, у камер и микрофонов).</summary>
    public string Info { get; set; } = "";
    /// <summary>Можно ли выбрать «— Не проверить» (у «Перезагрузки» — нельзя).</summary>
    public bool AllowNa { get; set; } = true;
    /// <summary>Текст-подсказка в поле комментария пункта (пусто — стандартная фраза).</summary>
    public string CommentHint { get; set; } = "";
    /// <summary>Составной пункт: части, которые отмечаются при ✕ (камеры, микрофоны).</summary>
    public List<string>? Parts { get; set; }
    public bool HasParts => Parts is { Count: > 0 };
}

// ---------- Результат чеклиста (ТЗ раздел 10.2) ----------

/// <summary>Результат заполнения чеклиста. orderId — строковый идентификатор заявки
/// (JobId программы; в примере ТЗ был числовой — у нас заявки идентифицируются строкой).</summary>
public sealed class ChecklistResult
{
    public string OrderId { get; set; } = "";
    /// <summary>"intake" — приёмка, "final" — после ремонта.</summary>
    public string Phase { get; set; } = ChecklistPhaseNames.Intake;
    public DateTimeOffset SavedAt { get; set; }
    public string Master { get; set; } = "";
    public ChecklistDevice Device { get; set; } = new();
    public List<ChecklistItemResult> Items { get; set; } = new();
    public string? MasterComment { get; set; }
    public ChecklistMediaCount MediaCount { get; set; } = new();

    public ChecklistItemResult? FindItem(string itemId) =>
        Items.FirstOrDefault(item => item.Id == itemId);

    /// <summary>Ключ идемпотентности (ТЗ раздел 11): дубликаты отбрасываются у менеджера.</summary>
    public string DeduplicationKey() => ChecklistIdempotency.Key(OrderId, Phase, SavedAt);
}

public static class ChecklistPhaseNames
{
    public const string Intake = "intake";
    public const string Final = "final";
}

public sealed class ChecklistDevice
{
    public string Model { get; set; } = "";
    /// <summary>Цвет корпуса — вручную в шапке окна (в примере JSON ТЗ поля нет,
    /// но шапка его содержит; сохраняем для отчёта). Поле добавочное, старые файлы читаются.</summary>
    public string Color { get; set; } = "";
    /// <summary>Объём памяти («256 ГБ») — вручную в шапке окна.</summary>
    public string Memory { get; set; } = "";
    public string Imei { get; set; } = "";
    public int? BatteryPercent { get; set; }
    /// <summary>"notOpened" | "clean" | "triggered" (ТЗ раздел 10.2).</summary>
    public string LiquidIndicator { get; set; } = LiquidIndicatorNames.NotOpened;
    /// <summary>Комплектность одной строкой (SIM-лоток, чехол, плёнка).</summary>
    public string Accessories { get; set; } = "";
}

public static class LiquidIndicatorNames
{
    public const string NotOpened = "notOpened";
    public const string Clean = "clean";
    public const string Triggered = "triggered";
    // Приёмка 2.47+: мастер отмечает только внешние признаки влаги;
    // статус самих датчиков («не разбирался / не сработали / сработали»)
    // выбирается в проверке после ремонта, перед выдачей
    public const string Signs = "signs";
    public const string NoSigns = "noSigns";

    public static string FromEnum(LiquidIndicator value) => value switch
    {
        LiquidIndicator.Clean => Clean,
        LiquidIndicator.Triggered => Triggered,
        _ => NotOpened
    };
}

/// <summary>Запись пункта: хранит и id, и title на момент заполнения — правки
/// checklist.config.json не ломают старые заявки и отчёты (ТЗ раздел 10.2).</summary>
public sealed class ChecklistItemResult
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>"ok" | "bad" | "na" | "" (не отмечено — только в черновиках).</summary>
    public string State { get; set; } = "";
    public string? Comment { get; set; }
    /// <summary>У составных пунктов (камеры, микрофоны) — какие части неисправны.</summary>
    public List<string>? FailedParts { get; set; }

    public ItemState StateValue() => ChecklistStates.Parse(State);
}

public static class ChecklistStates
{
    public const string Ok = "ok";
    public const string Bad = "bad";
    public const string Na = "na";

    public static string FromEnum(ItemState state) => state switch
    {
        ItemState.Ok => Ok,
        ItemState.Bad => Bad,
        ItemState.Na => Na,
        _ => ""
    };

    public static ItemState Parse(string? state) => state switch
    {
        Ok => ItemState.Ok,
        Bad => ItemState.Bad,
        Na => ItemState.Na,
        _ => ItemState.Empty
    };
}

public sealed class ChecklistMediaCount
{
    public int Photos { get; set; }
    public int Videos { get; set; }
}
