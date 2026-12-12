using System.Text;
using System.Text.Json;
using ServisLegko.Core.Checklist;

namespace ServisLegko.V3.Core.Application;

public sealed class PendingChecklistDelivery
{
    public string MessageId { get; set; } = "";
    public string RemotePeerId { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string Phase { get; set; } = ChecklistPhaseNames.Intake;
    public string Payload { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public DateTimeOffset EnqueuedAt { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public int AttemptCount { get; set; }
    public string LastError { get; set; } = "";
}

/// <summary>
/// Durable, cross-platform outbox for checklist messages. Delivery is acknowledged by
/// message ID; retry timing follows the v2.48 backoff sequence.
/// </summary>
public sealed class ChecklistDeliveryQueue
{
    private static readonly int[] BackoffSeconds = { 1, 2, 5, 10, 30 };
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly List<PendingChecklistDelivery> _pending;

    public ChecklistDeliveryQueue(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RepairAlert", "Checklists", "Outbox");
        _filePath = Path.Combine(directory, "pending.json");
        _pending = Load(_filePath);
    }

    public PendingChecklistDelivery Enqueue(string remotePeerId, ChecklistResult result)
    {
        if (string.IsNullOrWhiteSpace(remotePeerId)) throw new ArgumentException("Не задан ID менеджера.", nameof(remotePeerId));
        if (string.IsNullOrWhiteSpace(result.OrderId)) throw new ArgumentException("Не задан ID заявки.", nameof(result));

        lock (_gate)
        {
            var key = result.DeduplicationKey();
            var existing = _pending.FirstOrDefault(entry => entry.IdempotencyKey == key && entry.RemotePeerId == remotePeerId);
            if (existing is not null) return existing;
            var delivery = new PendingChecklistDelivery
            {
                MessageId = Guid.NewGuid().ToString("N"),
                RemotePeerId = remotePeerId,
                RequestId = result.OrderId,
                Phase = result.Phase,
                Payload = ChecklistJson.Serialize(result),
                IdempotencyKey = key,
                EnqueuedAt = DateTimeOffset.UtcNow
            };
            _pending.Add(delivery);
            Persist();
            return delivery;
        }
    }

    public IReadOnlyList<PendingChecklistDelivery> Pending()
    {
        lock (_gate) return _pending.OrderBy(item => item.EnqueuedAt).ToList();
    }

    public IReadOnlyList<PendingChecklistDelivery> Due(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _pending.Where(item => item.LastAttemptAt is null ||
                    now - item.LastAttemptAt.Value >= TimeSpan.FromSeconds(
                        BackoffSeconds[Math.Clamp(item.AttemptCount - 1, 0, BackoffSeconds.Length - 1)]))
                .OrderBy(item => item.EnqueuedAt)
                .ToList();
        }
    }

    public bool RecordAttempt(string messageId, DateTimeOffset attemptedAt, string? error = null)
    {
        lock (_gate)
        {
            var item = _pending.FirstOrDefault(entry => entry.MessageId == messageId);
            if (item is null) return false;
            item.AttemptCount++;
            item.LastAttemptAt = attemptedAt;
            item.LastError = error ?? "";
            Persist();
            return true;
        }
    }

    public bool RecordFailure(string messageId, string error)
    {
        lock (_gate)
        {
            var item = _pending.FirstOrDefault(entry => entry.MessageId == messageId);
            if (item is null) return false;
            item.LastError = error;
            Persist();
            return true;
        }
    }

    public bool Acknowledge(string messageId)
    {
        lock (_gate)
        {
            if (_pending.RemoveAll(entry => entry.MessageId == messageId) == 0) return false;
            Persist();
            return true;
        }
    }

    private static List<PendingChecklistDelivery> Load(string path)
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                return JsonSerializer.Deserialize<List<PendingChecklistDelivery>>(File.ReadAllText(candidate), JsonOptions)
                       ?? new List<PendingChecklistDelivery>();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return new List<PendingChecklistDelivery>();
    }

    private void Persist()
    {
        var directory = Path.GetDirectoryName(_filePath)!;
        Directory.CreateDirectory(directory);
        var temporary = _filePath + ".tmp-" + Guid.NewGuid().ToString("N");
        var backup = _filePath + ".bak";
        var bytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(_pending, JsonOptions));
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        try
        {
            if (File.Exists(_filePath))
            {
                try { File.Replace(temporary, _filePath, backup, true); return; }
                catch (PlatformNotSupportedException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try { File.Copy(_filePath, backup, true); } catch { }
            File.Move(temporary, _filePath, true);
        }
        catch
        {
            try { File.Delete(temporary); } catch { }
            throw;
        }
    }
}
