using System.Text.Json;
using MilkiBotFramework.ContactsManaging.Models;
using MilkiBotFramework.Messaging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;
using MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;

namespace MilkiBotFramework.Platforms.QQ.Messaging;

public class QMessageContext : MessageContext
{
    public JsonDocument RawJsonDocument { get; internal set; } = null!;
    public string RawMessage { get; internal set; } = null!;

    /// <summary>
    /// QQ 网关事件类型（如 <c>GROUP_AT_MESSAGE_CREATE</c>、<c>GROUP_MESSAGE_CREATE</c>、<c>INTERACTION_CREATE</c> 等）。
    /// </summary>
    public string? EventType { get; internal set; }

    /// <summary>
    /// 消息内容类型码（<c>0</c>=普通文本, <c>3</c>=结构化卡片, <c>103</c>=引用消息等）。
    /// </summary>
    public int? MessageTypeCode { get; internal set; }

    /// <summary>
    /// 消息事件中发送者在群内的角色；未携带或无法识别时为 <c>null</c>。
    /// </summary>
    public MemberRole? AuthorMemberRole { get; internal set; }

    /// <summary>
    /// 消息事件中发送者的用户昵称。
    /// </summary>
    public string? AuthorUsername { get; internal set; }

    /// <summary>
    /// 消息事件中发送者的群内昵称（群名片）。
    /// </summary>
    public string? AuthorMemberNickname { get; internal set; }

    /// <summary>
    /// 发送者头像 URL。
    /// </summary>
    public string? AuthorAvatar { get; internal set; }

    /// <summary>
    /// 跨应用关联用户 OpenID。
    /// </summary>
    public string? AuthorUnionOpenId { get; internal set; }

    /// <summary>
    /// 跨应用关联群 OpenID。
    /// </summary>
    public string? UnionGroupOpenId { get; internal set; }

    /// <summary>
    /// 消息场景上下文（含 <c>msg_idx</c> / <c>ref_msg_idx</c> 引用索引）。
    /// </summary>
    public QMessageScene? MessageScene { get; internal set; }

    /// <summary>
    /// 入站消息附件列表（图片、语音、视频、文件）。
    /// </summary>
    public IReadOnlyList<QMessageAttachment> Attachments { get; internal set; } = Array.Empty<QMessageAttachment>();

    /// <summary>
    /// 入站结构化卡片数据（<c>message_type = 3</c>）。
    /// </summary>
    public QArkData? ArkData { get; internal set; }

    /// <summary>
    /// 入站复合/引用消息元素列表（<c>message_type = 103</c>）。
    /// </summary>
    public IReadOnlyList<QMsgElement> MsgElements { get; internal set; } = Array.Empty<QMsgElement>();

    /// <summary>
    /// 群消息中被 @ 的用户列表。
    /// </summary>
    public IReadOnlyList<QMentionUser> Mentions { get; internal set; } = Array.Empty<QMentionUser>();

    /// <summary>
    /// 互动事件详情（<c>INTERACTION_CREATE</c>）。
    /// </summary>
    public QInteractionEvent? Interaction { get; internal set; }

    public override bool IsNotice => Interaction != null || base.IsNotice;

    public QMessageContext(IRichMessageConverter richMessageConverter) : base(richMessageConverter)
    {
    }

    public override RichMessage GetRichMessage()
    {
        var items = new List<IRichMessage>();

        foreach (var element in MsgElements)
        {
            items.Add(ConvertMsgElement(element));
        }

        var hasMentionAtAll = false;
        foreach (var mention in Mentions)
        {
            if (mention.IsYou) continue;
            if (string.Equals(mention.Scope, "all", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasMentionAtAll)
                {
                    items.Add(new AtEveryone());
                    hasMentionAtAll = true;
                }

                continue;
            }

            var targetId = !string.IsNullOrWhiteSpace(mention.MemberOpenId) ? mention.MemberOpenId : mention.Id;
            if (!string.IsNullOrWhiteSpace(targetId))
            {
                var displayName = !string.IsNullOrWhiteSpace(mention.MemberNickname)
                    ? mention.MemberNickname
                    : mention.Username;
                items.Add(new At(targetId, displayName));
            }
        }

        if (ArkData != null)
        {
            items.Add(new QArkCard(ArkData));
        }
        else if (!string.IsNullOrEmpty(TextMessage))
        {
            var decodedText = base.GetRichMessage();
            items.AddRange(decodedText.RichMessages);
        }

        foreach (var attachment in Attachments)
        {
            items.Add(ConvertAttachment(attachment));
        }

        if (items.Count == 0)
        {
            items.Add(new Text(string.Empty));
        }

        return new RichMessage(items);
    }

    private QuotedMessage ConvertMsgElement(QMsgElement element)
    {
        var children = new List<IRichMessage>();
        if (element.ArkData != null)
        {
            children.Add(new QArkCard(element.ArkData));
        }

        foreach (var att in element.Attachments)
        {
            children.Add(ConvertAttachment(att));
        }

        foreach (var nested in element.MsgElements)
        {
            children.Add(ConvertMsgElement(nested));
        }

        return new QuotedMessage(element.MsgIdx, element.Content, children);
    }

    private static IRichMessage ConvertAttachment(QMessageAttachment attachment)
    {
        var contentType = attachment.ContentType?.Trim().ToLowerInvariant();
        if (contentType != null && contentType.StartsWith("image/", StringComparison.Ordinal))
        {
            return new LinkImage(attachment.Url)
            {
                FileName = attachment.FileName,
                Width = attachment.Width,
                Height = attachment.Height,
                Size = attachment.Size,
                ContentType = attachment.ContentType
            };
        }

        if (contentType == "voice")
        {
            return Voice.FromUri(
                attachment.Url,
                attachment.VoiceWavUrl,
                attachment.AsrReferText,
                attachment.FileName,
                attachment.Size);
        }

        if (contentType != null && contentType.StartsWith("video/", StringComparison.Ordinal))
        {
            return MediaFile.FromUri(MediaFileType.Video, attachment.Url, attachment.FileName, attachment.ContentType, attachment.Size);
        }

        return MediaFile.FromUri(MediaFileType.File, attachment.Url, attachment.FileName, attachment.ContentType, attachment.Size);
    }
}
