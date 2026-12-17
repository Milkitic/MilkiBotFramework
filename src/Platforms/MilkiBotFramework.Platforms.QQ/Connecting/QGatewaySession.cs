using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MilkiBotFramework.ContactsManaging.Models;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

/// <summary>单分片 QQ 网关会话。每次连接只允许一个读操作，所有发送由同一个循环串行完成。</summary>
internal sealed class QGatewaySession(Intents intents, QEventInbox inbox, Action<SelfInfo> updateSelf, ILogger logger)
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(30);
    private string? _sessionId;
    public bool Authenticated { get; private set; }

    public async Task RunAsync(WebSocket socket, string token, CancellationToken stoppingToken)
    {
        Authenticated = false;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        lifetime.CancelAfter(HandshakeTimeout);
        var ct = lifetime.Token;
        var (hello, _) = await ReceiveAsync(socket, ct);
        if (hello.Op != OpCode.Hello || hello.Data.ValueKind != JsonValueKind.Object
            || !hello.Data.TryGetProperty("heartbeat_interval", out var value)
            || !value.TryGetInt32(out var interval) || interval <= 0)
            throw new InvalidDataException("QQ 网关未返回有效的 Hello。");

        if (_sessionId != null && inbox.Sequence.HasValue)
            await SendAsync(socket, OpCode.Resume, new { token, session_id = _sessionId, seq = inbox.Sequence }, ct);
        else
            await SendAsync(socket, OpCode.Identify, new { token, intents, shard = new[] { 0, 1 } }, ct);

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(interval));
        var tick = timer.WaitForNextTickAsync(ct).AsTask();
        var awaitingAck = false;
        Task<(QPayload Payload, string Raw)>? read = null;
        try
        {
            while (true)
            {
                read ??= ReceiveAsync(socket, ct);
                if (await Task.WhenAny(tick, read) == tick)
                {
                    await tick;
                    if (awaitingAck) throw new TimeoutException("QQ 网关心跳未收到 ACK。");
                    await SendAsync(socket, OpCode.Heartbeat, inbox.Sequence, ct);
                    awaitingAck = true;
                    tick = timer.WaitForNextTickAsync(ct).AsTask();
                    continue;
                }

                var (payload, raw) = await read;
                read = null;
                switch (payload.Op)
                {
                    case OpCode.Dispatch:
                        HandleDispatch(payload, raw);
                        if (payload.Type is "READY" or "RESUMED") lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
                        break;
                    case OpCode.Heartbeat:
                        await SendAsync(socket, OpCode.Heartbeat, inbox.Sequence, ct);
                        break;
                    case OpCode.HeartbeatACK:
                        awaitingAck = false;
                        break;
                    case OpCode.Reconnect:
                        logger.LogInformation("QQ 网关请求重连");
                        return;
                    case OpCode.InvalidSession:
                        logger.LogWarning("QQ 网关拒绝会话，将重新鉴权，请检查事件订阅权限");
                        _sessionId = null;
                        inbox.Sequence = null;
                        return;
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            if (read != null) await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void HandleDispatch(QPayload payload, string raw)
    {
        switch (payload.Type)
        {
            case "READY":
                var id = payload.Data.GetProperty("session_id").GetString();
                if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("QQ READY 缺少 session_id。");
                if (payload.Data.TryGetProperty("user", out var user))
                {
                    updateSelf(new SelfInfo
                    {
                        UserId = user.GetProperty("id").GetString()!,
                        Nickname = user.TryGetProperty("username", out var name) ? name.GetString() : null
                    });
                }
                _sessionId = id;
                inbox.Sequence = null;
                Authenticated = true;
                logger.LogInformation("QQ 网关已登录，订阅 {Intents}", intents);
                break;
            case "RESUMED":
                Authenticated = true;
                logger.LogInformation("QQ 网关已恢复会话");
                break;
            default:
                // Resume 期间先补发遗漏事件，最后才收到 RESUMED。
                if (payload.IsEvent && !inbox.TryAccept(payload, raw, "qq-ws"))
                    throw new IOException("QQ 事件队列已满，将从上次确认的序号恢复。");
                break;
        }
        if (payload.Sequence.HasValue) inbox.Sequence = payload.Sequence;
    }

    private static async Task SendAsync(WebSocket socket, OpCode op, object? data, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { op, d = data });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HandshakeTimeout);
        await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
    }

    private static async Task<(QPayload Payload, string Raw)> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>();
        while (true)
        {
            var frame = await socket.ReceiveAsync(buffer.GetMemory(4096), ct);
            if (frame.MessageType == WebSocketMessageType.Close)
                throw new WebSocketException($"QQ 网关关闭连接，状态码 {(int?)socket.CloseStatus}");
            if (frame.MessageType != WebSocketMessageType.Text || buffer.WrittenCount + frame.Count > QPayload.MaxBytes)
                throw new InvalidDataException("QQ 网关帧类型或长度不合法。");
            buffer.Advance(frame.Count);
            if (frame.EndOfMessage)
                return (JsonSerializer.Deserialize<QPayload>(buffer.WrittenSpan), Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
    }
}
