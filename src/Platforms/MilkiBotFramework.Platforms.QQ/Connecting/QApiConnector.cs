using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using MilkiBotFramework.Aspnetcore;
using MilkiBotFramework.Connecting;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

public class QApiConnector : AspnetcoreConnector, IPlatformConnector
{
    private readonly LightHttpClient _httpClient;

    private readonly ILogger<QApiConnector> _logger;

    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private volatile AccessToken? _cachedToken;
    private int _lastSequence;
    private ConcurrentDictionary<string, DateTimeOffset> _cachedMessages = new();

    public QApiConnector(LightHttpClient httpClient, ILogger<QApiConnector> logger, WebApplication webApplication)
        : base(null, logger, webApplication)
    {
        _logger = logger;
        _httpClient = httpClient;
    }

    public string PlatformId => PlatformIds.Qq;

    public QConnection Connection { get; set; } = new();
    public override string? BindingPath
    {
        get => Connection.CallbackPath ?? string.Empty;
        set => Connection.CallbackPath = value;
    }

    public string Host
    {
        get
        {
            if (Connection == null) throw new ArgumentNullException(nameof(Connection), default(string));
            return QApiTokenHelper.GetHost(Connection);
        }
    }

    public int MessageSequence => _lastSequence;

    public override async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (Connection == null) throw new ArgumentNullException(nameof(Connection), default(string));
        await GetAuthorizationAsync(cancellationToken);
        await base.ConnectAsync(cancellationToken);
    }

    public async Task HandleEventAsync(OpCode opCode, JsonNode json)
    {
        var id = json["id"]?.GetValue<string>();
        if (id == null || _cachedMessages.TryAdd(id, DateTimeOffset.Now))
        {
            var jsonString = json.ToJsonString();
            _logger.LogDebug(jsonString);
            await PublishInboundMessageAsync(InboundMessage.FromRawText(jsonString, "qq-http"));
        }
    }

    public ValueTask<string> GetAuthorizationAsync()
    {
        return GetAuthorizationAsync(CancellationToken.None);
    }

    internal async ValueTask<string> GetAuthorizationAsync(CancellationToken cancellationToken)
    {
        if (_cachedToken is { } cached && cached.ExpireTime > DateTime.Now.AddMinutes(1))
        {
            return cached.Authorization;
        }

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_cachedToken is { } current && current.ExpireTime > DateTime.Now.AddMinutes(1))
            {
                return current.Authorization;
            }

            _logger.LogInformation("Refreshing QQ bot access token.");
            var (accessToken, expireTime) = await QApiTokenHelper.RequestAccessTokenAsync(_httpClient, Connection);
            var refreshed = new AccessToken($"QQBot {accessToken}", expireTime);
            _cachedToken = refreshed;
            return refreshed.Authorization;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private sealed record AccessToken(string Authorization, DateTime ExpireTime);
}

internal static class QApiTokenHelper
{
    private const string ProductHost = "api.bot.qq.com";
    private const string SandboxHost = "sandbox.api.sgroup.qq.com";

    public static string GetHost(QConnection connection)
    {
        if (!string.IsNullOrWhiteSpace(connection.ApiHost))
        {
            return connection.ApiHost.Trim();
        }

        return connection.IsDevelopment ? SandboxHost : ProductHost;
    }

    public static async Task<(string AccessToken, DateTime ExpireTime)> RequestAccessTokenAsync(LightHttpClient httpClient, QConnection connection)
    {
        var response = await httpClient.HttpPost<string>(
            "https://bots.qq.com/app/getAppAccessToken",
            new
            {
                appId = connection.AppId,
                clientSecret = connection.ClientSecret
            });

        var jsonNode = JsonNode.Parse(response)!;
        ValidateResult(jsonNode);

        var accessToken = jsonNode["access_token"]!.GetValue<string>();
        var expiresIn = int.Parse(jsonNode["expires_in"]!.GetValue<string>());
        return (accessToken, DateTime.Now.AddSeconds(expiresIn));
    }

    public static void ValidateResult(JsonNode jsonNode)
    {
        var code = jsonNode["code"];
        if (code != null)
        {
            var message = jsonNode["message"];
            throw new QApiException(code.GetValue<int>().ToString(), message?.GetValue<string>());
        }
    }
}
