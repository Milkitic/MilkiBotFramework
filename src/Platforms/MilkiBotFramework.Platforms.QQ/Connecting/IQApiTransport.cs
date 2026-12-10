using System.Net;
using MilkiBotFramework.Connecting;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

internal interface IQApiTransport
{
    string Host { get; }
    ValueTask<string> GetAuthorizationAsync(CancellationToken cancellationToken);
    Task<(HttpStatusCode StatusCode, string Body)> GetAsync(string url, IReadOnlyDictionary<string, string>? queries, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken);
    Task<(HttpStatusCode StatusCode, string Body)> PostAsync(string url, object? body, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken);
    Task<(HttpStatusCode StatusCode, string Body)> PutAsync(string url, object? body, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken);
    Task<(HttpStatusCode StatusCode, string Body)> DeleteAsync(string url, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken);
    Task<(HttpStatusCode StatusCode, string? ETag, string Body)> PutBinaryAsync(string url, ReadOnlyMemory<byte> payload, string contentType, CancellationToken cancellationToken);
}

internal sealed class DefaultQApiTransport(LightHttpClient lightHttpClient, QApiConnector connector) : IQApiTransport
{
    public string Host => connector.Host;

    public ValueTask<string> GetAuthorizationAsync(CancellationToken cancellationToken)
        => connector.GetAuthorizationAsync(cancellationToken);

    public Task<(HttpStatusCode StatusCode, string Body)> GetAsync(string url, IReadOnlyDictionary<string, string>? queries,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => lightHttpClient.HttpGetOnceAsync(url, queries, headers, cancellationToken);

    public Task<(HttpStatusCode StatusCode, string Body)> PostAsync(string url, object? body,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => lightHttpClient.HttpPostOnceAsync(url, body, headers, cancellationToken);

    public Task<(HttpStatusCode StatusCode, string Body)> PutAsync(string url, object? body,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => lightHttpClient.HttpPutOnceAsync(url, body, headers, cancellationToken);

    public Task<(HttpStatusCode StatusCode, string Body)> DeleteAsync(string url,
        IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
        => lightHttpClient.HttpDeleteOnceAsync(url, headers, cancellationToken);

    public Task<(HttpStatusCode StatusCode, string? ETag, string Body)> PutBinaryAsync(string url,
        ReadOnlyMemory<byte> payload, string contentType, CancellationToken cancellationToken)
        => lightHttpClient.HttpPutBinaryOnceAsync(url, payload, contentType, null, cancellationToken);
}
