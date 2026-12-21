using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

/// <summary>
/// 后台清理 QQ <c>/v2/media-images</c> 素材：启动时清空历史素材，并按队列延迟销毁已发送的素材。
/// </summary>
internal sealed class QMediaImageCleanupService : BackgroundService
{
    private const int MaxDeleteRetries = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private readonly QApi _api;
    private readonly QMediaImageCleanupQueue _queue;
    private readonly QQBotOptions _options;
    private readonly ILogger<QMediaImageCleanupService> _logger;

    public QMediaImageCleanupService(
        QApi api,
        QMediaImageCleanupQueue queue,
        QQBotOptions options,
        ILogger<QMediaImageCleanupService> logger)
    {
        _api = api;
        _queue = queue;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield so WebApplication.StartAsync is never blocked synchronously.
        await Task.Yield();

        var delaySeconds = _options.RichMessageOptions.MediaImageDeleteDelaySeconds;
        if (_options.RichMessageOptions.ClearMediaImagesOnStartup && delaySeconds >= 0)
        {
            if (_api.Connector is { Connection: var conn } &&
                (string.IsNullOrWhiteSpace(conn.AppId) || string.IsNullOrWhiteSpace(conn.ClientSecret)))
            {
                _logger.LogDebug("QQ AppId 或 ClientSecret 未配置，跳过启动时素材清理。");
            }
            else
            {
                try
                {
                    TimeSpan? olderThan = delaySeconds > 0 ? TimeSpan.FromSeconds(delaySeconds) : null;
                    var deleted = await _api.ClearAllMediaImagesAsync(
                        olderThan,
                        skipScheduled: true,
                        scheduleRemaining: delaySeconds > 0,
                        stoppingToken);
                    if (deleted > 0)
                    {
                        if (delaySeconds > 0)
                        {
                            _logger.LogInformation("QQ 启动时已清理 {Count} 张早于 {DelaySeconds}s 的历史素材图片。", deleted, delaySeconds);
                        }
                        else
                        {
                            _logger.LogInformation("QQ 启动时已清空 {Count} 张历史素材图片。", deleted);
                        }
                    }
                    else
                    {
                        _logger.LogDebug("QQ 启动时无需立即清理历史素材图片。");
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "QQ 启动时清理历史素材失败，将继续运行后台延迟销毁服务。");
                }
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            QScheduledMediaImageDelete item;
            try
            {
                item = await _queue.WaitNextDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            if (_api.IsInFlightMediaImage(item.ImageId))
            {
                _queue.ScheduleDelete(item.ImageId, RetryDelay, item.Attempt);
                continue;
            }

            try
            {
                await _api.DeleteMediaImageAsync(item.ImageId, stoppingToken);
                _logger.LogDebug("已自动销毁 QQ 素材图片 {ImageId}。", item.ImageId);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (QApiException ex) when (ex.Code == QApi.MediaImageNotFoundCode)
            {
                _api.RemoveCachedMediaImageById(item.ImageId);
                _logger.LogDebug("QQ 素材图片 {ImageId} 已不存在 (40035008)，跳过销毁。", item.ImageId);
            }
            catch (Exception ex)
            {
                if (item.Attempt < MaxDeleteRetries)
                {
                    _logger.LogWarning(ex,
                        "销毁 QQ 素材图片 {ImageId} 失败（第 {Attempt}/{MaxRetries} 次），将在 {DelaySeconds}s 后重试。",
                        item.ImageId, item.Attempt + 1, MaxDeleteRetries, (int)RetryDelay.TotalSeconds);
                    _queue.ScheduleDelete(item.ImageId, RetryDelay, item.Attempt + 1);
                }
                else
                {
                    _logger.LogWarning(ex,
                        "销毁 QQ 素材图片 {ImageId} 连续失败（已重试 {MaxRetries} 次），放弃本次销毁。",
                        item.ImageId, MaxDeleteRetries);
                }
            }
        }
    }
}
