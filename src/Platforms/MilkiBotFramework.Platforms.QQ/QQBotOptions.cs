using System.ComponentModel;

namespace MilkiBotFramework.Platforms.QQ;

// ReSharper disable once InconsistentNaming
public class QQBotOptions : BotOptions
{
    [Description("QQ API设置")]
    public QConnection Connection { get; set; } = new();

    [Description("MinIO 设置")]
    // ReSharper disable once InconsistentNaming
    public MinIOOptions MinIOOptions { get; set; } = new();

    [Description("OSS 设置")]
    // ReSharper disable once InconsistentNaming
    public OssOptions OssOptions { get; set; } = new();

    [Description("QQ 富文本与媒体发送设置")]
    public QRichMessageOptions RichMessageOptions { get; set; } = new();
}

/// <summary>
/// QQ 富文本与图片上传配置。
/// </summary>
public class QRichMessageOptions
{
    /// <summary>
    /// 是否为普通图文消息启用自动 Markdown 转换。默认关闭，可用 <c>Markdown</c> 显式发送。
    /// </summary>
    public bool AutoMarkdownMixedMessage { get; set; }

    /// <summary>
    /// 自动转换的 Markdown 遇到权限、格式或素材限制时，是否回退到原生富媒体发送。
    /// </summary>
    public bool FallbackToMediaWhenMarkdownRejected { get; set; } = true;

    /// <summary>
    /// 图片上传策略。默认为原生上传优先、OSS 作为可选兜底。
    /// </summary>
    public QImageUploadStrategy ImageUploadStrategy { get; set; } = QImageUploadStrategy.NativeFirst;

    /// <summary>
    /// Markdown 消息是否默认开启 <c>force_verify_image_resource</c>（图片转存失败时阻断发送并返回错误）。
    /// </summary>
    public bool ForceVerifyMarkdownImageResource { get; set; } = false;

    /// <summary>
    /// 使用 <c>/v2/media-images</c> 素材管理达到 100 张上限（错误码 40035007）时，是否自动清理最早的图片后重试。默认开启。
    /// </summary>
    public bool AutoCleanupMediaImages { get; set; } = true;

    /// <summary>
    /// Markdown 消息发送成功后，延迟销毁对应 <c>/v2/media-images</c> 素材的秒数。默认 600 秒（10 分钟）；设为 0 表示发送后立即销毁；设为负数表示禁用发送后自动销毁（同时允许复用素材缓存）。
    /// </summary>
    public int MediaImageDeleteDelaySeconds { get; set; } = 600;

    /// <summary>
    /// 机器人启动时，是否清理 <c>/v2/media-images</c> 中创建时间早于 <see cref="MediaImageDeleteDelaySeconds"/> 的历史素材（未到期的素材会自动补登记剩余倒计时）；当 <see cref="MediaImageDeleteDelaySeconds"/> 为 0 时清空全部已有素材，为负数时不清理。默认开启。
    /// </summary>
    public bool ClearMediaImagesOnStartup { get; set; } = true;
}

/// <summary>
/// QQ 图片上传策略。
/// </summary>
public enum QImageUploadStrategy
{
    /// <summary>
    /// 优先使用 QQ 原生直传（Base64 / 分片 / 素材管理），仅在超限或失败且已配置 OSS 时回退 OSS。
    /// </summary>
    NativeFirst,

    /// <summary>
    /// 优先使用已配置的 OSS 生成公网链接，未配置或失败时回退 QQ 原生上传。
    /// </summary>
    OssFirst,

    /// <summary>
    /// 仅使用 QQ 原生上传，不调用第三方 OSS。
    /// </summary>
    NativeOnly,

    /// <summary>
    /// 仅使用已配置的 OSS。
    /// </summary>
    OssOnly
}
