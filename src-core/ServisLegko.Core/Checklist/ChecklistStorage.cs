using System.Text.Json;

namespace ServisLegko.Core.Checklist;

/// <summary>JSON-сериализация результата чеклиста (ТЗ раздел 10.2): camelCase,
/// поле masterComment сохраняется даже пустым (null), как в примере ТЗ.</summary>
public static class ChecklistJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string Serialize(ChecklistResult result) => JsonSerializer.Serialize(result, Options);

    public static ChecklistResult? Deserialize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonSerializer.Deserialize<ChecklistResult>(text, Options); }
        catch { return null; }
    }
}

/// <summary>Черновик чеклиста (ТЗ раздел 6): сохраняется локально после каждого
/// изменения и переживает закрытие окна и программы. Папку передаёт платформа —
/// в Core никаких жёстких путей (ТЗ раздел 14).</summary>
public sealed class ChecklistDraftStore
{
    private readonly string _directory;

    public ChecklistDraftStore(string directory) => _directory = directory;

    private string PathFor(string orderId, string phase) =>
        Path.Combine(_directory, Sanitize(orderId) + "_" + Sanitize(phase) + ".json");

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars);
    }

    public void Save(ChecklistResult draft) =>
        TextFileStore.WriteAllTextAtomic(PathFor(draft.OrderId, draft.Phase), ChecklistJson.Serialize(draft));

    public ChecklistResult? Load(string orderId, string phase) =>
        ChecklistJson.Deserialize(TextFileStore.TryReadAllText(PathFor(orderId, phase)));

    public void Delete(string orderId, string phase)
    {
        try { File.Delete(PathFor(orderId, phase)); } catch { }
        try { File.Delete(PathFor(orderId, phase) + ".bak"); } catch { }
    }
}

/// <summary>Ключ идемпотентности чеклиста (ТЗ раздел 11): orderId + phase + savedAt.</summary>
public static class ChecklistIdempotency
{
    public static string Key(string orderId, string phase, DateTimeOffset savedAt) =>
        orderId + "|" + phase + "|" + savedAt.ToUniversalTime().ToString("O");
}

/// <summary>Журнал уже полученных чеклистов на стороне менеджера: повторные копии
/// одного и того же результата отбрасываются (ТЗ раздел 11). Хранится атомарно.</summary>
public sealed class ReceivedChecklistStore
{
    private readonly string _filePath;
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    public ReceivedChecklistStore(string directory)
    {
        _filePath = Path.Combine(directory, "received-checklists.json");
        var text = TextFileStore.TryReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var list = JsonSerializer.Deserialize<List<string>>(text);
            if (list is not null) foreach (var key in list) _keys.Add(key);
        }
        catch { }
    }

    public bool Contains(string key) => _keys.Contains(key);

    /// <summary>Зарегистрировать ключ; false — такой уже был (дубликат, обрабатывать не надо).</summary>
    public bool TryRegister(string key)
    {
        if (!_keys.Add(key)) return false;
        TextFileStore.WriteAllTextAtomic(_filePath,
            JsonSerializer.Serialize(_keys.OrderBy(k => k, StringComparer.Ordinal).ToList()));
        return true;
    }
}
