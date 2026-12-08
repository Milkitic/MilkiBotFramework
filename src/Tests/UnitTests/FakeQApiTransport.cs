using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MilkiBotFramework.Platforms.QQ.Connecting;
using Xunit;

namespace UnitTests;

internal sealed record RecordedRequest(string Method, string Url, string? Body);

internal sealed partial class FakeQApiTransport : IQApiTransport
{
    private readonly Queue<(string Method, string Suffix, HttpStatusCode Status, string? ETag, string Body)> _responses = new();
    public List<RecordedRequest> Requests { get; } = [];
    public string Host => "api.bot.qq.com";

    public ValueTask<string> GetAuthorizationAsync(CancellationToken cancellationToken) => ValueTask.FromResult("QQBot test-token");

    public void EnqueueGet(string suffix, HttpStatusCode status, string body) => _responses.Enqueue(("GET", suffix, status, null, body));
    public void EnqueuePost(string suffix, HttpStatusCode status, string body) => _responses.Enqueue(("POST", suffix, status, null, body));
    public void EnqueueDelete(string suffix, HttpStatusCode status, string body) => _responses.Enqueue(("DELETE", suffix, status, null, body));
    public void EnqueuePutBinary(string url, HttpStatusCode status, string? etag, string body) => _responses.Enqueue(("PUT_BIN", url, status, etag, body));

    public Task<(HttpStatusCode StatusCode, string Body)> GetAsync(string url, IReadOnlyDictionary<string, string>? queries,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => NextAsync("GET", url, null);

    public Task<(HttpStatusCode StatusCode, string Body)> PostAsync(string url, object? body,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => NextAsync("POST", url, body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body));

    public Task<(HttpStatusCode StatusCode, string Body)> DeleteAsync(string url,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => NextAsync("DELETE", url, null);

    public Task<(HttpStatusCode StatusCode, string? ETag, string Body)> PutBinaryAsync(string url,
        ReadOnlyMemory<byte> payload, string contentType, CancellationToken cancellationToken)
    {
        Requests.Add(new RecordedRequest("PUT_BIN", url, $"[{payload.Length} bytes]"));
        var next = _responses.Dequeue();
        Assert.Equal("PUT_BIN", next.Method);
        Assert.EndsWith(next.Suffix, url, StringComparison.Ordinal);
        return Task.FromResult((next.Status, next.ETag, next.Body));
    }

    private Task<(HttpStatusCode StatusCode, string Body)> NextAsync(string method, string url, string? body)
    {
        Requests.Add(new RecordedRequest(method, url, body));
        var next = _responses.Dequeue();
        Assert.Equal(method, next.Method);
        Assert.EndsWith(next.Suffix, url, StringComparison.Ordinal);
        return Task.FromResult((next.Status, next.Body));
    }
}
