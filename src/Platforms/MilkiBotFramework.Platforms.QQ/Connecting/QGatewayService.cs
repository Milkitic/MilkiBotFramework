using System.Net;
using System.Net.WebSockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MilkiBotFramework.Platforms.QQ.ContactsManaging;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

/// <summary>由 ASP.NET 主机管理连接生命周期，启动超时令牌不参与长连接。</summary>
internal sealed class QGatewayService(QApi api, QContactsManager contacts, QQBotOptions options,
    ILogger<QGatewayService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connector = api.Connector;
        var session = new QGatewaySession(connector.Connection.Intents, connector.Inbox, contacts.UpdateSelfInfo, logger);
        Uri? endpoint = null;
        var nextLookup = DateTimeOffset.MinValue;
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                // /gateway 常规限额为每分钟两次，短线重连复用上次地址。
                if (endpoint == null)
                {
                    var delay = nextLookup - DateTimeOffset.UtcNow;
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, stoppingToken);
                    nextLookup = DateTimeOffset.UtcNow.AddSeconds(30);
                    endpoint = await api.GetGatewayAsync(stoppingToken);
                }

                using var socket = new ClientWebSocket();
                if (options.HttpOptions.ProxyUrl is { Length: > 0 } proxy)
                    socket.Options.Proxy = new WebProxy(proxy);

                var token = await connector.GetAuthorizationAsync(stoppingToken);
                using (var startup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
                {
                    startup.CancelAfter(TimeSpan.FromSeconds(30));
                    await socket.ConnectAsync(endpoint, startup.Token);
                }
                connected = true;
                await session.RunAsync(socket, token, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "QQ 网关连接中断，将自动重连");
            }

            if (DateTimeOffset.UtcNow >= nextLookup) endpoint = null;
            failures = connected && session.Authenticated ? 0 : Math.Min(5, failures + 1);
            await Task.Delay(TimeSpan.FromSeconds((1 << failures) + Random.Shared.NextDouble()), stoppingToken);
        }
    }
}
