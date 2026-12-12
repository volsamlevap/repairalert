using ServisLegko.Core.Checklist;

namespace ServisLegko.V3.Core.Application;

/// <summary>
/// Cross-platform application boundary for the established v2 intake checklist rules.
/// Keeps checklist ordering, mandatory checks and saved JSON compatible with v2.
/// </summary>
public sealed class IntakeChecklistSession
{
    private readonly ChecklistConfig _config;
    private readonly Dictionary<string, ItemState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _comments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _failedParts = new(StringComparer.Ordinal);

    private ChecklistDevice _device = new();

    public IntakeChecklistSession(ChecklistConfig? config = null, ChecklistResult? draft = null)
    {
        _config = config ?? ChecklistConfigStore.CreateDefault();
        if (draft is null) return;

        _device = draft.Device ?? new ChecklistDevice();
        foreach (var item in draft.Items)
        {
            if (_config.FindItem(item.Id) is null) continue;
            _states[item.Id] = item.StateValue();
            if (!string.IsNullOrWhiteSpace(item.Comment)) _comments[item.Id] = item.Comment;
            if (item.FailedParts is { Count: > 0 }) _failedParts[item.Id] = new List<string>(item.FailedParts);
        }
    }

    public ChecklistConfig Config => _config;
    public IReadOnlyDictionary<string, ItemState> States => _states;
    public ItemState GetState(string itemId) => ChecklistRules.StateOf(_states, itemId);
    public string? GetComment(string itemId) => _comments.GetValueOrDefault(itemId);
    public IReadOnlyList<string> GetFailedParts(string itemId) =>
        _failedParts.TryGetValue(itemId, out var parts) ? parts : Array.Empty<string>();

    public bool IsEnabled(string itemId)
    {
        var item = _config.FindItem(itemId);
        return item is not null && ChecklistRules.IsItemEnabled(_config, _states, item);
    }

    public bool IsGroupEnabled(string groupId)
    {
        var group = _config.Groups.FirstOrDefault(candidate => candidate.Id == groupId);
        return group is not null && ChecklistRules.IsGroupEnabled(_config, _states, group);
    }

    public bool SetState(string itemId, ItemState state)
    {
        var item = _config.FindItem(itemId);
        if (item is null || (state != ItemState.Empty && !IsEnabled(itemId))) return false;
        if (state == ItemState.Na && !ChecklistRules.CanSetNa(item)) return false;
        _states[itemId] = state;
        if (state != ItemState.Bad) _failedParts.Remove(itemId);
        return true;
    }

    public bool ApplyAllOk(string groupId)
    {
        var group = _config.Groups.FirstOrDefault(candidate => candidate.Id == groupId);
        return group is not null && ChecklistRules.IsGroupEnabled(_config, _states, group) &&
               ChecklistRules.ApplyAllOk(group, _states);
    }

    public bool MarkDeviceDead()
    {
        if (_config.DiagGroup is null) return false;
        ChecklistRules.ApplyDeviceDead(_config, _states);
        return true;
    }

    public IReadOnlyList<ChecklistItemConfig> MissingItems() =>
        ChecklistRules.MissingItems(_config, _states);

    public bool CanSave(ChecklistDevice device) =>
        ChecklistRules.CanSaveIntake(_config, _states) &&
        ChecklistRules.IsBatteryValid(device.BatteryPercent);

    public ChecklistDevice Device => _device;

    public ChecklistResult CreateDraftResult(
        string orderId,
        string master,
        ChecklistDevice device,
        DateTimeOffset savedAt,
        string? masterComment = null)
    {
        _device = device;
        return new ChecklistResult
        {
            OrderId = orderId,
            Phase = ChecklistPhaseNames.Intake,
            Master = master,
            Device = device,
            SavedAt = savedAt,
            MasterComment = masterComment,
            Items = ChecklistRules.BuildItems(_config, _states, _comments, _failedParts)
        };
    }

    public ChecklistResult CreateResult(
        string orderId,
        string master,
        ChecklistDevice device,
        DateTimeOffset savedAt,
        string? masterComment = null)
    {
        if (!CanSave(device))
            throw new InvalidOperationException("Чек-лист заполнен не полностью или процент аккумулятора некорректен.");
        _device = device;
        return new ChecklistResult
        {
            OrderId = orderId,
            Phase = ChecklistPhaseNames.Intake,
            Master = master,
            Device = device,
            SavedAt = savedAt,
            MasterComment = masterComment,
            Items = ChecklistRules.BuildItems(_config, _states, _comments, _failedParts)
        };
    }

    public void SetComment(string itemId, string? comment)
    {
        if (_config.FindItem(itemId) is null) throw new ArgumentOutOfRangeException(nameof(itemId));
        if (string.IsNullOrWhiteSpace(comment)) _comments.Remove(itemId);
        else _comments[itemId] = comment.Trim();
    }

    public void SetFailedParts(string itemId, IEnumerable<string> parts)
    {
        var item = _config.FindItem(itemId);
        if (item is null || !item.HasParts) throw new ArgumentOutOfRangeException(nameof(itemId));
        var allowedParts = item.Parts!.ToHashSet(StringComparer.Ordinal);
        var selected = parts.Where(allowedParts.Contains).Distinct(StringComparer.Ordinal).ToList();
        if (selected.Count == 0) _failedParts.Remove(itemId);
        else _failedParts[itemId] = selected;
    }
}
