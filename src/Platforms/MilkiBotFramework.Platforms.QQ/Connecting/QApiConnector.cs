using System.Text.Json;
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
    private QConnection _connection = new();
    private Task? _dispatchTask;
    internal QEventInbox Inbox { get; } = new();

    public QApiConnector(LightHttpClient httpClient, ILogger<QApiConnector> logger, WebApplication webApplication)
        : base(null, logger, webApplication)
    {
        _logger = logger;
        _httpClient = httpClient;
    }

    public string PlatformId => PlatformIds.Qq;

    public QConnection Connection
    {
        get => _connection;
        set
        {
            ConnectionType = value.Mode switch
            {
                QEventMode.Webhook => ConnectionType.Http,
                QEventMode.WebSocket => ConnectionType.WebSocket,
                _ => throw new ArgumentOutOfRangeException(nameof(value))
            };
            _connection = value;
        }
    }

    public override Type HttpMiddlewareType => typeof(QApiHttpMiddleware);

    public override string? BindingPath
    {
        get => QApiHttpMiddleware.GetCallbackPath(Connection.CallbackPath);
        set => Connection.CallbackPath = value;
    }

    public string Host => QApiTokenHelper.GetHost(Connection);
    public int MessageSequence => Inbox.Sequence ?? 0;

    public override async Task ConnectAsync(CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Connection.AppId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Connection.ClientSecret);
        // Webhook 验签只依赖本地密钥，发送消息和网关发现按需获取令牌。
        await base.ConnectAsync(cancellationToken);
        _dispatchTask = Inbox.DispatchAsync(PublishInboundMessageAsync, _logger);
    }

    public override async Task DisconnectAsync()
    {
        try
        {
            await base.DisconnectAsync();
        }
        finally
        {
            Inbox.Complete();
            if (_dispatchTask != null)
            {
                try
                {
                    await _dispatchTask.WaitAsync(MessageTimeout);
                }
                catch (TimeoutException)
                {
                    _logger.LogWarning("等待 QQ 事件处理完成超时，部分插件可能仍在运行");
                }
            }
        }
    }

    public Task HandleEventAsync(OpCode opCode, JsonNode json)
    {
        if (opCode != OpCode.Dispatch) return Task.CompletedTask;
        var payload = json.Deserialize<QPayload>();
        if (payload.IsEvent && !Inbox.TryAccept(payload, json.ToJsonString(), "qq-http"))
            throw new InvalidOperationException("QQ 事件队列已满或已关闭。");
        return Task.CompletedTask;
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
            var (accessToken, expireTime) = await QApiTokenHelper.RequestAccessTokenAsync(
                _httpClient, Connection, cancellationToken);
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

    public static async Task<(string AccessToken, DateTime ExpireTime)> RequestAccessTokenAsync(
        LightHttpClient httpClient, QConnection connection, CancellationToken cancellationToken)
    {
        var (status, response) = await httpClient.HttpPostOnceAsync(
            "https://bots.qq.com/app/getAppAccessToken",
            new
            {
                appId = connection.AppId,
                clientSecret = connection.ClientSecret
            }, cancellationToken: cancellationToken);

        if ((int)status is < 200 or >= 300)
            throw new QApiException($"HTTP {(int)status}", "获取 QQ AccessToken 失败", status);
        var result = JsonNode.Parse(response);
        var accessToken = result?["access_token"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(accessToken) || !int.TryParse(result?["expires_in"]?.ToString(), out var expiresIn)
            || expiresIn <= 0)
        {
            throw new QApiException(result?["code"]?.ToString() ?? "获取 QQ AccessToken 失败",
                result?["message"]?.ToString());
        }
        return (accessToken, DateTime.Now.AddSeconds(expiresIn));
    }
}
