using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

public partial class QApi
{
    private const int DirectBinaryUploadLimitBytes = 5_000_000;
    private const int MediaImageQuotaExceededCode = 40035007;
    internal const int MediaImageNotFoundCode = 40035008;
    private static readonly TimeSpan ImmediateDeleteTimeout = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, CachedMediaImage> _mediaImageCache = new(StringComparer.Ordinal);
    private readonly object _inFlightMediaImagesLock = new();
    private readonly Dictionary<string, int> _inFlightMediaImageCounts = new(StringComparer.Ordinal);

    /// <summary>
    /// 上传图片至 QQ 平台素材库（<c>/v2/media-images</c>），返回可用于 Markdown 的 <c>qqbot-media://</c> 链接与图片 ID。
    /// </summary>
    public Task<QMediaImageUploadResult> UploadMediaImageAsync(byte[] imageBytes, string fileName, string contentType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

        if (imageBytes.Length == 0 || imageBytes.Length > QImagePayloadHelper.MarkdownMediaImageLimitBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(imageBytes), "QQ 素材图片大小必须大于 0 且不超过 10MB。");
        }

        return UploadMediaImageCoreAsync(imageBytes, fileName, contentType, useCache: true, cancellationToken);
    }

    /// <summary>
    /// 查询当前机器人素材库中的有效图片列表（<c>GET /v2/media-images</c>）。
    /// </summary>
    public async Task<QMediaImagesPage> GetMediaImagesAsync(string? cursor = null, CancellationToken cancellationToken = default)
    {
        var url = $"https://{_transport.Host}/v2/media-images";
        var queries = string.IsNullOrWhiteSpace(cursor)
            ? null
            : new Dictionary<string, string> { ["cursor"] = cursor };
        var result = await GetAsync(url, queries, cancellationToken);

        var images = new List<QMediaImageItem>();
        if (result["images"] is JsonArray array)
        {
            foreach (var node in array)
            {
                if (node is not JsonObject obj) continue;
                images.Add(new QMediaImageItem
                {
                    ImageId = QMemberRoleParser.GetOptionalString(obj["image_id"]) ?? string.Empty,
                    Url = QMemberRoleParser.GetOptionalString(obj["url"]) ?? string.Empty,
                    FileName = QMemberRoleParser.GetOptionalString(obj["file_name"]),
                    PreviewUrl = QMemberRoleParser.GetOptionalString(obj["preview_url"]),
                    CreatedAt = ParseOptionalInt64(obj["created_at"]),
                    ExpiresAt = ParseOptionalInt64(obj["expires_at"])
                });
            }
        }

        var nextCursor = QMemberRoleParser.GetOptionalString(result["next_cursor"]);
        var total = ParseOptionalInt32(result["total"]) ?? images.Count;
        return new QMediaImagesPage
        {
            Images = images,
            NextCursor = string.IsNullOrEmpty(nextCursor) ? null : nextCursor,
            Total = total
        };
    }

    /// <summary>
    /// 删除素材库中的指定图片以释放配额（<c>DELETE /v2/media-images/{image_id}/delete</c>）。
    /// </summary>
    public async Task DeleteMediaImageAsync(string imageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageId);

        var url = $"https://{_transport.Host}/v2/media-images/{Uri.EscapeDataString(imageId)}/delete";
        await DeleteAsync(url, cancellationToken);

        RemoveCachedMediaImageById(imageId);
        _mediaImageCleanupQueue?.TryCancel(imageId);
    }

    /// <summary>
    /// 清空当前机器人素材库中的所有有效图片（跳过正在发送中的图片）。
    /// </summary>
    public Task<int> ClearAllMediaImagesAsync(CancellationToken cancellationToken = default)
    {
        return ClearAllMediaImagesAsync(olderThan: null, skipScheduled: false, scheduleRemaining: false, cancellationToken);
    }

    /// <summary>
    /// 清理当前机器人素材库中创建时间早于指定时长（<paramref name="olderThan"/>）的图片（跳过正在发送中的图片）。
    /// </summary>
    public Task<int> ClearAllMediaImagesAsync(TimeSpan olderThan, CancellationToken cancellationToken = default)
    {
        return ClearAllMediaImagesAsync(olderThan, skipScheduled: false, scheduleRemaining: false, cancellationToken);
    }

    internal async Task<int> ClearAllMediaImagesAsync(
        TimeSpan? olderThan,
        bool skipScheduled,
        bool scheduleRemaining,
        CancellationToken cancellationToken = default)
    {
        var allImages = await ListAllMediaImagesAsync(cancellationToken);
        if (allImages.Count == 0)
        {
            _mediaImageCache.Clear();
            return 0;
        }

        var now = (_mediaImageCleanupQueue?.TimeProvider ?? TimeProvider.System).GetUtcNow();
        long? cutoffUnixSeconds = olderThan is { } threshold && threshold > TimeSpan.Zero
            ? (now - threshold).ToUnixTimeSeconds()
            : null;

        var deletedCount = 0;
        var failedCount = 0;
        foreach (var item in allImages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsInFlightMediaImage(item.ImageId))
            {
                continue;
            }

            if (skipScheduled && _mediaImageCleanupQueue?.IsScheduled(item.ImageId) == true)
            {
                continue;
            }

            if (cutoffUnixSeconds.HasValue)
            {
                var createdAtSeconds = NormalizeUnixSeconds(item.CreatedAt);
                if (createdAtSeconds <= 0)
                {
                    _logger.LogDebug("QQ 素材图片 {ImageId} 缺少有效创建时间，跳过按保留时长清理。", item.ImageId);
                    continue;
                }

                if (createdAtSeconds > cutoffUnixSeconds.Value)
                {
                    if (scheduleRemaining && _mediaImageCleanupQueue != null)
                    {
                        var remaining = DateTimeOffset.FromUnixTimeSeconds(createdAtSeconds) + olderThan!.Value - now;
                        _mediaImageCleanupQueue.ScheduleDelete(item.ImageId, remaining);
                    }

                    continue;
                }
            }

            try
            {
                await DeleteMediaImageAsync(item.ImageId, cancellationToken);
                deletedCount++;
            }
            catch (QApiException ex) when (ex.Code == MediaImageNotFoundCode)
            {
                RemoveCachedMediaImageById(item.ImageId);
                _mediaImageCleanupQueue?.TryCancel(item.ImageId);
                _logger.LogDebug("清理 QQ 素材图片 {ImageId} 时返回 40035008（已不存在），跳过。", item.ImageId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedCount++;
                _logger.LogWarning(ex, "清理 QQ 素材图片 {ImageId} 失败，将继续清理其余素材。", item.ImageId);
            }
        }

        if (failedCount > 0)
        {
            _logger.LogWarning("QQ 素材库清理完成：成功删除 {DeletedCount} 张，失败 {FailedCount} 张。", deletedCount, failedCount);
        }

        return deletedCount;
    }

    private static long NormalizeUnixSeconds(long timestamp)
    {
        return timestamp >= 100_000_000_000L ? timestamp / 1000 : timestamp;
    }

    internal void RemoveCachedMediaImageById(string imageId)
    {
        foreach (var entry in _mediaImageCache)
        {
            if (string.Equals(entry.Value.Result.ImageId, imageId, StringComparison.Ordinal))
            {
                _mediaImageCache.TryRemove(entry);
            }
        }
    }

    internal bool IsInFlightMediaImage(string imageId)
    {
        lock (_inFlightMediaImagesLock)
        {
            return _inFlightMediaImageCounts.TryGetValue(imageId, out var count) && count > 0;
        }
    }

    private void TrackInFlightMediaImage(string imageId)
    {
        lock (_inFlightMediaImagesLock)
        {
            _inFlightMediaImageCounts[imageId] = _inFlightMediaImageCounts.TryGetValue(imageId, out var count)
                ? count + 1
                : 1;
        }
    }

    private bool ReleaseInFlightMediaImage(string imageId)
    {
        lock (_inFlightMediaImagesLock)
        {
            if (!_inFlightMediaImageCounts.TryGetValue(imageId, out var count))
            {
                return false;
            }

            if (count <= 1)
            {
                _inFlightMediaImageCounts.Remove(imageId);
                return true;
            }

            _inFlightMediaImageCounts[imageId] = count - 1;
            return false;
        }
    }

    private async Task FinalizeEphemeralMediaImagesAsync(List<string> imageIds, bool messageSent)
    {
        var readyToSchedule = new List<string>(imageIds.Count);
        foreach (var imageId in imageIds)
        {
            if (ReleaseInFlightMediaImage(imageId))
            {
                readyToSchedule.Add(imageId);
            }
        }

        if (readyToSchedule.Count == 0)
        {
            return;
        }

        var delay = messageSent
            ? TimeSpan.FromSeconds(Math.Max(0, _richOptions.MediaImageDeleteDelaySeconds))
            : TimeSpan.Zero;

        if (_mediaImageCleanupQueue != null)
        {
            foreach (var imageId in readyToSchedule)
            {
                _mediaImageCleanupQueue.ScheduleDelete(imageId, delay);
            }

            return;
        }

        if (delay == TimeSpan.Zero && messageSent)
        {
            using var cts = new CancellationTokenSource(ImmediateDeleteTimeout);
            foreach (var imageId in readyToSchedule)
            {
                try
                {
                    await DeleteMediaImageAsync(imageId, cts.Token);
                }
                catch (QApiException ex) when (ex.Code == MediaImageNotFoundCode)
                {
                    RemoveCachedMediaImageById(imageId);
                    _logger.LogDebug("QQ 素材图片 {ImageId} 已不存在 (40035008)，跳过立即销毁。", imageId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "立即销毁 QQ 素材图片 {ImageId} 失败。", imageId);
                }
            }
        }
        else
        {
            _logger.LogDebug("未注册 QMediaImageCleanupQueue，跳过 {Count} 张 QQ 素材图片的延迟销毁调度。", readyToSchedule.Count);
        }
    }

    private async Task<(string RawUploadJson, string FileInfo)> UploadLocalImageForFilesAsync(string targetUrl, IRichMessage imageMessage,
        CancellationToken cancellationToken)
    {
        var strategy = _richOptions.ImageUploadStrategy;
        if (strategy is QImageUploadStrategy.OssFirst or QImageUploadStrategy.OssOnly)
        {
            if (_objectStorageProvider != null)
            {
                try
                {
                    var ossUrl = await UploadViaOssAsync(imageMessage);
                    return await UploadByUrlAsync(targetUrl, QMediaFileType.Image, ossUrl, cancellationToken);
                }
                catch (Exception ex) when (strategy == QImageUploadStrategy.OssFirst && ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "OSS 上传图片失败，回退至 QQ 原生上传。");
                }
            }
            else if (strategy == QImageUploadStrategy.OssOnly)
            {
                throw new InvalidOperationException("当前图片上传策略配置为 OssOnly，但未注册有效 OSS 服务。");
            }
        }

        try
        {
            var encoded = await QImagePayloadHelper.EncodeImageAsync(imageMessage, allowWebpAndGif: false, cancellationToken);
            return await UploadBytesForFilesAsync(targetUrl, QMediaFileType.Image, encoded.Bytes, encoded.FileName, cancellationToken);
        }
        catch (Exception ex) when (strategy == QImageUploadStrategy.NativeFirst &&
                                   _objectStorageProvider != null &&
                                   ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "QQ 原生富媒体上传失败，回退至 OSS URL 上传。");
            var ossUrl = await UploadViaOssAsync(imageMessage);
            return await UploadByUrlAsync(targetUrl, QMediaFileType.Image, ossUrl, cancellationToken);
        }
    }

    private async Task<(string RawUploadJson, string FileInfo)> UploadByUrlAsync(string targetUrl, QMediaFileType fileType,
        string url, CancellationToken cancellationToken)
    {
        var uploadRequest = new JsonObject
        {
            ["file_type"] = (int)fileType,
            ["url"] = url
        };
        return await UploadFileAsync(targetUrl, uploadRequest, cancellationToken);
    }

    private async Task<(string RawUploadJson, string FileInfo)> UploadBytesForFilesAsync(string targetUrl, QMediaFileType fileType,
        byte[] bytes, string fileName, CancellationToken cancellationToken)
    {
        if (bytes.Length < DirectBinaryUploadLimitBytes)
        {
            var directRequest = new JsonObject
            {
                ["file_type"] = (int)fileType,
                ["file_name"] = fileName,
                ["file_data"] = Convert.ToBase64String(bytes)
            };

            try
            {
                return await UploadFileAsync(targetUrl, directRequest, cancellationToken);
            }
            catch (QApiException ex) when (ex.Code is 40093007 or 850031 ||
                                           ex.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                _logger.LogDebug("QQ 富媒体单次直传被拒绝 (Code={Code})，改用官方分片上传。", ex.Code);
            }
        }

        var (md5, sha1, md5_10m) = QImagePayloadHelper.ComputeHashes(bytes);
        var prepareRequest = new JsonObject
        {
            ["file_type"] = (int)fileType,
            ["file_size"] = bytes.Length.ToString(CultureInfo.InvariantCulture),
            ["file_name"] = fileName,
            ["md5"] = md5,
            ["sha1"] = sha1,
            ["md5_10m"] = md5_10m
        };
        var prepareResult = await PostAsync($"{targetUrl}/upload_prepare", prepareRequest, cancellationToken);
        var uploadId = QMemberRoleParser.GetOptionalString(prepareResult["upload_id"]);
        var blockSize = ParseBlockSize(prepareResult["block_size"]);
        if (string.IsNullOrWhiteSpace(uploadId) || blockSize <= 0 || prepareResult["parts"] is not JsonArray parts)
        {
            throw new QApiException("QQ 分片预上传响应缺少有效的 upload_id、block_size 或 parts", null);
        }

        var expectedParts = (bytes.LongLength + blockSize - 1) / blockSize;
        // 官方文档示例从 0 编号，官方 Node SDK 也处理从 1 编号的服务端响应。
        var firstIndex = parts.Any(part => part?["index"]?.GetValue<int>() == 0) ? 0 : 1;
        var seenParts = new HashSet<int>();
        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = part?["index"]?.GetValue<int>() ?? -1;
            var presignedUrl = QMemberRoleParser.GetOptionalString(part?["presigned_url"]);
            var position = index - firstIndex;
            if (position < 0 || position >= expectedParts || !seenParts.Add(index) || string.IsNullOrWhiteSpace(presignedUrl))
            {
                throw new QApiException("QQ 分片预上传响应包含无效的 index 或 presigned_url", null);
            }

            var offset = position * blockSize;
            var size = Math.Min(blockSize, bytes.Length - offset);
            var slice = bytes.AsMemory(offset, size);
            var (putStatus, _, _) = await _transport.PutBinaryAsync(
                presignedUrl, slice, "application/octet-stream", cancellationToken);
            if ((int)putStatus is < 200 or >= 300)
            {
                throw new QApiException($"HTTP {(int)putStatus}", $"QQ 富媒体分片 {index} 上传失败", putStatus);
            }

            var finishRequest = new JsonObject
            {
                ["upload_id"] = uploadId,
                ["part_index"] = index,
                ["block_size"] = size.ToString(CultureInfo.InvariantCulture),
                ["md5"] = QImagePayloadHelper.ComputeMd5Hex(slice.Span)
            };
            await PostAsync($"{targetUrl}/upload_part_finish", finishRequest, cancellationToken);
        }

        if (seenParts.Count != expectedParts)
        {
            throw new QApiException("QQ 分片预上传响应未覆盖完整文件", null);
        }

        return await UploadFileAsync(targetUrl, new JsonObject
        {
            ["file_type"] = (int)fileType,
            ["file_name"] = fileName,
            ["upload_id"] = uploadId
        }, cancellationToken);
    }

    private async Task<(string RawUploadJson, string FileInfo)> UploadFileAsync(string targetUrl, JsonObject request,
        CancellationToken cancellationToken)
    {
        request["srv_send_msg"] = false;
        var result = await PostAsync($"{targetUrl}/files", request, cancellationToken);
        var fileInfo = QMemberRoleParser.GetOptionalString(result["file_info"]);
        if (string.IsNullOrWhiteSpace(fileInfo))
        {
            throw new QApiException("QQ 富媒体上传响应缺少 file_info", null);
        }

        return (result.ToJsonString(), fileInfo);
    }

    private static int ParseBlockSize(JsonNode? value)
    {
        return int.TryParse(value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
            ? size
            : 0;
    }

    private async Task<QMediaImageUploadResult> UploadMediaImageCoreAsync(byte[] imageBytes, string fileName, string contentType,
        bool useCache, CancellationToken cancellationToken)
    {
        var (md5, sha1, _) = QImagePayloadHelper.ComputeHashes(imageBytes);
        if (useCache &&
            _mediaImageCache.TryGetValue(sha1, out var cached) &&
            DateTimeOffset.UtcNow < cached.ExpiresAt)
        {
            return cached.Result;
        }

        try
        {
            return await UploadMediaImageOnceAsync(imageBytes, fileName, contentType, md5, sha1, useCache, cancellationToken);
        }
        catch (QApiException ex) when (ex.Code == MediaImageQuotaExceededCode && _richOptions.AutoCleanupMediaImages)
        {
            _logger.LogWarning("QQ 素材库已达 100 张上限 (40035007)，正在清理最早素材后重试...");
            await CleanupOldestMediaImagesAsync(5, cancellationToken);
            return await UploadMediaImageOnceAsync(imageBytes, fileName, contentType, md5, sha1, useCache, cancellationToken);
        }
    }

    private async Task<QMediaImageUploadResult> UploadMediaImageOnceAsync(byte[] imageBytes, string fileName, string contentType,
        string md5, string sha1, bool useCache, CancellationToken cancellationToken)
    {
        var prepareUrl = $"https://{_transport.Host}/v2/media-images/prepare";
        var preparePayload = new JsonObject
        {
            ["file_name"] = fileName,
            ["file_size"] = imageBytes.LongLength,
            ["content_type"] = contentType,
            ["md5"] = md5,
            ["sha1"] = sha1
        };

        var prepareResult = await PostAsync(prepareUrl, preparePayload, cancellationToken);
        var uploadId = QMemberRoleParser.GetOptionalString(prepareResult["upload_id"]);
        var presignedUrl = QMemberRoleParser.GetOptionalString(prepareResult["presigned_url"]);
        if (string.IsNullOrWhiteSpace(uploadId) || string.IsNullOrWhiteSpace(presignedUrl))
        {
            throw new QApiException("QQ 素材预上传响应缺少 upload_id 或 presigned_url", null);
        }

        var (putStatus, etag, _) = await _transport.PutBinaryAsync(presignedUrl, imageBytes, contentType, cancellationToken);
        if ((int)putStatus is < 200 or >= 300)
        {
            throw new QApiException($"HTTP {(int)putStatus}", "QQ 素材直传失败", putStatus);
        }

        var cleanEtag = etag?.Trim('"');
        var completeMd5 = !string.IsNullOrWhiteSpace(cleanEtag) ? cleanEtag : md5;
        var completeUrl = $"https://{_transport.Host}/v2/media-images/complete";
        var completeResult = await PostAsync(completeUrl, new JsonObject
        {
            ["upload_id"] = uploadId,
            ["md5"] = completeMd5
        }, cancellationToken);

        var uploaded = new QMediaImageUploadResult
        {
            ImageId = QMemberRoleParser.GetOptionalString(completeResult["image_id"]) ?? string.Empty,
            Url = QMemberRoleParser.GetOptionalString(completeResult["url"]) ?? string.Empty,
            Ttl = completeResult["ttl"] is JsonValue ttlVal && ttlVal.TryGetValue<uint>(out var ttl) ? ttl : 0,
            PreviewUrl = QMemberRoleParser.GetOptionalString(completeResult["preview_url"])
        };

        if (string.IsNullOrWhiteSpace(uploaded.Url))
        {
            throw new QApiException("QQ 素材完成响应缺少 url", null);
        }

        if (useCache && uploaded.Ttl > 0)
        {
            var expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(uploaded.Ttl, 12 * 60 * 60));
            _mediaImageCache[sha1] = new CachedMediaImage(uploaded, expiresAt);
        }

        return uploaded;
    }

    private async Task<List<QMediaImageItem>> ListAllMediaImagesAsync(CancellationToken cancellationToken)
    {
        var imagesById = new Dictionary<string, QMediaImageItem>(StringComparer.Ordinal);
        string? cursor = null;
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await GetMediaImagesAsync(cursor, cancellationToken);
            foreach (var img in page.Images)
            {
                if (!string.IsNullOrWhiteSpace(img.ImageId))
                {
                    imagesById[img.ImageId] = img;
                }
            }

            if (string.IsNullOrEmpty(page.NextCursor) || !seenCursors.Add(page.NextCursor))
            {
                break;
            }

            cursor = page.NextCursor;
        }

        return imagesById.Values.ToList();
    }

    private async Task CleanupOldestMediaImagesAsync(int deleteCount, CancellationToken cancellationToken)
    {
        var allImages = await ListAllMediaImagesAsync(cancellationToken);
        var toDelete = allImages
            .Where(img => !IsInFlightMediaImage(img.ImageId))
            .OrderBy(img => img.CreatedAt)
            .Take(deleteCount);

        foreach (var item in toDelete)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await DeleteMediaImageAsync(item.ImageId, cancellationToken);
            }
            catch (QApiException ex) when (ex.Code == MediaImageNotFoundCode)
            {
                RemoveCachedMediaImageById(item.ImageId);
                _mediaImageCleanupQueue?.TryCancel(item.ImageId);
                _logger.LogDebug("清理最早 QQ 素材图片 {ImageId} 时返回 40035008（已不存在），跳过。", item.ImageId);
            }
        }
    }

    private static long ParseOptionalInt64(JsonNode? node)
    {
        if (node is not JsonValue value) return 0;
        if (value.TryGetValue<long>(out var number)) return number;
        var text = value.ToString();
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return dto.ToUnixTimeSeconds();
        return 0;
    }

    private static int? ParseOptionalInt32(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var number)) return number;
        return int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private Task<string> UploadViaOssAsync(IRichMessage imageMessage)
    {
        if (_objectStorageProvider == null)
        {
            throw new InvalidOperationException("未配置 OSS 存储服务。");
        }

        return imageMessage switch
        {
            MemoryImage memoryImage => _objectStorageProvider.UploadImage(memoryImage.ImageSource, memoryImage.ImageEncodingOptions),
            FileImage fileImage => _objectStorageProvider.UploadImage(fileImage.Path),
            _ => throw new ArgumentOutOfRangeException(nameof(imageMessage), imageMessage.GetType(), null)
        };
    }

    private sealed record CachedMediaImage(QMediaImageUploadResult Result, DateTimeOffset ExpiresAt);
}
