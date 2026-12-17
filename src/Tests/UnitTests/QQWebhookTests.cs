using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MilkiBotFramework.Aspnetcore;
using MilkiBotFramework.Connecting;
using MilkiBotFramework.Platforms.QQ;
using MilkiBotFramework.Platforms.QQ.Connecting;
using MilkiBotFramework.Plugining.Configuration;
using NSec.Cryptography;
using Xunit;

namespace UnitTests;

public class QQWebhookTests
{
    private const string Event = """{ "op": 0, "id": "unique", "t": "GROUP_AT_MESSAGE_CREATE", "d": {"content":"中文"} }""";
    private const string Challenge = """{"op":13,"d":{"plain_token":"challenge","event_ts":"1725442341"}}""";
    private const string Timestamp = "1725442341";
    private const string Secret = "test";

    [Fact]
    public void Yaml_OldSettingsDefaultToWebhookAndWebSocketFlagsRoundTrip()
    {
        var yaml = new YamlConverter();
        var legacy = (QQBotOptions)yaml.DeserializeSettings("Connection:\n  AppId: 42", typeof(QQBotOptions));
        Assert.Equal(QEventMode.Webhook, legacy.Connection.Mode);
        var ws = (QQBotOptions)yaml.DeserializeSettings(
            "Connection:\n  Mode: WebSocket\n  Intents: GroupAndC2CEvent, Interaction", typeof(QQBotOptions));
        var copy = (QQBotOptions)yaml.DeserializeSettings(yaml.SerializeSettings(ws), typeof(QQBotOptions));
        Assert.Equal(QEventMode.WebSocket, copy.Connection.Mode);
        Assert.Equal(Intents.GroupAndC2CEvent | Intents.Interaction, copy.Connection.Intents);
    }

    [Fact]
    public async Task Inbox_AcceptsConcurrentRetriesOnceAndExpiresOldIds()
    {
        var clock = new TestClock();
        var inbox = new QEventInbox(2, clock);
        var payload = JsonSerializer.Deserialize<QPayload>(Event);
        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
            Assert.True(inbox.TryAccept(payload, Event, "qq-http")))));
        clock.Now = clock.Now.AddMinutes(6);
        Assert.True(inbox.TryAccept(payload, Event, "qq-ws"));
        Assert.False(inbox.TryAccept(payload with { Id = "next" }, Event, "qq-http"));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task WebSocket_RegistersOnlyGatewayForInboundEvents()
    {
        await using var app = BuildApp(new QBotBuilder(), QEventMode.WebSocket);
        Assert.Single(app.Services.GetServices<IHostedService>().OfType<QGatewayService>());
        Assert.Equal(ConnectionType.WebSocket, app.Services.GetRequiredService<IConnector>().ConnectionType);

        // 直接运行 HTTP 管道，避免启动真实网关连接。
        var pipeline = ((IApplicationBuilder)app).Build();
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/custom";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(Event));
        await pipeline(context);
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.Equal(0, context.Request.Body.Position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Webhook_ValidatesRawBodyAndAcknowledgesDuplicatesOnce(bool qqBuilder)
    {
        await using var app = BuildApp(qqBuilder ? new QBotBuilder() : new AspnetcoreBotBuilder(), QEventMode.Webhook);
        Assert.Empty(app.Services.GetServices<IHostedService>().OfType<QGatewayService>());
        var connector = app.Services.GetRequiredService<QApiConnector>();
        var messages = new ConcurrentQueue<InboundMessage>();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connector.MessageReceived += message =>
        {
            messages.Enqueue(message);
            return released.Task;
        };
        await connector.ConnectAsync(default);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var key = Key.Import(SignatureAlgorithm.Ed25519, Encoding.UTF8.GetBytes("testtesttesttesttesttesttesttest"),
            KeyBlobFormat.RawPrivateKey);

        async Task<HttpResponseMessage> PostAsync(string json, string? signedText = null, string path = "/custom",
            string appId = "42")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Headers.Add("X-Bot-Appid", appId);
            if (signedText != null)
            {
                var signature = SignatureAlgorithm.Ed25519.Sign(key, Encoding.UTF8.GetBytes(Timestamp + signedText));
                request.Headers.Add("X-Signature-Ed25519", Convert.ToHexString(signature));
                request.Headers.Add("X-Signature-Timestamp", Timestamp);
            }
            return await client.SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Event, Event, "/other")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.GetAsync("/custom")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(Event)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(Event, Event, appId: "43")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(Event + " ", Event)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("{", "{")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await PostAsync(new string('a', QPayload.MaxBytes + 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("""{"op":13,"d":{}}""")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(Challenge, Event)).StatusCode);
        var response = await PostAsync(Challenge);
        var challenge = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("challenge", (string)challenge["plain_token"]!);
        Assert.True(SignatureAlgorithm.Ed25519.Verify(key.PublicKey, Encoding.UTF8.GetBytes(Timestamp + "challenge"),
            Convert.FromHexString((string)challenge["signature"]!)));

        for (var i = 0; i < 2; i++)
        {
            var ack = await PostAsync(Event, Event);
            Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
            Assert.Equal("""{"op":12,"d":0}""", await ack.Content.ReadAsStringAsync());
        }

        connector.Inbox.Complete();
        var other = Event.Replace("unique", "second");
        Assert.Equal("""{"op":12,"d":1}""", await (await PostAsync(other, other)).Content.ReadAsStringAsync());
        released.SetResult();
        await connector.DisconnectAsync();
        var message = Assert.Single(messages);
        Assert.Equal("qq-http", message.Transport);
        Assert.Equal(Event, message.RawText);
    }

    private static WebApplication BuildApp(AspnetcoreBotBuilder builder, QEventMode mode)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "Connection:\n  AppId: 99");
            builder.UseOptions<QQBotOptions>(path).GetOptionInstance();
            var bot = builder.UseUrl("http://127.0.0.1:0")
                .UseQQ(new QConnection
                {
                    Mode = mode, AppId = "42", ClientSecret = Secret, CallbackPath = "https://example.org/custom"
                })
                .ConfigureLogger(_ => { })
                .Build();
            return bot.ServiceProvider.GetRequiredService<WebApplication>();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
