using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

/// <summary>单例回调中间件，同一机器人复用一份签名密钥，随宿主释放。</summary>
public sealed class QApiHttpMiddleware(QApiConnector connector) : IMiddleware, IDisposable
{
    private readonly PathString _path = new(connector.BindingPath);
    private readonly QWebhookSignature _signature = new(connector.Connection.ClientSecret!);

    public void Dispose() => _signature.Dispose();

    internal static string GetCallbackPath(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return "/qq/callback";
        var path = configured.Trim();
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            return PathString.FromUriComponent(uri).Value!;
        return path.StartsWith('/') ? path : "/" + path;
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var connection = connector.Connection;
        if (connection.Mode != QEventMode.Webhook || !request.Path.Equals(_path))
        {
            await next(context);
            return;
        }

        if (!HttpMethods.IsPost(request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        var appId = request.Headers["X-Bot-Appid"].ToString();
        if (appId.Length > 0 && appId != connection.AppId)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        // 在读取前限制 Kestrel 的请求体大小，包括分块传输；保留宿主更严格的限制。
        if (request.ContentLength > QPayload.MaxBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }
        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false, MaxRequestBodySize: null or > QPayload.MaxBytes })
            limit.MaxRequestBodySize = QPayload.MaxBytes;

        // 验签使用原始字节，不经 StreamReader 的 BOM、换行或编码转换。
        using var body = new MemoryStream();
        await request.Body.CopyToAsync(body, context.RequestAborted);
        var bytes = body.GetBuffer().AsMemory(0, (int)body.Length);
        var headers = request.Headers;
        var signed = headers.ContainsKey("X-Signature-Ed25519") || headers.ContainsKey("X-Signature-Timestamp");
        if (signed && !_signature.Verify(headers["X-Signature-Timestamp"].ToString(),
                bytes.Span, headers["X-Signature-Ed25519"].ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        QPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<QPayload>(bytes.Span);
        }
        catch (JsonException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // 官方地址验证示例只携带 X-Bot-Appid。未签名请求仅能应答该类挑战。
        if (!signed && (payload.Op != OpCode.Validate || appId.Length == 0))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (payload.Op == OpCode.Validate)
        {
            await RespondToChallengeAsync(context, payload.Data);
            return;
        }

        if (!payload.IsEvent)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var accepted = connector.Inbox.TryAccept(payload, Encoding.UTF8.GetString(bytes.Span), "qq-http");
        await context.Response.WriteAsJsonAsync(new { op = (int)OpCode.HTTPCallbackACK, d = accepted ? 0 : 1 },
            context.RequestAborted);
    }

    private async Task RespondToChallengeAsync(HttpContext context, JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("plain_token", out var token) || token.ValueKind != JsonValueKind.String
            || !data.TryGetProperty("event_ts", out var timestamp) || timestamp.ValueKind != JsonValueKind.String
            || token.GetString() is not { Length: > 0 } plainToken
            || timestamp.GetString() is not { Length: > 0 } eventTs
            || !eventTs.All(char.IsAsciiDigit)
            || !plainToken.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '=' or '+' or '/'))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        await context.Response.WriteAsJsonAsync(new
        {
            plain_token = plainToken,
            signature = _signature.Sign(eventTs, plainToken)
        }, context.RequestAborted);
    }
}
