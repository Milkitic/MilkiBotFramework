using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using MilkiBotFramework.Connecting;
using MilkiBotFramework.Dispatching;
using MilkiBotFramework.Messaging;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;
using MilkiBotFramework.Platforms.QQ.Messaging;

namespace MilkiBotFramework.Platforms.QQ.Dispatching;

public class QDispatcher : DispatcherBase<QMessageContext>
{
    public override string PlatformId => PlatformIds.Qq;

    public QDispatcher(IMessageContextEnricher messageContextEnricher,
        MessageDispatchCoordinator messageDispatchCoordinator,
        ILogger<QDispatcher> logger,
        IServiceProvider serviceProvider)
        : base(messageContextEnricher, messageDispatchCoordinator, logger, serviceProvider)
    {
    }

    public override bool CanDispatch(InboundMessage inboundMessage)
    {
        var transport = inboundMessage.Transport;
        if (!string.IsNullOrWhiteSpace(transport) && transport.StartsWith("qq", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var rawJson = inboundMessage.RawText;
        return !string.IsNullOrWhiteSpace(rawJson)
               && (rawJson.Contains("GROUP_AT_MESSAGE_CREATE", StringComparison.Ordinal)
                   || rawJson.Contains("GROUP_MESSAGE_CREATE", StringComparison.Ordinal)
                   || rawJson.Contains("C2C_MESSAGE_CREATE", StringComparison.Ordinal)
                   || rawJson.Contains("INTERACTION_CREATE", StringComparison.Ordinal)
                   || rawJson.Contains("GROUP_ADD_ROBOT", StringComparison.Ordinal)
                   || rawJson.Contains("GROUP_DEL_ROBOT", StringComparison.Ordinal)
                   || rawJson.Contains("FRIEND_ADD", StringComparison.Ordinal)
                   || rawJson.Contains("FRIEND_DEL", StringComparison.Ordinal));
    }

    protected override bool TryPopulateMessageContext(QMessageContext messageContext,
        InboundMessage inboundMessage,
        out string? failureReason)
    {
        var rawJson = inboundMessage.RawText;
        failureReason = null;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            failureReason = "empty-raw-text";
            return false;
        }

        JsonDocument jDoc;
        try
        {
            jDoc = JsonDocument.Parse(rawJson);
        }
        catch (JsonException)
        {
            failureReason = "invalid-json";
            return false;
        }

        messageContext.RawJsonDocument = jDoc;

        var rootElement = jDoc.RootElement;
        if (rootElement.TryGetProperty("t", out var tProp) && tProp.ValueKind == JsonValueKind.String)
        {
            var eventType = tProp.GetString();
            messageContext.EventType = eventType;

            if (rootElement.TryGetProperty("d", out var dProp) && dProp.ValueKind == JsonValueKind.Object)
            {
                switch (eventType)
                {
                    case "GROUP_AT_MESSAGE_CREATE":
                    case "GROUP_MESSAGE_CREATE":
                        return TryPopulateGroupMessageContext(messageContext, dProp, out failureReason);
                    case "C2C_MESSAGE_CREATE":
                        return TryPopulateC2CMessageContext(messageContext, dProp, out failureReason);
                    case "INTERACTION_CREATE":
                        return TryPopulateInteractionContext(messageContext, dProp,
                            TryGetOptionalString(rootElement, "id"), out failureReason);
                    case "GROUP_ADD_ROBOT":
                    case "GROUP_DEL_ROBOT":
                    case "FRIEND_ADD":
                    case "FRIEND_DEL":
                        messageContext.MessageIdentity = MessageIdentity.NoticeMessage;
                        messageContext.MessageId = TryGetOptionalString(rootElement, "id");
                        messageContext.UnionGroupOpenId = TryGetOptionalString(dProp, "union_group_openid");
                        messageContext.RawMessage = string.Empty;
                        messageContext.TextMessage = string.Empty;
                        messageContext.ReceivedTime = ParseTimestampOrDefault(dProp, DateTimeOffset.Now);
                        return true;
                }
            }
        }

        failureReason = rootElement.TryGetProperty("t", out var identityProp)
            ? identityProp.GetString()
            : "unknown-qq-event";
        return false;
    }

    private static bool TryPopulateGroupMessageContext(QMessageContext messageContext,
        JsonElement dProp,
        out string? failureReason)
    {
        failureReason = null;

        var messageId = TryGetOptionalString(dProp, "id");
        if (string.IsNullOrWhiteSpace(messageId))
        {
            failureReason = "missing-message-id";
            return false;
        }

        if (!dProp.TryGetProperty("author", out var authorProp) || authorProp.ValueKind != JsonValueKind.Object)
        {
            failureReason = "missing-author";
            return false;
        }

        var memberId = TryGetOptionalString(authorProp, "member_openid");
        if (string.IsNullOrWhiteSpace(memberId))
        {
            failureReason = "missing-member-openid";
            return false;
        }

        var groupId = TryGetOptionalString(dProp, "group_openid");
        if (string.IsNullOrWhiteSpace(groupId))
        {
            groupId = TryGetOptionalString(dProp, "group_id");
        }

        if (string.IsNullOrWhiteSpace(groupId))
        {
            failureReason = "missing-group-openid";
            return false;
        }

        var content = (TryGetOptionalString(dProp, "content") ?? string.Empty).Trim();
        var timestamp = ParseTimestampOrDefault(dProp, DateTimeOffset.Now);

        messageContext.AuthorMemberRole = QMemberRoleParser.TryParse(TryGetOptionalString(authorProp, "member_role"), out var memberRole)
            ? memberRole
            : null;

        messageContext.AuthorUsername = TryGetOptionalString(authorProp, "username");
        messageContext.AuthorMemberNickname = TryGetOptionalString(authorProp, "member_nickname");
        messageContext.AuthorAvatar = TryGetOptionalString(authorProp, "avatar");
        messageContext.AuthorUnionOpenId = TryGetOptionalString(authorProp, "union_openid");
        messageContext.UnionGroupOpenId = TryGetOptionalString(dProp, "union_group_openid");

        PopulateRichFields(messageContext, dProp);

        messageContext.MessageIdentity = new MessageIdentity(groupId, MessageType.Channel);
        messageContext.RawMessage = content;
        messageContext.MessageUserIdentity = new MessageUserIdentity(messageContext.MessageIdentity, memberId);
        messageContext.ReceivedTime = timestamp;
        messageContext.MessageId = messageId;
        messageContext.TextMessage = content;
        return true;
    }

    private static bool TryPopulateC2CMessageContext(QMessageContext messageContext,
        JsonElement dProp,
        out string? failureReason)
    {
        failureReason = null;

        var messageId = TryGetOptionalString(dProp, "id");
        if (string.IsNullOrWhiteSpace(messageId))
        {
            failureReason = "missing-message-id";
            return false;
        }

        if (!dProp.TryGetProperty("author", out var authorProp) || authorProp.ValueKind != JsonValueKind.Object)
        {
            failureReason = "missing-author";
            return false;
        }

        var userId = TryGetOptionalString(authorProp, "user_openid");
        if (string.IsNullOrWhiteSpace(userId))
        {
            failureReason = "missing-user-openid";
            return false;
        }

        var content = (TryGetOptionalString(dProp, "content") ?? string.Empty).Trim();
        var timestamp = ParseTimestampOrDefault(dProp, DateTimeOffset.Now);

        messageContext.AuthorUsername = TryGetOptionalString(authorProp, "username");
        messageContext.AuthorAvatar = TryGetOptionalString(authorProp, "avatar");
        messageContext.AuthorUnionOpenId = TryGetOptionalString(authorProp, "union_openid");

        PopulateRichFields(messageContext, dProp);

        messageContext.MessageIdentity = new MessageIdentity(userId, MessageType.Private);
        messageContext.RawMessage = content;
        messageContext.MessageUserIdentity = new MessageUserIdentity(messageContext.MessageIdentity, userId);
        messageContext.ReceivedTime = timestamp;
        messageContext.MessageId = messageId;
        messageContext.TextMessage = content;
        return true;
    }

    private static bool TryPopulateInteractionContext(QMessageContext messageContext,
        JsonElement dProp,
        string? eventId,
        out string? failureReason)
    {
        failureReason = null;
        var interactionId = TryGetOptionalString(dProp, "id");
        if (string.IsNullOrWhiteSpace(interactionId))
        {
            failureReason = "missing-interaction-id";
            return false;
        }

        var scene = TryGetOptionalString(dProp, "scene");
        var groupOpenId = TryGetOptionalString(dProp, "group_openid");
        var groupMemberOpenId = TryGetOptionalString(dProp, "group_member_openid");
        var userOpenId = TryGetOptionalString(dProp, "user_openid");
        var guildId = TryGetOptionalString(dProp, "guild_id");
        var channelId = TryGetOptionalString(dProp, "channel_id");

        var resolvedProp = dProp.TryGetProperty("data", out var dataProp) &&
                           dataProp.ValueKind == JsonValueKind.Object &&
                           dataProp.TryGetProperty("resolved", out var resolved)
            ? resolved
            : default;
        var authProp = resolvedProp.ValueKind == JsonValueKind.Object &&
                       resolvedProp.TryGetProperty("authorize_data", out var authorizeData)
            ? authorizeData
            : default;

        messageContext.Interaction = new QInteractionEvent
        {
            InteractionId = interactionId,
            Type = TryGetOptionalInt(dProp, "type") ?? 0,
            Scene = scene,
            ChatType = TryGetOptionalInt(dProp, "chat_type"),
            GroupOpenId = groupOpenId,
            GroupMemberOpenId = groupMemberOpenId,
            UserOpenId = userOpenId,
            GuildId = guildId,
            ChannelId = channelId,
            ButtonId = resolvedProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(resolvedProp, "button_id") : null,
            ButtonData = resolvedProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(resolvedProp, "button_data") : null,
            FeatureId = resolvedProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(resolvedProp, "feature_id") : null,
            MessageId = resolvedProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(resolvedProp, "message_id") : null,
            FeedbackOpt = resolvedProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(resolvedProp, "feedback_opt") : null,
            Checked = resolvedProp.ValueKind == JsonValueKind.Object ? TryGetOptionalInt(resolvedProp, "checked") : null,
            AuthorizeScene = authProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(authProp, "opt_scene") : null,
            AuthorizeScope = authProp.ValueKind == JsonValueKind.Object ? TryGetOptionalString(authProp, "scope") : null
        };

        if (!string.IsNullOrWhiteSpace(groupOpenId) && !string.IsNullOrWhiteSpace(groupMemberOpenId))
        {
            messageContext.MessageIdentity = new MessageIdentity(groupOpenId, MessageType.Channel);
            messageContext.MessageUserIdentity = new MessageUserIdentity(messageContext.MessageIdentity, groupMemberOpenId);
        }
        else if (!string.IsNullOrWhiteSpace(userOpenId))
        {
            messageContext.MessageIdentity = new MessageIdentity(userOpenId, MessageType.Private);
            messageContext.MessageUserIdentity = new MessageUserIdentity(messageContext.MessageIdentity, userOpenId);
        }
        else
        {
            messageContext.MessageIdentity = MessageIdentity.NoticeMessage;
        }

        // 被动回复使用事件包的 ID，点击确认使用 Interaction.InteractionId。
        messageContext.MessageId = string.IsNullOrWhiteSpace(eventId) ? $"INTERACTION_CREATE:{interactionId}" : eventId;
        messageContext.RawMessage = string.Empty;
        messageContext.TextMessage = string.Empty;
        messageContext.ReceivedTime = ParseTimestampOrDefault(dProp, DateTimeOffset.Now);
        return true;
    }

    private static void PopulateRichFields(QMessageContext messageContext, JsonElement dProp)
    {
        messageContext.MessageTypeCode = TryGetOptionalInt(dProp, "message_type");

        if (dProp.TryGetProperty("message_scene", out var sceneProp) && sceneProp.ValueKind == JsonValueKind.Object)
        {
            messageContext.MessageScene = ParseMessageScene(sceneProp);
        }

        if (dProp.TryGetProperty("attachments", out var attachmentsProp) && attachmentsProp.ValueKind == JsonValueKind.Array)
        {
            messageContext.Attachments = ParseAttachments(attachmentsProp);
        }

        if (dProp.TryGetProperty("ark_data", out var arkProp) && arkProp.ValueKind == JsonValueKind.Object)
        {
            messageContext.ArkData = ParseArkData(arkProp);
        }

        if (dProp.TryGetProperty("msg_elements", out var elementsProp) && elementsProp.ValueKind == JsonValueKind.Array)
        {
            messageContext.MsgElements = ParseMsgElements(elementsProp);
        }

        if (dProp.TryGetProperty("mentions", out var mentionsProp) && mentionsProp.ValueKind == JsonValueKind.Array)
        {
            messageContext.Mentions = ParseMentions(mentionsProp);
        }
    }

    private static QMessageScene ParseMessageScene(JsonElement sceneProp)
    {
        var extList = new List<string>();
        string? msgIdx = null;
        string? refMsgIdx = null;

        if (sceneProp.TryGetProperty("ext", out var extProp) && extProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in extProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var raw = item.GetString();
                if (string.IsNullOrWhiteSpace(raw)) continue;
                extList.Add(raw);

                if (raw.StartsWith("msg_idx=", StringComparison.Ordinal))
                {
                    msgIdx = raw["msg_idx=".Length..];
                }
                else if (raw.StartsWith("ref_msg_idx=", StringComparison.Ordinal))
                {
                    refMsgIdx = raw["ref_msg_idx=".Length..];
                }
            }
        }

        return new QMessageScene
        {
            Source = TryGetOptionalString(sceneProp, "source"),
            Ext = extList,
            MsgIdx = msgIdx,
            RefMsgIdx = refMsgIdx
        };
    }

    private static List<QMessageAttachment> ParseAttachments(JsonElement attachmentsProp)
    {
        var list = new List<QMessageAttachment>();
        foreach (var item in attachmentsProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var url = TryGetOptionalString(item, "url") ?? string.Empty;
            list.Add(new QMessageAttachment
            {
                Url = url,
                FileName = TryGetOptionalString(item, "filename"),
                Width = TryGetOptionalInt(item, "width"),
                Height = TryGetOptionalInt(item, "height"),
                Size = TryGetOptionalInt64(item, "size"),
                ContentType = TryGetOptionalString(item, "content_type"),
                VoiceWavUrl = TryGetOptionalString(item, "voice_wav_url"),
                AsrReferText = TryGetOptionalString(item, "asr_refer_text")
            });
        }

        return list;
    }

    private static QArkData ParseArkData(JsonElement arkProp)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (arkProp.TryGetProperty("fields", out var fieldsProp) && fieldsProp.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in fieldsProp.EnumerateObject())
            {
                fields[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString() ?? string.Empty
                    : prop.Value.GetRawText();
            }
        }

        return new QArkData
        {
            Prompt = TryGetOptionalString(arkProp, "prompt"),
            ArkType = TryGetOptionalString(arkProp, "ark_type"),
            ArkName = TryGetOptionalString(arkProp, "ark_name"),
            Fields = fields
        };
    }

    private static List<QMsgElement> ParseMsgElements(JsonElement elementsProp)
    {
        var list = new List<QMsgElement>();
        foreach (var item in elementsProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var attachments = item.TryGetProperty("attachments", out var attProp) && attProp.ValueKind == JsonValueKind.Array
                ? ParseAttachments(attProp)
                : [];
            var arkData = item.TryGetProperty("ark_data", out var arkProp) && arkProp.ValueKind == JsonValueKind.Object
                ? ParseArkData(arkProp)
                : null;
            var nested = item.TryGetProperty("msg_elements", out var nestedProp) && nestedProp.ValueKind == JsonValueKind.Array
                ? ParseMsgElements(nestedProp)
                : [];

            list.Add(new QMsgElement
            {
                MsgIdx = TryGetOptionalString(item, "msg_idx"),
                MessageType = TryGetOptionalInt(item, "message_type"),
                Content = TryGetOptionalString(item, "content"),
                Attachments = attachments,
                ArkData = arkData,
                MsgElements = nested
            });
        }

        return list;
    }

    private static List<QMentionUser> ParseMentions(JsonElement mentionsProp)
    {
        var list = new List<QMentionUser>();
        foreach (var item in mentionsProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            list.Add(new QMentionUser
            {
                Id = TryGetOptionalString(item, "id"),
                MemberOpenId = TryGetOptionalString(item, "member_openid"),
                Username = TryGetOptionalString(item, "username"),
                MemberNickname = TryGetOptionalString(item, "member_nickname"),
                MemberRole = TryGetOptionalString(item, "member_role"),
                IsBot = TryGetOptionalBool(item, "bot") ?? false,
                IsYou = TryGetOptionalBool(item, "is_you") ?? false,
                Scope = TryGetOptionalString(item, "scope")
            });
        }

        return list;
    }

    private static string? TryGetOptionalString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return prop.GetString();
    }

    private static int? TryGetOptionalInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return prop.TryGetInt32(out var val) ? val : null;
    }

    private static long? TryGetOptionalInt64(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return prop.TryGetInt64(out var val) ? val : null;
    }

    private static bool? TryGetOptionalBool(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static DateTimeOffset ParseTimestampOrDefault(JsonElement element, DateTimeOffset fallback)
    {
        if (!element.TryGetProperty("timestamp", out var tsProp))
        {
            return fallback;
        }

        if (tsProp.ValueKind == JsonValueKind.Number && tsProp.TryGetInt64(out var unixSeconds))
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        }

        if (tsProp.ValueKind == JsonValueKind.String)
        {
            var raw = tsProp.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedUnix))
                {
                    return DateTimeOffset.FromUnixTimeSeconds(parsedUnix);
                }

                if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate))
                {
                    return parsedDate;
                }
            }
        }

        return fallback;
    }
}
