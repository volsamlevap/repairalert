namespace ServisLegko.Core.Checklist;

/// <summary>Метка сравнения «приёмка → после ремонта» (ТЗ раздел 7).</summary>
public enum ComparisonLabel
{
    None = 0,
    /// <summary>было неисправно → стало исправно.</summary>
    Fixed,
    /// <summary>было неисправно → осталось неисправно.</summary>
    NotFixed,
    /// <summary>было исправно → стало неисправно (комментарий обязателен).</summary>
    NewDefect
}

/// <summary>Сравнение чеклистов приёмки и «после ремонта» (ТЗ раздел 7).
/// Термины нейтральные: слова «регресс», «брак», «косяк», «вина» не используются (ТЗ раздел 17).</summary>
public static class ChecklistComparison
{
    /// <summary>Метка по паре состояний. na у приёмки — без метки, при любом результате.</summary>
    public static ComparisonLabel Compare(ItemState intake, ItemState final)
    {
        if (intake == ItemState.Empty || intake == ItemState.Na) return ComparisonLabel.None;
        if (final == ItemState.Empty || final == ItemState.Na) return ComparisonLabel.None;
        if (intake == ItemState.Bad && final == ItemState.Ok) return ComparisonLabel.Fixed;
        if (intake == ItemState.Bad && final == ItemState.Bad) return ComparisonLabel.NotFixed;
        if (intake == ItemState.Ok && final == ItemState.Bad) return ComparisonLabel.NewDefect;
        return ComparisonLabel.None; // ok → ok
    }

    /// <summary>«Не устранено» специально без текста (2.47): было ✕ и осталось ✕ — это не
    /// всегда задача ремонта (пункт могли и не чинить), отдельный статус сбивал мастера.
    /// В отчёте и так видно «НЕИСПР.» в обеих колонках.</summary>
    public static string Title(ComparisonLabel label) => label switch
    {
        ComparisonLabel.Fixed => "Устранено",
        ComparisonLabel.NewDefect => "Новый дефект",
        _ => ""
    };

    /// <summary>Комментарий обязателен только у «Нового дефекта» (ТЗ раздел 7).</summary>
    public static bool RequiresComment(ComparisonLabel label) => label == ComparisonLabel.NewDefect;

    /// <summary>Метки по всем пунктам: ключ — id пункта. Сопоставление по id (ТЗ раздел 4).</summary>
    public static Dictionary<string, ComparisonLabel> CompareAll(ChecklistResult intake, ChecklistResult final)
    {
        var labels = new Dictionary<string, ComparisonLabel>(StringComparer.Ordinal);
        var intakeById = intake.Items.ToDictionary(item => item.Id, StringComparer.Ordinal);
        foreach (var finalItem in final.Items)
        {
            var intakeState = intakeById.TryGetValue(finalItem.Id, out var intakeItem)
                ? intakeItem.StateValue()
                : ItemState.Empty;
            labels[finalItem.Id] = Compare(intakeState, finalItem.StateValue());
        }
        return labels;
    }

    /// <summary>«Завершить заявку» можно, только если нет пустых пунктов и у каждого
    /// «Нового дефекта» заполнен комментарий (ТЗ раздел 6). Возвращает причину блокировки
    /// или null, если завершать можно.</summary>
    public static string? FinalBlockReason(ChecklistResult? intake, ChecklistResult final)
    {
        var empty = final.Items.Where(item => item.StateValue() == ItemState.Empty).ToList();
        if (empty.Count > 0)
            return "не отмечены пункты: " + string.Join(", ", empty.Select(item => item.Title));
        if (intake is not null)
        {
            var labels = CompareAll(intake, final);
            var withoutComment = final.Items
                .Where(item => labels.GetValueOrDefault(item.Id) == ComparisonLabel.NewDefect &&
                               string.IsNullOrWhiteSpace(item.Comment))
                .ToList();
            if (withoutComment.Count > 0)
                return "у новых дефектов нужен комментарий: " +
                       string.Join(", ", withoutComment.Select(item => item.Title));
        }
        return null;
    }
}
