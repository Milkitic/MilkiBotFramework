using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MilkiBotFramework;
using MilkiBotFramework.Connecting;
using MilkiBotFramework.ContactsManaging;
using MilkiBotFramework.Dispatching;
using MilkiBotFramework.Imaging;
using MilkiBotFramework.Messaging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms;
using MilkiBotFramework.Platforms.QQ;
using MilkiBotFramework.Platforms.QQ.Connecting;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;
using MilkiBotFramework.Platforms.QQ.ContactsManaging;
using MilkiBotFramework.Platforms.QQ.Dispatching;
using MilkiBotFramework.Platforms.QQ.Messaging;
using MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;
using MilkiBotFramework.Plugining;
using MilkiBotFramework.Plugining.CommandLine;
using MilkiBotFramework.Plugining.Configuration;
using MilkiBotFramework.Tasking;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace UnitTests;

public class QQRichMessageTests
{
    [Fact]
    public void QApiConnector_UsesUnifiedBotDomainByDefaultAndSupportsCustomHost()
    {
        Assert.Equal("api.bot.qq.com", QApiTokenHelper.GetHost(new QConnection { IsDevelopment = false }));
        Assert.Equal("sandbox.api.sgroup.qq.com", QApiTokenHelper.GetHost(new QConnection { IsDevelopment = true }));
        Assert.Equal("custom.bot.example.com", QApiTokenHelper.GetHost(new QConnection { ApiHost = "custom.bot.example.com" }));
    }

    [Fact]
    public async Task QApi_SendsPlainTextWithImageInOneNativeReplyByDefault()
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions());
        transport.EnqueuePost("/v2/groups/g-1/files", HttpStatusCode.OK, """{"file_info":"native"}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, """{"id":"sent-1"}""");

        var context = new QMessageContext(new QMessageConverter())
        {
            MessageId = "incoming",
            MessageIdentity = new MessageIdentity("g-1", MessageType.Channel)
        };
        using var image = new MemoryImage(new Image<Rgba32>(4, 4), ImageType.Webp);
        var reply = new RichMessage(new Reply("incoming"), image, new Text("\r\n未找到对应插件"));
        await api.SendChannelMessageAsync("g-1", "", reply, context, null);

        Assert.Equal(2, transport.Requests.Count);
        var body = JsonNode.Parse(transport.Requests[1].Body!)!.AsObject();
        Assert.Equal(7, body["msg_type"]!.GetValue<int>());
        Assert.Equal("native", body["media"]!["file_info"]!.GetValue<string>());
        Assert.Equal("(见上图)\r\n未找到对应插件", body["content"]!.GetValue<string>());
        Assert.Equal("incoming", body["msg_id"]!.GetValue<string>());
        Assert.Equal(1, body["msg_seq"]!.GetValue<int>());
    }

    [Fact]
    public async Task QApi_AutoUpgradesMixedTextAndImageToSingleMarkdownWithMediaImagesAndCachesHash()
    {
        var transport = new FakeQApiTransport();
        var options = new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions
            {
                AutoMarkdownMixedMessage = true,
                MediaImageDeleteDelaySeconds = -1
            }
        };
        var api = new QApi(transport, null, options, null);

        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"up-1","presigned_url":"https://cos.example.com/upload-1","expires_in":3600}""");
        transport.EnqueuePutBinary("https://cos.example.com/upload-1", HttpStatusCode.OK, "\"etag-md5-1\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img-1","url":"qqbot-media://image/v1/token-1","ttl":7776000}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK,
            """{"id":"sent-1","timestamp":"2026-12-07T09:00:00+08:00"}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK,
            """{"id":"sent-2","timestamp":"2026-12-07T09:00:01+08:00"}""");

        using var image = new Image<Rgba32>(4, 4);
        var rich = new RichMessage(
            new MemoryImage(image, ImageType.Webp),
            new Text("\n未找到插件_test"));

        await api.SendGroupMessageAsync("g-1", rich);
        // 相同图片第二次发送应命中内存缓存，不再触发 /v2/media-images/prepare
        await api.SendGroupMessageAsync("g-1", rich);

        Assert.Single(transport.Requests, r => r.Url.EndsWith("/v2/media-images/prepare", StringComparison.Ordinal));
        var msgCalls = transport.Requests.Where(r => r.Url.EndsWith("/v2/groups/g-1/messages", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, msgCalls.Count);

        var body = JsonNode.Parse(msgCalls[0].Body!)!.AsObject();
        Assert.Equal(2, body["msg_type"]!.GetValue<int>());
        var mdContent = body["markdown"]!["content"]!.GetValue<string>();
        Assert.Contains("qqbot-media://image/v1/token-1", mdContent);
        Assert.Contains(@"未找到插件\_test", mdContent);
        Assert.DoesNotContain("见上图", mdContent);
    }

    [Fact]
    public async Task QApi_CleansOldestMediaImagesOnQuotaExceeded40035007AndRetries()
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions { AutoCleanupMediaImages = true }
        });

        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.BadRequest,
            """{"err_code":40035007,"message":"image quota exceeded","trace_id":"tr-1"}""");
        transport.EnqueueGet("/v2/media-images", HttpStatusCode.OK,
            """{"images":[{"image_id":"old-1","url":"qqbot-media://old1","created_at":100},{"image_id":"new-1","url":"qqbot-media://new1","created_at":200}],"next_cursor":"","total":2}""");
        transport.EnqueueDelete("/v2/media-images/old-1/delete", HttpStatusCode.OK, "{}");
        transport.EnqueueDelete("/v2/media-images/new-1/delete", HttpStatusCode.OK, "{}");
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"up-2","presigned_url":"https://cos.example.com/upload-2","expires_in":3600}""");
        transport.EnqueuePutBinary("https://cos.example.com/upload-2", HttpStatusCode.OK, "\"etag-2\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img-2","url":"qqbot-media://image/v1/token-2","ttl":7776000}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK,
            """{"id":"sent-1"}""");

        using var image = new Image<Rgba32>(2, 2);
        await api.SendGroupMessageAsync("g-1", new RichMessage(new Markdown("图:"), new MemoryImage(image, ImageType.Png)));

        Assert.Contains(transport.Requests, r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/old-1/delete", StringComparison.Ordinal));
        var msgCall = transport.Requests.Single(r => r.Url.EndsWith("/v2/groups/g-1/messages", StringComparison.Ordinal));
        Assert.Contains("qqbot-media://image/v1/token-2", msgCall.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QApi_FallsBackToNativeImageWithCaptionWhenAutoMarkdownIsRejected(bool mediaQuotaExceeded)
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions
            {
                AutoMarkdownMixedMessage = true,
                AutoCleanupMediaImages = false
            }
        });

        if (mediaQuotaExceeded)
        {
            transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.BadRequest,
                """{"err_code":40035007,"message":"image quota exceeded"}""");
        }
        else
        {
            transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
                """{"upload_id":"up-1","presigned_url":"https://cos.example.com/up1","expires_in":3600}""");
            transport.EnqueuePutBinary("https://cos.example.com/up1", HttpStatusCode.OK, "\"etag1\"", "");
            transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
                """{"image_id":"img-1","url":"qqbot-media://image/v1/tok1","ttl":7776000}""");
            transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.Forbidden,
                """{"err_code":50056,"message":"不允许发送 markdown content"}""");
        }
        transport.EnqueuePost("/v2/groups/g-1/files", HttpStatusCode.OK,
            """{"file_uuid":"u-1","file_info":"fi-fallback","ttl":300}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK,
            """{"id":"sent-media"}""");

        using var image = new Image<Rgba32>(2, 2);
        await api.SendGroupMessageAsync("g-1", new RichMessage(new MemoryImage(image, ImageType.Webp), new Text("回退文本")));

        var msgCalls = transport.Requests.Where(r => r.Url.EndsWith("/v2/groups/g-1/messages", StringComparison.Ordinal)).ToList();
        Assert.Equal(mediaQuotaExceeded ? 1 : 2, msgCalls.Count);
        var fallback = JsonNode.Parse(msgCalls[^1].Body!)!;
        Assert.Equal(7, fallback["msg_type"]!.GetValue<int>());
        Assert.Equal("(见上图)回退文本", fallback["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task QApi_SendsLargeMediaViaChunkedUploadPrepareAndFinish()
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions(), null);

        transport.EnqueuePost("/v2/groups/g-1/upload_prepare", HttpStatusCode.OK,
            """
            {
              "upload_id": "chunk-up-1",
              "block_size": "5242880",
              "parts": [
                { "index": 1, "presigned_url": "https://cos.example.com/part1", "block_size": "5242880" },
                { "index": 2, "presigned_url": "https://cos.example.com/part2", "block_size": "1024" }
              ]
            }
            """);
        transport.EnqueuePutBinary("https://cos.example.com/part1", HttpStatusCode.OK, null, "");
        transport.EnqueuePost("/v2/groups/g-1/upload_part_finish", HttpStatusCode.OK, "{}");
        transport.EnqueuePutBinary("https://cos.example.com/part2", HttpStatusCode.OK, null, "");
        transport.EnqueuePost("/v2/groups/g-1/upload_part_finish", HttpStatusCode.OK, "{}");
        transport.EnqueuePost("/v2/groups/g-1/files", HttpStatusCode.OK,
            """{"file_uuid":"uuid-big","file_info":"fi-big","ttl":300}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK,
            """{"id":"msg-big"}""");

        var largeData = new byte[(5 * 1024 * 1024) + 1024];
        await api.SendGroupMessageAsync("g-1", MediaFile.FromBytes(MediaFileType.File, largeData, "archive.zip"));

        Assert.Contains(transport.Requests, r => r.Url.EndsWith("/v2/groups/g-1/upload_prepare", StringComparison.Ordinal));
        Assert.Equal(2, transport.Requests.Count(r => r.Url.EndsWith("/v2/groups/g-1/upload_part_finish", StringComparison.Ordinal)));

        var mergeCall = transport.Requests.Single(r => r.Url.EndsWith("/v2/groups/g-1/files", StringComparison.Ordinal));
        var mergeJson = JsonNode.Parse(mergeCall.Body!)!.AsObject();
        Assert.Equal(4, mergeJson["file_type"]!.GetValue<int>());
        Assert.Equal("chunk-up-1", mergeJson["upload_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task QApi_SendsRichCardKeyboardReferenceStreamAndInteractionResponse()
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions(), null);

        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, """{"id":"card-1"}""");
        transport.EnqueuePost("/v2/users/u-1/stream_messages", HttpStatusCode.OK,
            """{"id":"stream-1","timestamp":"2026-12-07T09:00:00+08:00","ext_info":{"ref_idx":"REFIDX_s1"},"remain_msg_len":1900}""");
        transport.EnqueuePut("/interactions/inter-1", HttpStatusCode.NoContent, "");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, """{"id":"inter-reply"}""");

        var card = new RichCard("测试标题", "测试描述", "https://example.com", "https://example.com/pic.png");
        var keyboard = new MessageKeyboard(new MessageButtonRow(new MessageButton
        {
            Id = "btn-1",
            Label = "查看详情",
            ActionType = MessageButtonActionType.Callback,
            Data = "detail:1"
        }));

        await api.SendGroupMessageAsync("g-1",
            new RichMessage(new Reply("REFIDX_origin", isReference: true), card, keyboard));

        var cardCall = transport.Requests.Single(r => r.Url.EndsWith("/v2/groups/g-1/messages", StringComparison.Ordinal));
        var cardJson = JsonNode.Parse(cardCall.Body!)!.AsObject();
        Assert.Equal(8, cardJson["msg_type"]!.GetValue<int>());
        Assert.Equal("tuwen", cardJson["card"]!["type"]!.GetValue<string>());
        Assert.Equal("测试标题", cardJson["card"]!["content"]!["title"]!.GetValue<string>());
        Assert.Equal("REFIDX_origin", cardJson["message_reference"]!["message_id"]!.GetValue<string>());
        Assert.Equal("btn-1", cardJson["keyboard"]!["content"]!["rows"]![0]!["buttons"]![0]!["id"]!.GetValue<string>());

        var streamResult = await api.SendStreamMessageAsync("u-1", new QStreamMessageRequest
        {
            InputMode = "replace",
            InputState = 10,
            Index = 0,
            ContentType = "markdown",
            ContentRaw = "**完成**",
            MsgId = "ROBOT1.0_u1"
        });
        Assert.Equal("stream-1", streamResult.Id);
        Assert.Equal("REFIDX_s1", streamResult.RefIdx);

        using var services = CreateServiceProvider();
        var dispatcher = CreateDispatcher(services);
        var interactionCtx = PopulateContext(services, dispatcher, """
            {
              "t": "INTERACTION_CREATE",
              "id": "event-1",
              "d": {
                "id": "inter-1",
                "type": 11,
                "group_openid": "g-1",
                "group_member_openid": "u-1"
              }
            }
            """);
        using var rawDocument = interactionCtx.RawJsonDocument;
        var interaction = Assert.IsType<QInteractionEvent>(interactionCtx.Interaction);

        await api.RespondInteractionAsync(interaction.InteractionId, QInteractionResultCode.Success);
        Assert.Contains(transport.Requests, r => r.Method == "PUT" && r.Url.EndsWith("/interactions/inter-1", StringComparison.Ordinal));

        await api.SendChannelMessageAsync("g-1", "已确认", null, interactionCtx, null);
        var replyCall = transport.Requests.Last();
        var replyJson = JsonNode.Parse(replyCall.Body!)!.AsObject();
        Assert.Equal("event-1", replyJson["event_id"]!.GetValue<string>());
        Assert.Null(replyJson["msg_id"]);
    }

    [Fact]
    public async Task QApi_ParsesErrCodeAndTraceIdInErrors()
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions(), null);
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.BadRequest,
            """{"err_code":40034005,"message":"回复消息msg_id已过期","trace_id":"trace-xyz"}""");

        var ex = await Assert.ThrowsAsync<QApiException>(() => api.SendGroupMessageAsync("g-1", "hi"));
        Assert.Equal(40034005, ex.Code);
        Assert.Equal("trace-xyz", ex.TraceId);
    }

    [Fact]
    public void QDispatcher_ParsesAttachmentsQuoteCardMentionsAndInteractionEvents()
    {
        using var services = CreateServiceProvider();
        var dispatcher = CreateDispatcher(services);

        var payload = """
                      {
                        "t": "GROUP_AT_MESSAGE_CREATE",
                        "d": {
                          "id": "msg-rich-1",
                          "group_openid": "g-1",
                          "union_group_openid": "ug-1",
                          "content": "看看这个",
                          "timestamp": "2026-12-07T09:10:00+08:00",
                          "message_type": 103,
                          "author": {
                            "member_openid": "u-1",
                            "username": "Alice",
                            "avatar": "https://q.qlogo.cn/avatar.png",
                            "union_openid": "uu-1"
                          },
                          "message_scene": {
                            "source": "default",
                            "ext": ["msg_idx=REFIDX_cur", "ref_msg_idx=REFIDX_old"]
                          },
                          "mentions": [
                            { "member_openid": "bot-1", "is_you": true, "scope": "single" },
                            { "member_openid": "u-2", "member_nickname": "Bob", "is_you": false, "scope": "single" }
                          ],
                          "msg_elements": [
                            {
                              "msg_idx": "REFIDX_old",
                              "message_type": 0,
                              "content": "之前的图片消息",
                              "attachments": [
                                { "url": "https://cdn.example.com/old.png", "filename": "old.png", "content_type": "image/png", "width": 100, "height": 100 }
                              ]
                            }
                          ],
                          "attachments": [
                            { "url": "https://cdn.example.com/new.jpg", "filename": "new.jpg", "content_type": "image/jpeg", "width": 200, "height": 300 },
                            { "url": "https://cdn.example.com/voice.silk", "content_type": "voice", "voice_wav_url": "https://cdn.example.com/voice.wav", "asr_refer_text": "你好" }
                          ]
                        }
                      }
                      """;

        var ctx = PopulateContext(services, dispatcher, payload);
        Assert.Equal(103, ctx.MessageTypeCode);
        Assert.Equal("REFIDX_cur", ctx.MessageScene?.MsgIdx);
        Assert.Equal("REFIDX_old", ctx.MessageScene?.RefMsgIdx);
        Assert.Equal("https://q.qlogo.cn/avatar.png", ctx.AuthorAvatar);
        Assert.Equal("ug-1", ctx.UnionGroupOpenId);

        var rich = ctx.GetRichMessage();
        var quote = Assert.Single(rich.OfType<QuotedMessage>());
        Assert.Equal("REFIDX_old", quote.MessageIdx);
        Assert.Equal("之前的图片消息", quote.Content);
        Assert.Single(quote.Elements.OfType<LinkImage>());

        var at = Assert.Single(rich.OfType<At>());
        Assert.Equal("u-2", at.UserId);
        Assert.Equal("Bob", at.DisplayName);

        var img = Assert.Single(rich.OfType<LinkImage>());
        Assert.Equal("https://cdn.example.com/new.jpg", img.Uri);

        var voice = Assert.Single(rich.OfType<Voice>());
        Assert.Equal("你好", voice.AsrReferText);
        Assert.Equal("https://cdn.example.com/voice.wav", voice.WavUrl);

        var arkPayload = """
                         {
                           "t": "C2C_MESSAGE_CREATE",
                           "d": {
                             "id": "msg-ark-1",
                             "content": "[卡片消息]",
                             "message_type": 3,
                             "timestamp": "2026-12-07T09:11:00+08:00",
                             "author": { "user_openid": "u-c2c" },
                             "ark_data": {
                               "ark_type": "miniapp",
                               "ark_name": "小程序",
                               "prompt": "每日打卡",
                               "fields": { "title": "打卡标题" }
                             }
                           }
                         }
                         """;
        var arkCtx = PopulateContext(services, dispatcher, arkPayload);
        var card = Assert.Single(arkCtx.GetRichMessage().OfType<QArkCard>());
        Assert.Equal("miniapp", card.Data.ArkType);
        Assert.Equal("打卡标题", card.Data.Fields["title"]);

        var interactionPayload = """
                                 {
                                   "t": "INTERACTION_CREATE",
                                   "d": {
                                     "id": "inter-123",
                                     "type": 11,
                                     "scene": "group",
                                     "chat_type": 1,
                                     "group_openid": "g-1",
                                     "group_member_openid": "u-1",
                                     "timestamp": "2026-12-07T09:12:00+08:00",
                                     "data": {
                                       "type": 11,
                                       "resolved": { "button_id": "b1", "button_data": "cmd:go" }
                                     }
                                   }
                                 }
                                 """;
        Assert.True(dispatcher.CanDispatch(InboundMessage.FromRawText(interactionPayload)));
        var interCtx = PopulateContext(services, dispatcher, interactionPayload);
        Assert.Equal("inter-123", interCtx.Interaction?.InteractionId);
        Assert.Equal("INTERACTION_CREATE:inter-123", interCtx.MessageId);
        Assert.Equal("cmd:go", interCtx.Interaction?.ButtonData);
        Assert.Equal("g-1", interCtx.MessageIdentity?.Id);
        Assert.Equal("u-1", interCtx.MessageUserIdentity?.UserId);
    }

    [Theory]
    [InlineData(MessageType.Channel, """{"id":"button","group_openid":"g-1","group_member_openid":"u-1","data":{"resolved":{"button_id":"b-1"}}}""")]
    [InlineData(MessageType.Private, """{"id":"button","user_openid":"u-1","data":{}}""")]
    public async Task QDispatcher_InteractionLeavesPendingChatSessionForNextMessage(MessageType messageType, string payload)
    {
        using var services = CreateServiceProvider();
        var dispatcher = CreateDispatcher(services);
        var interaction = PopulateContext(services, dispatcher, $$"""{"t":"INTERACTION_CREATE","d":{{payload}}}""");
        using var rawDocument = interaction.RawJsonDocument;

        var conversationId = messageType == MessageType.Channel ? "g-1" : "u-1";
        var identity = new MessageIdentity(conversationId, messageType);
        var userIdentity = new MessageUserIdentity(identity, "u-1");
        Assert.True(interaction.IsNotice);
        Assert.Equal(identity, interaction.MessageIdentity);
        Assert.Equal(userIdentity, interaction.MessageUserIdentity);

        var botOptions = new BotOptions();
        var converter = services.GetRequiredService<IRichMessageConverter>();
        var analyzer = new CommandLineAnalyzer(botOptions);
        var sessions = new AsyncMessageSessionManager(converter, analyzer);
        var catalog = new PluginCatalog(null!, NullLogger<PluginCatalog>.Instance, botOptions);
        var runtime = new PluginRuntime(analyzer, NullLogger<PluginRuntime>.Instance, sessions,
            null!, catalog, null!, new TestPluginSwitchingConfiguration());

        var register = typeof(AsyncMessageSessionManager).GetMethod("Register", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var nextMessage = (IAsyncMessage)Activator.CreateInstance(register.GetParameters()[1].ParameterType, nonPublic: true)!;
        register.Invoke(sessions, [userIdentity, nextMessage]);

        await runtime.HandleMessageAsync(interaction);
        await runtime.HandleMessageAsync(new QMessageContext(converter)
        {
            MessageIdentity = identity,
            MessageUserIdentity = userIdentity,
            MessageId = "chat",
            TextMessage = "用户回复"
        });

        Assert.Equal("chat", (await nextMessage.GetNextMessageAsync(1)).MessageId);
    }

    [Fact]
    public void QMessageConverter_DecodesNewQQBotAtTags()
    {
        var converter = new QMessageConverter();
        var rich = converter.Decode("""Hello <qqbot-at-user id="user_1" /> and <qqbot-at-everyone />!""".AsMemory());

        Assert.Contains(rich.OfType<At>(), a => a.UserId == "user_1");
        Assert.Single(rich.OfType<AtEveryone>());
    }

    private static ServiceProvider CreateServiceProvider()
    {
        return new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRichMessageConverter, QMessageConverter>()
            .AddScoped<QMessageContext>()
            .BuildServiceProvider();
    }

    private sealed class TestPluginSwitchingConfiguration : IConfiguration<PluginSwitchingConfiguration>
    {
        public PluginSwitchingConfiguration Instance { get; } = new();
    }

    private static QDispatcher CreateDispatcher(ServiceProvider services)
    {
        var botOptions = new BotOptions();
        var loggerFactory = services.GetRequiredService<ILoggerFactory>();
        var dummyManager = new QContactsManager(
            (IQGroupMemberApi?)null,
            new BotTaskScheduler(loggerFactory.CreateLogger<BotTaskScheduler>(), services),
            loggerFactory.CreateLogger<QContactsManager>());
        var enricher = new MessageContextEnricher(dummyManager, botOptions, loggerFactory.CreateLogger<MessageContextEnricher>());
        var coordinator = (MessageDispatchCoordinator)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MessageDispatchCoordinator));
        return new QDispatcher(enricher, coordinator, loggerFactory.CreateLogger<QDispatcher>(), services);
    }

    private static QMessageContext PopulateContext(ServiceProvider services, QDispatcher dispatcher, string rawJson)
    {
        using var scope = services.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<QMessageContext>();
        ctx.PlatformId = PlatformIds.Qq;
        var inbound = InboundMessage.FromRawText(rawJson, "qq-http");

        var method = typeof(QDispatcher).GetMethod("TryPopulateMessageContext", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var args = new object?[] { ctx, inbound, null };
        var ok = (bool)method.Invoke(dispatcher, args)!;
        Assert.True(ok, $"TryPopulateMessageContext failed: {args[2]}");
        return ctx;
    }
}

internal sealed partial class FakeQApiTransport
{
    public void EnqueuePut(string suffix, HttpStatusCode status, string body) => _responses.Enqueue(("PUT", suffix, status, null, body));

    public Task<(HttpStatusCode StatusCode, string Body)> PutAsync(string url, object? body,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => NextAsync("PUT", url, body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body));
}
