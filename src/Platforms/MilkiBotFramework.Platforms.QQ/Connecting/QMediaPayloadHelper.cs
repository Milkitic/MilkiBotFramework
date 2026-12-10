using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

internal static class QMediaPayloadHelper
{
    public static async Task<(byte[] Bytes, string FileName, QMediaFileType MediaType)> EncodeMediaAsync(IRichMessage message,
        CancellationToken cancellationToken = default)
    {
        switch (message)
        {
            case Voice voice:
            {
                if (voice.Data is { Length: > 0 })
                {
                    return (voice.Data, string.IsNullOrWhiteSpace(voice.FileName) ? "voice.silk" : voice.FileName, QMediaFileType.Voice);
                }

                if (!string.IsNullOrWhiteSpace(voice.Path))
                {
                    var bytes = await File.ReadAllBytesAsync(voice.Path, cancellationToken);
                    var fileName = string.IsNullOrWhiteSpace(voice.FileName) ? Path.GetFileName(voice.Path) : voice.FileName;
                    return (bytes, string.IsNullOrWhiteSpace(fileName) ? "voice.silk" : fileName, QMediaFileType.Voice);
                }

                throw new ArgumentException("Voice 消息缺少可用的 Path、Uri 或 Data。", nameof(message));
            }
            case MediaFile mediaFile:
            {
                var mediaType = MapMediaType(mediaFile.MediaType);
                if (mediaFile.Data is { Length: > 0 })
                {
                    var fileName = string.IsNullOrWhiteSpace(mediaFile.FileName) ? GetDefaultFileName(mediaType) : mediaFile.FileName;
                    return (mediaFile.Data, fileName, mediaType);
                }

                if (!string.IsNullOrWhiteSpace(mediaFile.Path))
                {
                    var bytes = await File.ReadAllBytesAsync(mediaFile.Path, cancellationToken);
                    var fileName = string.IsNullOrWhiteSpace(mediaFile.FileName) ? Path.GetFileName(mediaFile.Path) : mediaFile.FileName;
                    return (bytes, string.IsNullOrWhiteSpace(fileName) ? GetDefaultFileName(mediaType) : fileName, mediaType);
                }

                throw new ArgumentException("MediaFile 消息缺少可用的 Path、Uri 或 Data。", nameof(message));
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(message), message.GetType(), "不支持的富媒体消息类型。");
        }
    }

    public static QMediaFileType MapMediaType(MediaFileType mediaFileType)
    {
        return mediaFileType switch
        {
            MediaFileType.Image => QMediaFileType.Image,
            MediaFileType.Video => QMediaFileType.Video,
            MediaFileType.Audio => QMediaFileType.Voice,
            _ => QMediaFileType.File
        };
    }

    private static string GetDefaultFileName(QMediaFileType mediaType)
    {
        return mediaType switch
        {
            QMediaFileType.Image => "image.png",
            QMediaFileType.Video => "video.mp4",
            QMediaFileType.Voice => "voice.silk",
            _ => "file.bin"
        };
    }
}
