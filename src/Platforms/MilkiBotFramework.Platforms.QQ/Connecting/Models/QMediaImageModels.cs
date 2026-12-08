namespace MilkiBotFramework.Platforms.QQ.Connecting.Models;

/// <summary>
/// QQ 富媒体文件类型（对应 <c>file_type</c>）。
/// </summary>
public enum QMediaFileType
{
    Image = 1,
    Video = 2,
    Voice = 3,
    File = 4
}

/// <summary>
/// QQ 素材管理中的单条图片信息（<c>/v2/media-images</c>）。
/// </summary>
public sealed class QMediaImageItem
{
    public string ImageId { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? FileName { get; init; }
    public string? PreviewUrl { get; init; }
    public long CreatedAt { get; init; }
    public long ExpiresAt { get; init; }
}

/// <summary>
/// QQ 素材管理图片分页查询结果。
/// </summary>
public sealed class QMediaImagesPage
{
    public IReadOnlyList<QMediaImageItem> Images { get; init; } = Array.Empty<QMediaImageItem>();
    public string? NextCursor { get; init; }
    public int Total { get; init; }
}

/// <summary>
/// QQ 素材上传完成结果（<c>/v2/media-images/complete</c>）。
/// </summary>
public sealed class QMediaImageUploadResult
{
    public string ImageId { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public uint Ttl { get; init; }
    public string? PreviewUrl { get; init; }
}
