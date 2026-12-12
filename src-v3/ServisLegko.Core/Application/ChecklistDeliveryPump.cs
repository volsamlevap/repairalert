using ServisLegko.V3.Core.Network;

namespace ServisLegko.V3.Core.Application;

/// <summary>
/// Drives the durable checklist outbox over an injected transport. The host supplies
/// a sender that routes each message to the requested peer; incoming message_ack frames
/// are passed to Acknowledge. Keeping transport ownership outside the queue lets the
/// same delivery logic run on Windows and macOS.
/// </summary>
public sealed class ChecklistDeliveryPump
{
    private readonly ChecklistDeliveryQueue _queue;
    private readonly Func<string, WireMessage, CancellationToken, Task> _send;
    private readonly TimeSpan _pollInterval;
    private int _running;

    public event Action<PendingChecklistDelivery>? DeliveredAwaitingAcknowledgement;
    public event Action<PendingChecklistDelivery, string>? DeliveryFailed;

    public ChecklistDeliveryPump(
        ChecklistDeliveryQueue queue,
        Func<string, WireMessage, CancellationToken, Task> send,
        TimeSpan? pollInterval = null)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);
        if (_pollInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval));
    }

    public bool Acknowledge(string messageId) => _queue.Acknowledge(messageId);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("Очередь доставки уже запущена.");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                foreach (var item in _queue.Due(DateTimeOffset.UtcNow))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_queue.RecordAttempt(item.MessageId, DateTimeOffset.UtcNow)) continue;

                    var phase = item.Phase == ServisLegko.Core.Checklist.ChecklistPhaseNames.Final
                        ? "final" : "intake";
                    var message = WireMessage.Checklist(item.RequestId, phase, item.Payload, item.MessageId);
                    try
                    {
                        await _send(item.RemotePeerId, message, cancellationToken).ConfigureAwait(false);
                        try { DeliveredAwaitingAcknowledgement?.Invoke(item); } catch { }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        _queue.RecordFailure(item.MessageId, exception.Message);
                        try { DeliveryFailed?.Invoke(item, exception.Message); } catch { }
                    }
                }

                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { Volatile.Write(ref _running, 0); }
    }
}
