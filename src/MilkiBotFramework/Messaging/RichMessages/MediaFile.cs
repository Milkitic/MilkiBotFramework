namespace MilkiBotFramework.Messaging.RichMessages;

/// <summary>
/// 富媒体文件类型。
/// </summary>
public enum MediaFileType
{
    File,
    Video,
    Audio,
    Image
}

/// <summary>
/// 表示通用文件、视频或富媒体附件。
/// </summary>
public class MediaFile : IRichMessage
{
    public MediaFile(MediaFileType mediaType, string? path = null, string? uri = null, string? fileName = null)
    {
        MediaType = mediaType;
        Path = path;
        Uri = uri;
        FileName = fileName;
    }

    public MediaFileType MediaType { get; set; }
    public string? Path { get; set; }
    public string? Uri { get; set; }
    public string? FileName { get; set; }
    public byte[]? Data { get; set; }
    public string? ContentType { get; set; }
    public long? Size { get; set; }

    public static MediaFile FromPath(MediaFileType mediaType, string path)
        => new(mediaType, path: path, fileName: System.IO.Path.GetFileName(path));

    public static MediaFile FromUri(MediaFileType mediaType, string uri, string? fileName = null,
        string? contentType = null, long? size = null)
        => new(mediaType, uri: uri, fileName: fileName) { ContentType = contentType, Size = size };

    public static MediaFile FromBytes(MediaFileType mediaType, byte[] data, string fileName, string? contentType = null)
        => new(mediaType, fileName: fileName) { Data = data, ContentType = contentType, Size = data.LongLength };

    public virtual ValueTask<string> EncodeAsync()
    {
        var label = MediaType switch
        {
            MediaFileType.Video => "Video",
            MediaFileType.Audio => "Audio",
            MediaFileType.Image => "Image",
            _ => "File"
        };
        var target = FileName ?? Uri ?? Path;
        return ValueTask.FromResult(string.IsNullOrWhiteSpace(target) ? $"[{label}]" : $"[{label}: {target}]");
    }

    public override string ToString()
    {
        var label = MediaType switch
        {
            MediaFileType.Video => "视频",
            MediaFileType.Audio => "语音",
            MediaFileType.Image => "图片",
            _ => "文件"
        };
        var target = FileName ?? Uri ?? Path;
        return string.IsNullOrWhiteSpace(target) ? $"[{label}]" : $"[{label}: {target}]";
    }
}
