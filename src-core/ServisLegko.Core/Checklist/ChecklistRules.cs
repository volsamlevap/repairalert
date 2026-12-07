namespace ServisLegko.Core.Checklist;

/// <summary>Правила заполнения чеклиста (ТЗ раздел 6): порядок диагностики,
/// обязательность, «Всё исправно», «Устройство не включается», блокировки сохранения.
/// Состояния передаются словарём itemId → ItemState (пустые отсутствуют или Empty).</summary>
public static class ChecklistRules
{
    public static ItemState StateOf(IReadOnlyDictionary<string, ItemState> states, string itemId) =>
        states.TryGetValue(itemId, out var state) ? state : ItemState.Empty;

    /// <summary>Все пункты обязательной группы «Диагностика» отмечены (не пустые).</summary>
    public static bool DiagComplete(ChecklistConfig config, IReadOnlyDictionary<string, ItemState> states)
    {
        var diag = config.DiagGroup;
        if (diag is null) return true;
        return diag.Items.All(item => StateOf(states, item.Id) != ItemState.Empty);
    }

    /// <summary>Группа доступна: диагностика — всегда; остальные — после трёх пунктов диагностики.</summary>
    public static bool IsGroupEnabled(ChecklistConfig config, IReadOnlyDictionary<string, ItemState> states,
        ChecklistGroupConfig group) => group.Mandatory || DiagComplete(config, states);

    /// <summary>Пункт доступен для отметки. Внутри диагностики — строго по порядку
    /// (пункт доступен, когда все предыдущие отмечены); вне диагностики — когда группа активна.</summary>
    public static bool IsItemEnabled(ChecklistConfig config, IReadOnlyDictionary<string, ItemState> states,
        ChecklistItemConfig item)
    {
        var group = config.Groups.FirstOrDefault(g => g.Items.Any(i => i.Id == item.Id));
        if (group is null || !IsGroupEnabled(config, states, group)) return false;
        if (!group.Mandatory) return true;
        foreach (var previous in group.Items)
        {
            if (previous.Id == item.Id) return true;
            if (StateOf(states, previous.Id) == ItemState.Empty) return false;
        }
        return true;
    }

    /// <summary>Можно ли выбрать «— Не проверить» у пункта (у «Перезагрузки» — нельзя).</summary>
    public static bool CanSetNa(ChecklistItemConfig item) => item.AllowNa;

    /// <summary>«Всё исправно»: ставит ✓ только непомеченным пунктам группы.
    /// На диагностику не действует (false). Возвращает false, если операция запрещена.</summary>
    public static bool ApplyAllOk(ChecklistGroupConfig group, IDictionary<string, ItemState> states)
    {
        if (group.Mandatory || !group.BulkOk) return false;
        foreach (var item in group.Items)
            if (!states.TryGetValue(item.Id, out var state) || state == ItemState.Empty)
                states[item.Id] = ItemState.Ok;
        return true;
    }

    /// <summary>«Устройство не включается» (ТЗ раздел 6): diag.reboot = ✕, остальные пункты
    /// диагностики и все функциональные пункты = —. Внешний вид (группа body) мастер
    /// отмечает вручную — её не трогаем.</summary>
    public static void ApplyDeviceDead(ChecklistConfig config, IDictionary<string, ItemState> states)
    {
        foreach (var group in config.Groups)
        {
            foreach (var item in group.Items)
            {
                if (item.Id == "diag.reboot")
                    states[item.Id] = ItemState.Bad;
                else if (group.Mandatory || group.Id != "body")
                    states[item.Id] = item.AllowNa ? ItemState.Na : states[item.Id];
            }
        }
    }

    /// <summary>Незаполненные пункты (пустые) в порядке чеклиста.</summary>
    public static List<ChecklistItemConfig> MissingItems(ChecklistConfig config,
        IReadOnlyDictionary<string, ItemState> states) =>
        config.AllItems().Where(item => StateOf(states, item.Id) == ItemState.Empty).ToList();

    /// <summary>«Сохранить приёмку» нельзя, пока есть пустые пункты (ТЗ раздел 6).</summary>
    public static bool CanSaveIntake(ChecklistConfig config, IReadOnlyDictionary<string, ItemState> states) =>
        MissingItems(config, states).Count == 0;

    /// <summary>Ёмкость аккумулятора: допустимо целое 1–100 или пусто.</summary>
    public static bool IsBatteryValid(int? percent) => percent is null or >= 1 and <= 100;

    /// <summary>Собрать результат из состояний: все пункты чеклиста в порядке конфига,
    /// с title на момент заполнения (правки списка не ломают старые отчёты).</summary>
    public static List<ChecklistItemResult> BuildItems(ChecklistConfig config,
        IReadOnlyDictionary<string, ItemState> states,
        IReadOnlyDictionary<string, string>? comments = null,
        IReadOnlyDictionary<string, List<string>>? failedParts = null) =>
        config.AllItems().Select(item => new ChecklistItemResult
        {
            Id = item.Id,
            Title = item.Title,
            State = ChecklistStates.FromEnum(StateOf(states, item.Id)),
            Comment = comments is not null && comments.TryGetValue(item.Id, out var comment) &&
                      !string.IsNullOrWhiteSpace(comment) ? comment : null,
            FailedParts = failedParts is not null && failedParts.TryGetValue(item.Id, out var parts) &&
                          parts.Count > 0 ? new List<string>(parts) : null
        }).ToList();
}
