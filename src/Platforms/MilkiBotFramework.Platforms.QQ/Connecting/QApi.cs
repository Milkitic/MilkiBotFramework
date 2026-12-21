using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MilkiBotFramework.Connecting;
using MilkiBotFramework.Messaging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;
using MilkiBotFramework.Platforms.QQ.Messaging;
using MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.ObjectStore;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

public partial class QApi : IPlatformMessageApi, IQGroupMemberApi
{
    private readonly IQApiTransport _transport;
    private readonly IObjectStorageProvider? _objectStorageProvider;
    private readonly QRichMessageOptions _richOptions;
    private readonly QMediaImageCleanupQueue? _mediaImageCleanupQueue;
    private readonly ILogger<QApi> _logger;
    private readonly ConditionalWeakTable<MessageContext, ReplySequence> _replySequences = new();

    public QApi(LightHttpClient lightHttpClient, IObjectStorageProvider objectStorageProvider, QApiConnector connector)
        : this(lightHttpClient, connector, botOptions: null, objectStorageProvider: objectStorageProvider)
    {
    }

    [ActivatorUtilitiesConstructor]
    public QApi(
        LightHttpClient lightHttpClient,
        QApiConnector connector,
        QQBotOptions? botOptions,
        IObjectStorageProvider? objectStorageProvider = null,
        ILogger<QApi>? logger = null,
        QMediaImageCleanupQueue? mediaImageCleanupQueue = null)
        : this(
            new DefaultQApiTransport(lightHttpClient, connector),
            connector,
            botOptions,
            objectStorageProvider,
            logger,
            mediaImageCleanupQueue)
    {
    }

    internal QApi(
        IQApiTransport transport,
        QApiConnector? connector,
        QQBotOptions? botOptions = null,
        IObjectStorageProvider? objectStorageProvider = null,
        ILogger<QApi>? logger = null,
        QMediaImageCleanupQueue? mediaImageCleanupQueue = null)
    {
        _transport = transport;
        Connector = connector!;
        _objectStorageProvider = objectStorageProvider;
        _richOptions = botOptions?.RichMessageOptions ?? new QRichMessageOptions();
        _mediaImageCleanupQueue = mediaImageCleanupQueue;
        _logger = logger ?? NullLogger<QApi>.Instance;
    }

    public string PlatformId => PlatformIds.Qq;

    public QApiConnector Connector { get; }

    public bool Supports(MessageContext messageContext)
    {
        return messageContext is QMessageContext;
    }

    public Task<string> SendPrivateMessageAsync(string userId, string message, IRichMessage? richMessage, MessageContext messageContext)
    {
        var isReply = messageContext.MessageIdentity switch
        {
            { MessageType: MessageType.Private } identity => identity.Id == userId,
            { MessageType: MessageType.Channel } => messageContext.MessageUserIdentity?.UserId == userId,
            _ => false
        };
        return SendMessageCoreAsync("users", userId, message, richMessage, isReply ? messageContext : null);
    }

    public Task<string> SendChannelMessageAsync(string channelId, string message, IRichMessage? richMessage, MessageContext messageContext, string? subChannelId)
    {
        var isReply = messageContext.MessageIdentity is { MessageType: MessageType.Channel } identity && identity.Id == channelId;
        return SendMessageCoreAsync("groups", channelId, message, richMessage, isReply ? messageContext : null);
    }

    /// <summary>
    /// 向已授权接收主动消息的 QQ 群发送文本（通过统一频道接口调用）。
    /// </summary>
    public Task<string> SendChannelMessageAsync(string channelId, string content, CancellationToken cancellationToken = default)
    {
        return SendGroupMessageAsync(channelId, content, cancellationToken);
    }

    /// <summary>
    /// 向已授权接收主动消息的 QQ 群发送富文本消息（通过统一频道接口调用）。
    /// </summary>
    public Task<string> SendChannelMessageAsync(string channelId, IRichMessage message, CancellationToken cancellationToken = default)
    {
        return SendGroupMessageAsync(channelId, message, cancellationToken);
    }

    /// <summary>
    /// 向已授权接收主动消息的 QQ 群发送文本。使用该机器人的群 OpenID。
    /// </summary>
    public Task<string> SendGroupMessageAsync(string groupOpenId, string content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        return SendMessageCoreAsync("groups", groupOpenId, content, null, null, cancellationToken);
    }

    /// <summary>
    /// 向已授权接收主动消息的 QQ 群发送富文本消息（支持 Markdown、图文卡片、内嵌键盘、图片与富媒体）。
    /// </summary>
    public Task<string> SendGroupMessageAsync(string groupOpenId, IRichMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return SendMessageCoreAsync("groups", groupOpenId, null, message, null, cancellationToken);
    }

    /// <summary>
    /// 向已授权接收主动消息的 QQ 用户发送私聊文本消息。
    /// </summary>
    public Task<string> SendPrivateMessageAsync(string userOpenId, string content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        return SendMessageCoreAsync("users", userOpenId, content, null, null, cancellationToken);
    }

    /// <summary>
    /// 向已授权接收主动消息的 QQ 用户发送私聊富文本消息。
    /// </summary>
    public Task<string> SendPrivateMessageAsync(string userOpenId, IRichMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return SendMessageCoreAsync("users", userOpenId, null, message, null, cancellationToken);
    }

    /// <summary>
    /// 流式发送单聊消息分片（<c>POST /v2/users/{user_openid}/stream_messages</c>）。
    /// </summary>
    public async Task<QStreamMessageResult> SendStreamMessageAsync(string userOpenId, QStreamMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userOpenId);
        ArgumentNullException.ThrowIfNull(request);

        var url = $"https://{_transport.Host}/v2/users/{Uri.EscapeDataString(userOpenId)}/stream_messages";
        var payload = new JsonObject
        {
            ["input_mode"] = request.InputMode,
            ["input_state"] = request.InputState,
            ["index"] = request.Index,
            ["content_type"] = request.ContentType,
            ["content_raw"] = request.ContentRaw,
            ["msg_seq"] = request.MsgSeq
        };

        if (!string.IsNullOrWhiteSpace(request.MsgId))
        {
            payload["msg_id"] = request.MsgId;
        }
        else if (!string.IsNullOrWhiteSpace(request.EventId))
        {
            payload["event_id"] = request.EventId;
        }

        if (!string.IsNullOrWhiteSpace(request.StreamMsgId))
        {
            payload["stream_msg_id"] = request.StreamMsgId;
        }

        if (request.IsWakeup.HasValue)
        {
            payload["is_wakeup"] = request.IsWakeup.Value;
        }

        var result = await PostAsync(url, payload, cancellationToken);
        return new QStreamMessageResult
        {
            Id = QMemberRoleParser.GetOptionalString(result["id"]) ?? string.Empty,
            Timestamp = QMemberRoleParser.GetOptionalString(result["timestamp"]),
            RefIdx = QMemberRoleParser.GetOptionalString(result["ext_info"]?["ref_idx"]),
            RemainMsgLen = result["remain_msg_len"] is JsonValue lenVal && lenVal.TryGetValue<int>(out var len) ? len : null
        };
    }

    /// <summary>
    /// 回应互动事件（<c>PUT /interactions/{interaction_id}</c>）。仅 <c>type=11/12</c> 需要调用。
    /// </summary>
    public async Task RespondInteractionAsync(string interactionId, QInteractionResultCode code = QInteractionResultCode.Success,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(interactionId);

        var url = $"https://{_transport.Host}/interactions/{Uri.EscapeDataString(interactionId)}";
        var payload = new JsonObject { ["code"] = (int)code };
        await PutJsonAsync(url, payload, cancellationToken);
    }

    /// <summary>
    /// 撤回 QQ 群聊机器人消息（<c>DELETE /v2/groups/{group_openid}/messages/{message_id}</c>）。
    /// </summary>
    public async Task RecallGroupMessageAsync(string groupOpenId, string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupOpenId);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);

        var url = $"https://{_transport.Host}/v2/groups/{Uri.EscapeDataString(groupOpenId)}/messages/{Uri.EscapeDataString(messageId)}";
        await DeleteAsync(url, cancellationToken);
    }

    /// <summary>
    /// 撤回 QQ 单聊机器人消息（<c>DELETE /v2/users/{user_openid}/messages/{message_id}</c>）。
    /// </summary>
    public async Task RecallPrivateMessageAsync(string userOpenId, string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userOpenId);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);

        var url = $"https://{_transport.Host}/v2/users/{Uri.EscapeDataString(userOpenId)}/messages/{Uri.EscapeDataString(messageId)}";
        await DeleteAsync(url, cancellationToken);
    }

    /// <summary>通过群基本信息接口获取群名，需要开放平台白名单权限。</summary>
    public async Task<string?> GetGroupNameAsync(string groupOpenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupOpenId);
        var url = $"https://{_transport.Host}/v2/groups/{Uri.EscapeDataString(groupOpenId)}/info";
        var result = await GetAsync(url, null, cancellationToken);
        return result["group_name"]?.GetValue<string>();
    }

    /// <summary>
    /// 获取指定 QQ 群成员的信息（包括 <c>member_role</c>）。该接口通常需要开放平台白名单权限。
    /// </summary>
    public async Task<QGroupMember> GetGroupMemberAsync(string groupOpenId, string memberOpenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupOpenId);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberOpenId);

        var url = $"https://{_transport.Host}/v2/groups/{Uri.EscapeDataString(groupOpenId)}/members/{Uri.EscapeDataString(memberOpenId)}";
        var result = await GetAsync(url, null, cancellationToken);
        var member = QMemberRoleParser.ParseGroupMember(result);
        if (member == null)
        {
            throw new QApiException("QQ 群成员响应格式无效", null);
        }

        if (string.IsNullOrWhiteSpace(member.MemberOpenId))
        {
            return new QGroupMember
            {
                MemberOpenId = memberOpenId,
                Username = member.Username,
                MemberNickname = member.MemberNickname,
                MemberRoleRaw = member.MemberRoleRaw,
                Role = member.Role,
                IsBot = member.IsBot,
                JoinedAt = member.JoinedAt,
                UnionOpenId = member.UnionOpenId
            };
        }

        return member;
    }

    /// <summary>
    /// 分页获取指定 QQ 群的成员列表（每页最多 30 条）。该接口通常需要开放平台白名单权限。
    /// </summary>
    public async Task<QGroupMembersPage> GetGroupMembersPageAsync(string groupOpenId, string? cursor = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupOpenId);

        var url = $"https://{_transport.Host}/v2/groups/{Uri.EscapeDataString(groupOpenId)}/members";
        var queries = string.IsNullOrEmpty(cursor)
            ? null
            : new Dictionary<string, string> { ["cursor"] = cursor };
        var result = await GetAsync(url, queries, cancellationToken);

        var members = new List<QGroupMember>();
        if (result["members"] is JsonArray membersArray)
        {
            foreach (var item in membersArray)
            {
                var parsed = QMemberRoleParser.ParseGroupMember(item);
                if (parsed != null && !string.IsNullOrWhiteSpace(parsed.MemberOpenId))
                {
                    members.Add(parsed);
                }
            }
        }

        var nextCursor = QMemberRoleParser.GetOptionalString(result["next_cursor"]);
        return new QGroupMembersPage
        {
            Members = members,
            NextCursor = string.IsNullOrEmpty(nextCursor) ? null : nextCursor
        };
    }

    /// <summary>
    /// 拉取指定 QQ 群的全部成员列表（自动分页）。该接口通常需要开放平台白名单权限。
    /// </summary>
    public async Task<IReadOnlyList<QGroupMember>> GetGroupMembersAsync(string groupOpenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupOpenId);

        var membersById = new Dictionary<string, QGroupMember>(StringComparer.Ordinal);
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await GetGroupMembersPageAsync(groupOpenId, cursor, cancellationToken);
            foreach (var member in page.Members)
            {
                membersById[member.MemberOpenId] = member;
            }

            if (string.IsNullOrEmpty(page.NextCursor) || !seenCursors.Add(page.NextCursor))
            {
                break;
            }

            cursor = page.NextCursor;
        }

        return membersById.Values.ToList();
    }

    private async Task<string> SendMessageCoreAsync(string entityType, string entityId, string? message,
        IRichMessage? richMessage, MessageContext? replyContext, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        cancellationToken.ThrowIfCancellationRequested();

        var messageId = replyContext?.MessageId;
        if (replyContext != null && string.IsNullOrWhiteSpace(messageId))
        {
            throw new ArgumentException("QQ 被动回复需要入站消息 ID。", nameof(replyContext));
        }

        var targetUrl = $"https://{_transport.Host}/v2/{entityType}/{Uri.EscapeDataString(entityId)}";
        var messageUrl = $"{targetUrl}/messages";

        if (richMessage == null)
        {
            if (string.IsNullOrWhiteSpace(message)) return "";

            var request = new JsonObject { ["msg_type"] = 0, ["content"] = message };
            AddReplyFields(request, replyContext, messageId);
            return (await PostAsync(messageUrl, request, cancellationToken)).ToJsonString();
        }

        var parts = QMessagePayloadBuilder.FlattenParts(richMessage);
        if (parts.Count == 0)
        {
            return "";
        }

        var keyboard = parts.OfType<MessageKeyboard>().LastOrDefault();
        var keyboardJson = QMessagePayloadBuilder.BuildKeyboardJson(keyboard);
        var referenceId = ResolveReferenceMessageId(parts);

        // 1. 图文卡片消息 (msg_type = 8)
        var card = parts.OfType<RichCard>().FirstOrDefault();
        if (card != null)
        {
            var cardRequest = new JsonObject
            {
                ["msg_type"] = 8,
                ["card"] = QMessagePayloadBuilder.BuildCardJson(card)
            };
            AttachAuxFields(cardRequest, keyboardJson, referenceId, replyContext, messageId);
            return (await PostAsync(messageUrl, cardRequest, cancellationToken)).ToJsonString();
        }

        var isExplicitMarkdown = parts.Any(p => p is Markdown or QCommandInput or QCommandEnter);
        var shouldUseMarkdown = isExplicitMarkdown ||
                                (_richOptions.AutoMarkdownMixedMessage && parts.Any(IsImage) &&
                                 await HasNonEmptyTextOrAtAsync(parts, entityType));

        // 2. Markdown 消息 (msg_type = 2)：显式 Markdown 或图文混排自动升级
        if (shouldUseMarkdown)
        {
            var nonImageMediaParts = parts.Where(IsNonImageMedia).ToList();
            var markdownResult = string.Empty;
            var ephemeralMediaImageIds = _richOptions.MediaImageDeleteDelaySeconds >= 0 ? new List<string>() : null;
            var markdownSent = false;
            try
            {
                try
                {
                    var (markdownContent, forceVerifyImages) = await QMessagePayloadBuilder.BuildMarkdownContentAsync(
                        parts.Where(p => !IsNonImageMedia(p)).ToList(),
                        entityType,
                        isExplicitMarkdown,
                        _richOptions.ForceVerifyMarkdownImageResource,
                        (imagePart, ct) => ResolveMarkdownImageUrlAsync(imagePart, ephemeralMediaImageIds, ct),
                        cancellationToken);

                    if (!string.IsNullOrWhiteSpace(markdownContent))
                    {
                        var markdownObj = new JsonObject { ["content"] = markdownContent };
                        if (forceVerifyImages)
                        {
                            markdownObj["force_verify_image_resource"] = true;
                        }

                        var mdRequest = new JsonObject
                        {
                            ["msg_type"] = 2,
                            ["markdown"] = markdownObj
                        };
                        AttachAuxFields(mdRequest, nonImageMediaParts.Count == 0 ? keyboardJson : null, referenceId, replyContext, messageId);
                        var mdResult = await PostAsync(messageUrl, mdRequest, cancellationToken);
                        markdownSent = true;
                        markdownResult = mdResult.ToJsonString() + Environment.NewLine;
                    }
                }
                finally
                {
                    if (ephemeralMediaImageIds is { Count: > 0 })
                    {
                        await FinalizeEphemeralMediaImagesAsync(ephemeralMediaImageIds, markdownSent);
                    }
                }
            }
            catch (QApiException ex) when (!isExplicitMarkdown &&
                                           _richOptions.FallbackToMediaWhenMarkdownRejected &&
                                           IsMarkdownFallbackError(ex))
            {
                _logger.LogWarning(ex, "Markdown 图文混排发送被 QQ 接口拒绝 (Code={Code})，将回退为原生富媒体发送。", ex.Code);
                return await SendMediaAndTextAsync(targetUrl, messageUrl, parts, keyboardJson, referenceId,
                    replyContext, messageId, cancellationToken);
            }

            if (nonImageMediaParts.Count > 0)
            {
                markdownResult += await SendMediaPartsAsync(targetUrl, messageUrl, nonImageMediaParts,
                    keyboardJson, referenceId, replyContext, messageId, cancellationToken);
            }

            return markdownResult;
        }

        // 3. 富媒体与纯文本发送 (msg_type = 7 / msg_type = 0)
        return await SendMediaAndTextAsync(targetUrl, messageUrl, parts, keyboardJson, referenceId,
            replyContext, messageId, cancellationToken);
    }

    private async Task<string> SendMediaAndTextAsync(
        string targetUrl,
        string messageUrl,
        IReadOnlyList<IRichMessage> parts,
        JsonObject? keyboardJson,
        string? referenceId,
        MessageContext? replyContext,
        string? messageId,
        CancellationToken cancellationToken)
    {
        var mediaParts = parts.Where(p => IsImage(p) || IsNonImageMedia(p)).ToList();
        if (keyboardJson == null && mediaParts.Count > 0 && mediaParts.All(IsImage))
        {
            var caption = await BuildImageCaptionAsync(parts, mediaParts.Count);
            return await SendMediaPartsAsync(targetUrl, messageUrl, mediaParts, null, referenceId,
                replyContext, messageId, cancellationToken, caption);
        }

        var textParts = parts.Where(p => !IsImage(p) && !IsNonImageMedia(p)).ToList();
        var plainText = await QMessagePayloadBuilder.BuildPlainTextAsync(textParts);
        var hasText = !string.IsNullOrWhiteSpace(plainText);

        if (mediaParts.Count == 0)
        {
            if (!hasText && keyboardJson == null)
            {
                return "";
            }

            var textRequest = new JsonObject
            {
                ["msg_type"] = 0,
                ["content"] = hasText ? plainText : " "
            };
            AttachAuxFields(textRequest, keyboardJson, referenceId, replyContext, messageId);
            return (await PostAsync(messageUrl, textRequest, cancellationToken)).ToJsonString();
        }

        var sb = new StringBuilder();
        var mediaOutput = await SendMediaPartsAsync(targetUrl, messageUrl, mediaParts,
            hasText ? null : keyboardJson, referenceId, replyContext, messageId, cancellationToken);
        sb.Append(mediaOutput);

        if (hasText)
        {
            var textRequest = new JsonObject
            {
                ["msg_type"] = 0,
                ["content"] = plainText
            };
            AttachAuxFields(textRequest, keyboardJson, referenceId, replyContext, messageId);
            var textResult = await PostAsync(messageUrl, textRequest, cancellationToken);
            sb.AppendLine(textResult.ToJsonString());
        }

        return sb.ToString();
    }

    private static async Task<string?> BuildImageCaptionAsync(IReadOnlyList<IRichMessage> parts, int imageCount)
    {
        var captionParts = parts.Where(part => part is not (Reply or MessageKeyboard or At)).ToList();
        if (captionParts.Count == imageCount) return null;

        var firstImage = captionParts.FindIndex(IsImage);
        var lastImage = captionParts.FindLastIndex(IsImage);
        if (lastImage - firstImage + 1 == imageCount)
        {
            if (firstImage == 0)
            {
                return "(见上图)" + await QMessagePayloadBuilder.BuildPlainTextAsync(captionParts[(lastImage + 1)..]);
            }

            if (lastImage == captionParts.Count - 1)
            {
                return await QMessagePayloadBuilder.BuildPlainTextAsync(captionParts[..firstImage]) + "(见上图)";
            }
        }

        var imageIndex = 0;
        var withPlaceholders = captionParts.Select(part => IsImage(part) ? new ImagePlaceholder(++imageIndex) : part).ToList();
        return await QMessagePayloadBuilder.BuildPlainTextAsync(withPlaceholders);
    }

    private async Task<string> SendMediaPartsAsync(
        string targetUrl,
        string messageUrl,
        IReadOnlyList<IRichMessage> mediaParts,
        JsonObject? trailingKeyboardJson,
        string? referenceId,
        MessageContext? replyContext,
        string? messageId,
        CancellationToken cancellationToken,
        string? trailingContent = null)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < mediaParts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mediaPart = mediaParts[i];
            var (uploadResultJson, fileInfo) = await UploadMediaPartAsync(targetUrl, mediaPart, cancellationToken);

            var request = new JsonObject
            {
                ["msg_type"] = 7,
                ["media"] = new JsonObject { ["file_info"] = fileInfo }
            };

            var isLast = i == mediaParts.Count - 1;
            if (isLast && trailingContent != null)
            {
                request["content"] = trailingContent;
            }

            var keyboardForThis = isLast ? trailingKeyboardJson : null;
            AttachAuxFields(request, keyboardForThis, i == 0 ? referenceId : null, replyContext, messageId);

            var sendResult = await PostAsync(messageUrl, request, cancellationToken);
            sb.AppendLine(uploadResultJson);
            sb.AppendLine(sendResult.ToJsonString());
        }

        return sb.ToString();
    }

    private async Task<(string RawUploadJson, string FileInfo)> UploadMediaPartAsync(string targetUrl, IRichMessage mediaPart,
        CancellationToken cancellationToken)
    {
        if (mediaPart is LinkImage linkImage)
        {
            return await UploadByUrlAsync(targetUrl, QMediaFileType.Image, linkImage.Uri, cancellationToken);
        }

        if (mediaPart is Voice { Uri: not null } voiceWithUri && !string.IsNullOrWhiteSpace(voiceWithUri.Uri))
        {
            return await UploadByUrlAsync(targetUrl, QMediaFileType.Voice, voiceWithUri.Uri, cancellationToken);
        }

        if (mediaPart is MediaFile { Uri: not null } fileWithUri && !string.IsNullOrWhiteSpace(fileWithUri.Uri))
        {
            return await UploadByUrlAsync(targetUrl, QMediaPayloadHelper.MapMediaType(fileWithUri.MediaType), fileWithUri.Uri, cancellationToken);
        }

        if (mediaPart is MemoryImage or FileImage)
        {
            return await UploadLocalImageForFilesAsync(targetUrl, mediaPart, cancellationToken);
        }

        var (bytes, fileName, mediaType) = await QMediaPayloadHelper.EncodeMediaAsync(mediaPart, cancellationToken);
        return await UploadBytesForFilesAsync(targetUrl, mediaType, bytes, fileName, cancellationToken);
    }

    private async Task<string> ResolveMarkdownImageUrlAsync(
        IRichMessage imageMessage,
        List<string>? ephemeralMediaImageIds,
        CancellationToken cancellationToken)
    {
        if (imageMessage is LinkImage linkImage)
        {
            return linkImage.Uri;
        }

        var strategy = _richOptions.ImageUploadStrategy;
        if (strategy is QImageUploadStrategy.OssFirst or QImageUploadStrategy.OssOnly)
        {
            if (_objectStorageProvider != null)
            {
                try
                {
                    return await UploadViaOssAsync(imageMessage);
                }
                catch (Exception ex) when (strategy == QImageUploadStrategy.OssFirst && ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "OSS 上传 Markdown 图片失败，回退至 QQ 素材管理接口。");
                }
            }
            else if (strategy == QImageUploadStrategy.OssOnly)
            {
                throw new InvalidOperationException("当前图片上传策略配置为 OssOnly，但未注册有效 OSS 服务。");
            }
        }

        var encoded = await QImagePayloadHelper.EncodeImageAsync(imageMessage, allowWebpAndGif: true, cancellationToken);
        if (encoded.Bytes.Length > QImagePayloadHelper.MarkdownMediaImageLimitBytes)
        {
            if (strategy == QImageUploadStrategy.NativeFirst && _objectStorageProvider != null)
            {
                return await UploadViaOssAsync(imageMessage);
            }

            throw new QApiException("40035002", $"Markdown 素材图片大小 ({encoded.Bytes.Length} bytes) 超过 10MB 限制。");
        }

        try
        {
            var result = await UploadMediaImageCoreAsync(
                encoded.Bytes,
                encoded.FileName,
                encoded.ContentType,
                useCache: ephemeralMediaImageIds == null,
                cancellationToken);
            if (ephemeralMediaImageIds != null && !string.IsNullOrWhiteSpace(result.ImageId))
            {
                TrackInFlightMediaImage(result.ImageId);
                ephemeralMediaImageIds.Add(result.ImageId);
            }

            return result.Url;
        }
        catch (Exception ex) when (strategy == QImageUploadStrategy.NativeFirst &&
                                   _objectStorageProvider != null &&
                                   ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "QQ 素材管理上传图片失败，回退至 OSS URL。");
            return await UploadViaOssAsync(imageMessage);
        }
    }

    private void AttachAuxFields(JsonObject request, JsonObject? keyboardJson, string? referenceId,
        MessageContext? replyContext, string? messageId)
    {
        if (keyboardJson != null)
        {
            request["keyboard"] = keyboardJson.DeepClone();
        }

        if (!string.IsNullOrWhiteSpace(referenceId))
        {
            request["message_reference"] = new JsonObject
            {
                ["message_id"] = referenceId
            };
        }

        AddReplyFields(request, replyContext, messageId);
    }

    private void AddReplyFields(JsonObject request, MessageContext? replyContext, string? messageId)
    {
        if (replyContext == null) return;

        var sequence = _replySequences.GetValue(replyContext, static _ => new ReplySequence());
        var seq = Interlocked.Increment(ref sequence.Value);

        if (replyContext is QMessageContext
            {
                EventType: "INTERACTION_CREATE" or "GROUP_ADD_ROBOT" or "GROUP_MSG_RECEIVE" or "C2C_MSG_RECEIVE" or "FRIEND_ADD"
            })
        {
            request["event_id"] = messageId;
        }
        else
        {
            request["msg_id"] = messageId;
            request["msg_seq"] = seq;
        }
    }

    private static string? ResolveReferenceMessageId(IReadOnlyList<IRichMessage> parts)
    {
        var refReply = parts.OfType<Reply>().FirstOrDefault(r =>
            r.IsReference ||
            r.MessageId.StartsWith("REFIDX_", StringComparison.Ordinal));
        return refReply?.MessageId;
    }

    private static async Task<bool> HasNonEmptyTextOrAtAsync(IReadOnlyList<IRichMessage> parts, string entityType)
    {
        foreach (var part in parts)
        {
            switch (part)
            {
                case Reply or MessageKeyboard or RichCard:
                    continue;
                case MemoryImage or FileImage or LinkImage or Voice or MediaFile:
                    continue;
                case AtEveryone:
                    return true;
                case At:
                    if (entityType == "groups") return true;
                    continue;
                case Text text:
                    if (!string.IsNullOrWhiteSpace(text.Content)) return true;
                    continue;
                case UriText uriText:
                    if (!string.IsNullOrWhiteSpace(uriText.Content)) return true;
                    continue;
                default:
                    var encoded = await part.EncodeAsync();
                    if (!string.IsNullOrWhiteSpace(encoded)) return true;
                    continue;
            }
        }

        return false;
    }

    private static bool IsImage(IRichMessage message)
    {
        return message is MemoryImage or FileImage or LinkImage;
    }

    private static bool IsNonImageMedia(IRichMessage message)
    {
        return message is Voice or MediaFile;
    }

    private static bool IsMarkdownFallbackError(QApiException ex)
    {
        return ex.Code is 50056 or 304036 or 40034127 or 40034124 or 304010 or 304017 or 40035002 or MediaImageQuotaExceededCode;
    }

    internal async Task<Uri> GetGatewayAsync(CancellationToken cancellationToken)
    {
        var response = await GetAsync($"https://{_transport.Host}/gateway", null, cancellationToken);
        if (!Uri.TryCreate(response["url"]?.GetValue<string>(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme != Uri.UriSchemeWss)
        {
            throw new InvalidDataException("QQ 返回的网关地址不是有效的 WSS 地址。");
        }

        return endpoint;
    }

    private async Task<JsonObject> GetAsync(string url, IReadOnlyDictionary<string, string>? queries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var headers = await BuildAuthHeadersAsync(cancellationToken);
        var (statusCode, body) = await _transport.GetAsync(url, queries, headers, cancellationToken);
        return ParseResponse(statusCode, body);
    }

    private async Task<JsonObject> PostAsync(string url, object request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var headers = await BuildAuthHeadersAsync(cancellationToken);
        var (statusCode, body) = await _transport.PostAsync(url, request, headers, cancellationToken);
        return ParseResponse(statusCode, body);
    }

    private async Task<JsonObject> PutJsonAsync(string url, object request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var headers = await BuildAuthHeadersAsync(cancellationToken);
        var (statusCode, body) = await _transport.PutAsync(url, request, headers, cancellationToken);
        return ParseResponse(statusCode, body);
    }

    private async Task<JsonObject> DeleteAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var headers = await BuildAuthHeadersAsync(cancellationToken);
        var (statusCode, body) = await _transport.DeleteAsync(url, headers, cancellationToken);
        return ParseResponse(statusCode, body);
    }

    private async Task<Dictionary<string, string>> BuildAuthHeadersAsync(CancellationToken cancellationToken)
    {
        return new Dictionary<string, string>
        {
            ["Authorization"] = await _transport.GetAuthorizationAsync(cancellationToken)
        };
    }

    private static JsonObject ParseResponse(HttpStatusCode statusCode, string body)
    {
        var success = (int)statusCode is >= 200 and < 300;
        if (success && string.IsNullOrWhiteSpace(body))
        {
            return new JsonObject();
        }

        JsonObject? result;
        try
        {
            result = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException) when (!success)
        {
            result = null;
        }

        var code = result?["err_code"]?.ToString() ?? result?["code"]?.ToString();
        if (!success || code is not (null or "0"))
        {
            var traceId = result?["trace_id"]?.ToString();
            throw new QApiException(
                code ?? $"HTTP {(int)statusCode}",
                result?["message"]?.ToString() ?? body,
                statusCode,
                traceId);
        }

        return result ?? throw new QApiException("QQ API 响应格式无效", null, statusCode);
    }

    private sealed class ReplySequence
    {
        public int Value;
    }
}
