using System.Text.Json;

namespace ServisLegko.V3.Core.Application;

public sealed record StoredChecklistMessage(string MessageId, string JobId, string Type, string Payload,
    DateTimeOffset ReceivedAt);

/// <summary>Durable, idempotent inbox. A network ACK is safe only after Store succeeds.</summary>
public sealed class ChecklistInboxStore
{
    private readonly object _gate = new();
    private readonly string _path;

    public ChecklistInboxStore(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ServisLegko", "3.0", "Checklists", "Inbox");
        _path = Path.Combine(directory, "received.json");
    }

    public bool Store(StoredChecklistMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.MessageId)) throw new ArgumentException("Нет ID сообщения.", nameof(message));
        lock (_gate)
        {
            var messages = Load();
            if (messages.Any(item => item.MessageId == message.MessageId)) return false;
            messages.Add(message);
            Persist(messages);
            return true;
        }
    }

    public IReadOnlyList<StoredChecklistMessage> All()
    {
        lock (_gate) return Load().OrderByDescending(item => item.ReceivedAt).ToList();
    }

    private List<StoredChecklistMessage> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            return JsonSerializer.Deserialize<List<StoredChecklistMessage>>(File.ReadAllText(_path)) ?? new();
        }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
        catch (JsonException) { return new(); }
    }

    private void Persist(List<StoredChecklistMessage> messages)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary, JsonSerializer.Serialize(messages));
        try { File.Move(temporary, _path, true); }
        catch { try { File.Delete(temporary); } catch { } throw; }
    }
}
