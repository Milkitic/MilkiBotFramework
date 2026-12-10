namespace MilkiBotFramework.Platforms.QQ.Connecting.Models;

/// <summary>
/// QQ 入站消息附件（图片、语音、视频、文件）。
/// </summary>
public sealed class QMessageAttachment
{
    public string Url { get; init; } = string.Empty;
    public string? FileName { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public long? Size { get; init; }
    public string? ContentType { get; init; }
    public string? VoiceWavUrl { get; init; }
    public string? AsrReferText { get; init; }
}

/// <summary>
/// QQ 入站结构化卡片数据（<c>message_type = 3</c>）。
/// </summary>
public sealed class QArkData
{
    public string? Prompt { get; init; }
    public string? ArkType { get; init; }
    public string? ArkName { get; init; }
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// QQ 入站复合/引用消息元素（<c>msg_elements</c>，递归结构）。
/// </summary>
public sealed class QMsgElement
{
    public string? MsgIdx { get; init; }
    public int? MessageType { get; init; }
    public string? Content { get; init; }
    public IReadOnlyList<QMessageAttachment> Attachments { get; init; } = Array.Empty<QMessageAttachment>();
    public QArkData? ArkData { get; init; }
    public IReadOnlyList<QMsgElement> MsgElements { get; init; } = Array.Empty<QMsgElement>();
}

/// <summary>
/// QQ 群消息中 @ 的用户条目（<c>mentions</c>）。
/// </summary>
public sealed class QMentionUser
{
    public string? Id { get; init; }
    public string? MemberOpenId { get; init; }
    public string? Username { get; init; }
    public string? MemberNickname { get; init; }
    public string? MemberRole { get; init; }
    public bool IsBot { get; init; }
    public bool IsYou { get; init; }
    public string? Scope { get; init; }
}

/// <summary>
/// QQ 入站消息场景上下文（<c>message_scene</c>）。
/// </summary>
public sealed class QMessageScene
{
    public string? Source { get; init; }
    public IReadOnlyList<string> Ext { get; init; } = Array.Empty<string>();
    public string? MsgIdx { get; init; }
    public string? RefMsgIdx { get; init; }
}

/// <summary>
/// QQ 互动事件数据（<c>INTERACTION_CREATE</c>）。
/// </summary>
public sealed class QInteractionEvent
{
    public string InteractionId { get; init; } = string.Empty;
    public int Type { get; init; }
    public string? Scene { get; init; }
    public int? ChatType { get; init; }
    public string? GroupOpenId { get; init; }
    public string? GroupMemberOpenId { get; init; }
    public string? UserOpenId { get; init; }
    public string? GuildId { get; init; }
    public string? ChannelId { get; init; }
    public string? ButtonId { get; init; }
    public string? ButtonData { get; init; }
    public string? FeatureId { get; init; }
    public string? MessageId { get; init; }
    public string? FeedbackOpt { get; init; }
    public int? Checked { get; init; }
    public string? AuthorizeScene { get; init; }
    public string? AuthorizeScope { get; init; }
}
