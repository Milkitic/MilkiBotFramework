using System;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MilkiBotFramework.Imaging;
using MilkiBotFramework.Messaging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ;
using MilkiBotFramework.Platforms.QQ.Connecting;
using MilkiBotFramework.Platforms.QQ.Messaging;
using MilkiBotFramework.Platforms.QQ.ObjectStore;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace UnitTests;

public class QQImageUploadTests
{
    [Theory]
    [InlineData(MessageType.Channel, "/v2/groups/target")]
    [InlineData(MessageType.Private, "/v2/users/target")]
    public async Task RepliesWithNativePngEvenWhenOssIsConfigured(MessageType type, string endpoint)
    {
        var transport = new FakeQApiTransport();
        var oss = new RecordingOssProvider();
        var api = new QApi(transport, null, new QQBotOptions(), oss);
        transport.EnqueuePost($"{endpoint}/files", HttpStatusCode.OK, """{"file_info":"native"}""");
        transport.EnqueuePost($"{endpoint}/messages", HttpStatusCode.OK, """{"id":"sent"}""");

        var context = new QMessageContext(new QMessageConverter())
        {
            MessageId = "incoming",
            MessageIdentity = new MessageIdentity("target", type)
        };
        using var image = new MemoryImage(new Image<Rgba32>(4, 4), ImageType.Webp);
        if (type == MessageType.Channel)
            await api.SendChannelMessageAsync("target", "", image, context, null);
        else
            await api.SendPrivateMessageAsync("target", "", image, context);

        Assert.Equal(0, oss.UploadCount);
        Assert.Equal(2, transport.Requests.Count);
        var upload = JsonNode.Parse(transport.Requests[0].Body!)!;
        Assert.Equal(1, upload["file_type"]!.GetValue<int>());
        Assert.EndsWith(".png", upload["file_name"]!.GetValue<string>());
        var encoded = Convert.FromBase64String(upload["file_data"]!.GetValue<string>());
        Assert.Equal(ImageType.Png, ImageHelper.GetKnownImageType(encoded));
        Assert.Null(upload["url"]);
        var message = JsonNode.Parse(transport.Requests[1].Body!)!;
        Assert.Equal(7, message["msg_type"]!.GetValue<int>());
        Assert.Equal("native", message["media"]!["file_info"]!.GetValue<string>());
        Assert.Equal("incoming", message["msg_id"]!.GetValue<string>());
        Assert.Equal(1, message["msg_seq"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RetriesDownloadFailureWithOfficialChunkedUploadBeforeOss(int firstIndex)
    {
        var transport = new FakeQApiTransport();
        var oss = new RecordingOssProvider();
        var api = new QApi(transport, null, new QQBotOptions(), oss);
        transport.EnqueuePost("/files", HttpStatusCode.BadRequest, """{"code":40093007}""");
        transport.EnqueuePost("/upload_prepare", HttpStatusCode.OK,
            $$"""
            {
              "upload_id":"chunk",
              "block_size":"64",
              "parts":[
                {"index":{{firstIndex + 1}},"presigned_url":"https://cos.example.com/2"},
                {"index":{{firstIndex}},"presigned_url":"https://cos.example.com/1"}
              ]
            }
            """);
        transport.EnqueuePutBinary("https://cos.example.com/2", HttpStatusCode.OK, null, "");
        transport.EnqueuePost("/upload_part_finish", HttpStatusCode.OK, "{}");
        transport.EnqueuePutBinary("https://cos.example.com/1", HttpStatusCode.OK, null, "");
        transport.EnqueuePost("/upload_part_finish", HttpStatusCode.OK, "{}");
        transport.EnqueuePost("/files", HttpStatusCode.OK, """{"file_info":"chunked"}""");
        transport.EnqueuePost("/messages", HttpStatusCode.OK, """{"id":"sent"}""");

        using var image = new MemoryImage(new Image<Rgba32>(4, 4), ImageType.Png);
        await api.SendGroupMessageAsync("target", image);

        Assert.Equal(0, oss.UploadCount);
        var firstFinish = JsonNode.Parse(transport.Requests[3].Body!)!;
        var secondFinish = JsonNode.Parse(transport.Requests[5].Body!)!;
        Assert.Equal(firstIndex + 1, firstFinish["part_index"]!.GetValue<int>());
        Assert.InRange(int.Parse(firstFinish["block_size"]!.GetValue<string>(), CultureInfo.InvariantCulture), 1, 63);
        Assert.Equal(firstIndex, secondFinish["part_index"]!.GetValue<int>());
        Assert.Equal("64", secondFinish["block_size"]!.GetValue<string>());
        var merge = JsonNode.Parse(transport.Requests[6].Body!)!;
        Assert.Equal("chunk", merge["upload_id"]!.GetValue<string>());
    }

    [Fact]
    public async Task FallsBackToOssWhenOfficialUploadFails()
    {
        var transport = new FakeQApiTransport();
        var oss = new RecordingOssProvider();
        var api = new QApi(transport, null, new QQBotOptions(), oss);
        transport.EnqueuePost("/files", HttpStatusCode.BadRequest, """{"code":40093007}""");
        transport.EnqueuePost("/upload_prepare", HttpStatusCode.Forbidden, """{"code":123}""");
        transport.EnqueuePost("/files", HttpStatusCode.OK, """{"file_info":"oss"}""");
        transport.EnqueuePost("/messages", HttpStatusCode.OK, """{"id":"sent"}""");

        using var image = new MemoryImage(new Image<Rgba32>(4, 4), ImageType.Png);
        await api.SendGroupMessageAsync("target", image);

        Assert.Equal(1, oss.UploadCount);
        Assert.Contains("https://oss.example.com/image.png", transport.Requests[2].Body);
        Assert.Contains("\"file_info\":\"oss\"", transport.Requests[3].Body);
    }

    [Fact]
    public async Task UsesOfficialImageLibraryAndReusesUnexpiredMaterial()
    {
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, new QQBotOptions());
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"material","presigned_url":"https://cos.example.com/image"}""");
        transport.EnqueuePutBinary("https://cos.example.com/image", HttpStatusCode.OK, "\"etag\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img","url":"qqbot-media://image/v1/token","ttl":300}""");
        byte[] bytes = [1, 2, 3];

        var result = await api.UploadMediaImageAsync(bytes, "image.png", "image/png");
        var cached = await api.UploadMediaImageAsync(bytes, "image.png", "image/png");

        Assert.Equal("qqbot-media://image/v1/token", result.Url);
        Assert.Same(result, cached);
        Assert.Equal(3, transport.Requests.Count);
    }

    private sealed class RecordingOssProvider : IObjectStorageProvider
    {
        public int UploadCount { get; private set; }

        public Task<string> UploadImage(string path)
        {
            UploadCount++;
            return Task.FromResult("https://oss.example.com/image.png");
        }

        public Task<string> UploadImage(Image image, ImageEncodingOptions encodingOptions)
            => UploadImage("image.png");
    }
}
