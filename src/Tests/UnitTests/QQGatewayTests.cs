using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using MilkiBotFramework.Connecting;
using MilkiBotFramework.ContactsManaging.Models;
using MilkiBotFramework.Platforms.QQ.Connecting;
using Xunit;

namespace UnitTests;

public class QQGatewayTests
{
    private const string Hello = """{"op":10,"d":{"heartbeat_interval":45000}}""";
    private const string Ready = """{"op":0,"s":1,"t":"READY","d":{"session_id":"opaque-id","user":{"id":"42","username":"测试"}}}""";
    private const string Message = """{"op":0,"s":2,"t":"C2C_MESSAGE_CREATE","id":"event","d":{"content":"你好"}}""";
    private const string Reconnect = """{"op":7}""";

    [Fact]
    public async Task GatewayDiscovery_RequiresWss()
    {
        var transport = new FakeQApiTransport();
        transport.EnqueueGet("/gateway", HttpStatusCode.OK, """{"url":"wss://gateway.example/ws"}""");
        transport.EnqueueGet("/gateway", HttpStatusCode.OK, """{"url":"ws://gateway.example/ws"}""");
        var api = new QApi(transport, null);
        Assert.Equal("wss://gateway.example/ws", (await api.GetGatewayAsync(default)).AbsoluteUri);
        Assert.Equal("https://api.bot.qq.com/gateway", transport.Requests[0].Url);
        await Assert.ThrowsAsync<InvalidDataException>(() => api.GetGatewayAsync(default));
    }

    [Fact]
    public async Task Session_HandlesFragmentedEventsHeartbeatsReplayAndInvalidSession()
    {
        var inbox = new QEventInbox();
        SelfInfo? self = null;
        var session = new QGatewaySession(Intents.GroupAndC2CEvent, inbox, user => self = user, NullLogger.Instance);

        await ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, Hello, ct);
            var identify = await ReadAsync(server, ct);
            Assert.Equal(2, (int)identify["op"]!);
            Assert.Equal("QQBot test", (string)identify["d"]!["token"]!);
            Assert.Equal(1 << 25, (int)identify["d"]!["intents"]!);
            Assert.Equal("[0,1]", identify["d"]!["shard"]!.ToJsonString());
            await SendAsync(server, Ready, ct);
            var bytes = Encoding.UTF8.GetBytes(Message);
            var split = Array.IndexOf(bytes, (byte)0xe4) + 1;
            await server.SendAsync(bytes.AsMemory(0, split), WebSocketMessageType.Text, false, ct);
            await server.SendAsync(bytes.AsMemory(split), WebSocketMessageType.Text, true, ct);
            await SendAsync(server, """{"op":1}""", ct);
            Assert.Equal("""{"op":1,"d":2}""", (await ReadAsync(server, ct)).ToJsonString());
            await SendAsync(server, Reconnect, ct);
        });
        Assert.Equal("42", self?.UserId);
        Assert.Equal("测试", self?.Nickname);

        await ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, Hello, ct);
            var resume = await ReadAsync(server, ct);
            Assert.Equal(6, (int)resume["op"]!);
            Assert.Equal("opaque-id", (string)resume["d"]!["session_id"]!);
            Assert.Equal(2, (int)resume["d"]!["seq"]!);
            await SendAsync(server, Message, ct);
            await SendAsync(server, """{"op":0,"s":3,"t":"FRIEND_ADD","id":"second","d":{}}""", ct);
            await SendAsync(server, """{"op":0,"s":4,"t":"RESUMED","d":""}""", ct);
            await SendAsync(server, Reconnect, ct);
        });
        Assert.True(session.Authenticated);
        Assert.Equal(4, inbox.Sequence);

        await ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, Hello, ct);
            Assert.Equal(4, (int)(await ReadAsync(server, ct))["d"]!["seq"]!);
            await SendAsync(server, """{"op":9,"d":false}""", ct);
        });
        Assert.Null(inbox.Sequence);
        await ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, Hello, ct);
            Assert.Equal(2, (int)(await ReadAsync(server, ct))["op"]!);
            await SendAsync(server, Reconnect, ct);
        });

        var events = await DrainAsync(inbox);
        Assert.Equal(2, events.Count);
        Assert.Contains(events, e => e.RawText == Message && e.Transport == "qq-ws");
        Assert.Contains(events, e => e.RawText!.Contains("FRIEND_ADD"));
    }

    [Fact]
    public async Task MissingHeartbeatAck_EndsConnection()
    {
        var session = new QGatewaySession(Intents.Interaction, new QEventInbox(), _ => { }, NullLogger.Instance);
        await Assert.ThrowsAsync<TimeoutException>(() => ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, """{"op":10,"d":{"heartbeat_interval":150}}""", ct);
            await ReadAsync(server, ct);
            await SendAsync(server, Ready, ct);
            Assert.Equal(1, (int)(await ReadAsync(server, ct))["op"]!);
            await SendAsync(server, """{"op":11}""", ct);
            Assert.Equal(1, (int)(await ReadAsync(server, ct))["d"]!);
        }));
    }

    [Fact]
    public async Task Cancellation_StopsPendingReceive()
    {
        var session = new QGatewaySession(Intents.GroupAndC2CEvent, new QEventInbox(), _ => { }, NullLogger.Instance);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, Hello, ct);
            await ReadAsync(server, ct);
            stop.Cancel();
        }, stop.Token));
    }

    [Fact]
    public async Task FullQueue_DoesNotAdvanceResumeSequence()
    {
        var inbox = new QEventInbox(1);
        var session = new QGatewaySession(Intents.Interaction, inbox, _ => { }, NullLogger.Instance);
        await Assert.ThrowsAsync<IOException>(() => ConnectAsync(session, async (server, ct) =>
        {
            await SendAsync(server, Hello, ct);
            await ReadAsync(server, ct);
            await SendAsync(server, Ready, ct);
            await SendAsync(server, Message, ct);
            await SendAsync(server, """{"op":0,"s":3,"t":"FRIEND_ADD","id":"second","d":{}}""", ct);
        }));
        Assert.Equal(2, inbox.Sequence);
    }

    private static async Task<List<InboundMessage>> DrainAsync(QEventInbox inbox)
    {
        var events = new List<InboundMessage>();
        inbox.Complete();
        await inbox.DispatchAsync(message =>
        {
            lock (events) events.Add(message);
            return Task.CompletedTask;
        }, NullLogger.Instance);
        return events;
    }

    private static async Task ConnectAsync(QGatewaySession session, Func<WebSocket, CancellationToken, Task> script,
        CancellationToken stop = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, ct);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var server = WebSocket.CreateFromStream(peer.GetStream(), true, null, Timeout.InfiniteTimeSpan);
        using var socket = WebSocket.CreateFromStream(client.GetStream(), false, null, Timeout.InfiniteTimeSpan);
        var running = session.RunAsync(socket, "QQBot test", ct);
        await script(server, ct);
        await running;
    }

    private static Task SendAsync(WebSocket socket, string json, CancellationToken ct)
        => socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, ct);

    private static async Task<JsonNode> ReadAsync(WebSocket socket, CancellationToken ct)
    {
        var bytes = new byte[4096];
        var result = await socket.ReceiveAsync(bytes.AsMemory(), ct);
        Assert.True(result.EndOfMessage);
        return JsonNode.Parse(bytes.AsSpan(0, result.Count))!;
    }
}
