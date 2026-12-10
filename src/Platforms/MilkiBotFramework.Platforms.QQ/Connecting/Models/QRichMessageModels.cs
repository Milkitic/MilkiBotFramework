namespace MilkiBotFramework.Platforms.QQ.Connecting.Models;

/// <summary>
/// QQ 富媒体上传结果（<c>/v2/{users|groups}/{id}/files</c>）。
/// </summary>
public sealed class QFileUploadResult
{
    public string? FileUuid { get; init; }
    public string FileInfo { get; init; } = string.Empty;
    public int Ttl { get; init; }
    public string? MessageId { get; init; }
    public string? RawUrl { get; init; }
}

/// <summary>
/// QQ 单聊流式消息请求（<c>/v2/users/{user_openid}/stream_messages</c>）。
/// </summary>
public sealed class QStreamMessageRequest
{
    /// <summary>
    /// 输入模式：<c>append</c> 或 <c>replace</c>。
    /// </summary>
    public string InputMode { get; set; } = "replace";

    /// <summary>
    /// 输入状态：<c>1</c>=生成中，<c>10</c>=生成结束。
    /// </summary>
    public int InputState { get; set; } = 1;

    /// <summary>
    /// 分片序号，从 0 递增。
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// 内容格式类型：<c>text</c> 或 <c>markdown</c>。
    /// </summary>
    public string ContentType { get; set; } = "markdown";

    /// <summary>
    /// 正文内容。
    /// </summary>
    public string ContentRaw { get; set; } = string.Empty;

    /// <summary>
    /// 被动回复消息 ID（与 <see cref="EventId"/> 二选一）。
    /// </summary>
    public string? MsgId { get; set; }

    /// <summary>
    /// 被动回复事件 ID（与 <see cref="MsgId"/> 二选一）。
    /// </summary>
    public string? EventId { get; set; }

    /// <summary>
    /// 流式消息 ID（首片留空，后续分片携带首片返回的 <see cref="QStreamMessageResult.Id"/>）。
    /// </summary>
    public string? StreamMsgId { get; set; }

    /// <summary>
    /// 消息去重序号。
    /// </summary>
    public int MsgSeq { get; set; } = 1;

    /// <summary>
    /// 是否为召回消息。
    /// </summary>
    public bool? IsWakeup { get; set; }
}

/// <summary>
/// QQ 单聊流式消息响应。
/// </summary>
public sealed class QStreamMessageResult
{
    public string Id { get; init; } = string.Empty;
    public string? Timestamp { get; init; }
    public string? RefIdx { get; init; }
    public int? RemainMsgLen { get; init; }
}

/// <summary>
/// QQ 互动事件回调状态码（<c>PUT /interactions/{interaction_id}</c>）。
/// </summary>
public enum QInteractionResultCode
{
    Success = 0,
    Failed = 1,
    Frequent = 2,
    Duplicate = 3,
    NoPermission = 4,
    AdminOnly = 5
}
