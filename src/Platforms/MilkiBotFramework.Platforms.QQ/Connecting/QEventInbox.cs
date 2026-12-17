using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MilkiBotFramework.Connecting;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

/// <summary>只有成功入队后才确认投递。慢插件不占用回调请求或网关心跳循环。</summary>
internal sealed class QEventInbox(int capacity = 256, TimeProvider? clock = null)
{
    private const int MaxRecentIds = 10_000;
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(5);
    private readonly Channel<InboundMessage> _events = Channel.CreateBounded<InboundMessage>(capacity);
    private readonly HashSet<string> _recent = new(StringComparer.Ordinal);
    private readonly Queue<(string Id, DateTimeOffset Expires)> _expiry = new();
    private readonly object _gate = new();

    public int? Sequence { get; set; }

    public bool TryAccept(QPayload payload, string raw, string transport)
    {
        lock (_gate)
        {
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            while (_expiry.TryPeek(out var entry) && entry.Expires <= now)
                _recent.Remove(_expiry.Dequeue().Id);

            var id = payload.Id;
            if (!string.IsNullOrEmpty(id) && _recent.Contains(id)) return true;
            if (!_events.Writer.TryWrite(InboundMessage.FromRawText(raw, transport))) return false;

            if (!string.IsNullOrEmpty(id))
            {
                if (_recent.Count >= MaxRecentIds) _recent.Remove(_expiry.Dequeue().Id);
                _recent.Add(id);
                _expiry.Enqueue((id, now + Retention));
            }
            return true;
        }
    }

    public void Complete() => _events.Writer.TryComplete();

    public Task DispatchAsync(Func<InboundMessage, Task> publish, ILogger logger)
    {
        return Parallel.ForEachAsync(_events.Reader.ReadAllAsync(),
            new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (message, _) =>
            {
                try
                {
                    await publish(message);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "QQ 事件分发失败，来源 {Transport}", message.Transport);
                }
            });
    }
}
