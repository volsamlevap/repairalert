namespace RepairAlert;

internal static class ReliableMessageLogic
{
    /// <summary>Экспоненциальная пауза между повторами отправки: 1, 2, 5, 10, 30 с, далее всегда 30 с.</summary>
    private static readonly int[] BackoffSeconds = { 1, 2, 5, 10, 30 };

    public static TimeSpan RetryDelay(int retryCount) =>
        TimeSpan.FromSeconds(BackoffSeconds[Math.Clamp(retryCount, 0, BackoffSeconds.Length - 1)]);

    public static bool ContainsMessage(IEnumerable<ChatEntry> history, string messageId) =>
        messageId.Length > 0 && history.Any(entry => entry.Id == messageId);

    public static bool NeedsRetry(OutgoingChatMessage item, DateTime utcNow) =>
        item.AwaitingAck && utcNow - item.LastSentAtUtc > RetryDelay(item.RetryCount);

    /// <summary>Застрявшее сообщение (2.44): ждёт ACK дольше минуты или уже 3+ повтора.
    /// Очередь такие обходит, а обошедшие помечаются «вне очереди».</summary>
    public static bool IsStuck(OutgoingChatMessage item, DateTime utcNow) =>
        item.AwaitingAck && (item.RetryCount >= 3 || utcNow - item.LastSentAtUtc > TimeSpan.FromSeconds(60));

    /// <summary>План отправки сессии (2.44): идут все ещё не отправленные (AwaitingAck=false,
    /// не Streaming) в порядке очереди; застрявшие пропускаются, а сообщение после застрявшего
    /// помечается OutOfOrder=true. Отправка по одному: после неудачного Write следующие
    /// продолжают идти — очередь не встаёт из-за одного сбойного.</summary>
    public static List<(OutgoingChatMessage Item, bool OutOfOrder)> PlanFlush(
        IReadOnlyList<OutgoingChatMessage> sessionItems, DateTime utcNow)
    {
        var plan = new List<(OutgoingChatMessage Item, bool OutOfOrder)>(sessionItems.Count);
        var stuckBefore = false;
        foreach (var item in sessionItems)
        {
            if (item.AwaitingAck || item.Streaming)
            {
                if (IsStuck(item, utcNow)) stuckBefore = true;
                continue;
            }
            plan.Add((item, stuckBefore));
        }
        return plan;
    }
}
