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

    [Description("QQ 图片上传设置")]
    public QRichMessageOptions RichMessageOptions { get; set; } = new();
}

/// <summary>
/// QQ 图片上传配置。
/// </summary>
public class QRichMessageOptions
{
    /// <summary>
    /// 图片上传策略。默认为原生上传优先、OSS 作为可选兜底。
    /// </summary>
    public QImageUploadStrategy ImageUploadStrategy { get; set; } = QImageUploadStrategy.NativeFirst;

    /// <summary>
    /// 使用 <c>/v2/media-images</c> 素材管理达到 100 张上限（错误码 40035007）时，是否自动清理最早的图片后重试。默认关闭。
    /// </summary>
    public bool AutoCleanupMediaImages { get; set; }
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
