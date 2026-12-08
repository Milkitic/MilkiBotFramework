using System.Security.Cryptography;
using MilkiBotFramework.Imaging;
using MilkiBotFramework.Messaging.RichMessages;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

internal sealed record EncodedMediaPayload(
    byte[] Bytes,
    string FileName,
    string ContentType,
    ImageType ImageType);

internal static class QImagePayloadHelper
{
    internal const int MarkdownMediaImageLimitBytes = 10 * 1024 * 1024;
    private const int Md5PrefixLimitBytes = 10_002_432;

    public static async Task<EncodedMediaPayload> EncodeImageAsync(IRichMessage imageMessage, bool allowWebpAndGif,
        CancellationToken cancellationToken = default)
    {
        switch (imageMessage)
        {
            case MemoryImage memoryImage:
                return await EncodeMemoryImageAsync(memoryImage, allowWebpAndGif, cancellationToken);
            case FileImage fileImage:
            {
                var bytes = await File.ReadAllBytesAsync(fileImage.Path, cancellationToken);
                var detectedType = ImageHelper.GetKnownImageType(bytes);
                var supported = detectedType is ImageType.Png or ImageType.Jpeg ||
                                allowWebpAndGif && detectedType is (ImageType.Webp or ImageType.Gif);
                if (!supported)
                {
                    using var source = new MemoryStream(bytes);
                    using var loaded = await Image.LoadAsync(source, cancellationToken);
                    var converted = await SaveImageBytesAsync(loaded, new ImageEncodingOptions { ImageType = ImageType.Png }, ImageType.Png, cancellationToken);
                    var baseName = Path.GetFileNameWithoutExtension(fileImage.Path);
                    return new EncodedMediaPayload(converted, $"{baseName}.png", "image/png", ImageType.Png);
                }

                var fileName = Path.ChangeExtension(Path.GetFileName(fileImage.Path), GetExtension(detectedType));
                return new EncodedMediaPayload(bytes, fileName, GetImageMimeType(detectedType), detectedType);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(imageMessage), imageMessage.GetType(), "不支持的本地图片消息类型。");
        }
    }

    public static (string Md5, string Sha1, string Md5_10m) ComputeHashes(ReadOnlySpan<byte> bytes)
    {
        var md5 = Convert.ToHexStringLower(MD5.HashData(bytes));
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(bytes));
        var prefixLen = Math.Min(bytes.Length, Md5PrefixLimitBytes);
        var md5_10m = prefixLen == bytes.Length
            ? md5
            : Convert.ToHexStringLower(MD5.HashData(bytes[..prefixLen]));
        return (md5, sha1, md5_10m);
    }

    public static string ComputeMd5Hex(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(MD5.HashData(bytes));
    }

    public static string GetImageMimeType(ImageType imageType)
    {
        return imageType switch
        {
            ImageType.Jpeg => "image/jpeg",
            ImageType.Gif => "image/gif",
            ImageType.Webp => "image/webp",
            _ => "image/png"
        };
    }

    public static string GetExtension(ImageType imageType)
    {
        return imageType switch
        {
            ImageType.Jpeg => ".jpg",
            ImageType.Gif => ".gif",
            ImageType.Webp => ".webp",
            _ => ".png"
        };
    }

    private static async Task<EncodedMediaPayload> EncodeMemoryImageAsync(MemoryImage memoryImage, bool allowWebpAndGif,
        CancellationToken cancellationToken)
    {
        var requestedType = memoryImage.ImageEncodingOptions.ImageType;
        var targetType = requestedType switch
        {
            ImageType.Jpeg => ImageType.Jpeg,
            ImageType.Png => ImageType.Png,
            ImageType.Gif when allowWebpAndGif => ImageType.Gif,
            ImageType.Webp when allowWebpAndGif => ImageType.Webp,
            _ => ImageType.Png
        };

        var bytes = await SaveImageBytesAsync(memoryImage.ImageSource, memoryImage.ImageEncodingOptions, targetType, cancellationToken);
        var ext = GetExtension(targetType);
        var fileName = $"{Path.GetRandomFileName()}{ext}";
        return new EncodedMediaPayload(bytes, fileName, GetImageMimeType(targetType), targetType);
    }

    private static async Task<byte[]> SaveImageBytesAsync(Image image, ImageEncodingOptions options, ImageType targetType,
        CancellationToken cancellationToken)
    {
        await using var ms = new MemoryStream();
        ImageEncoder encoder = targetType switch
        {
            ImageType.Jpeg => new JpegEncoder { Quality = options.LossyQuality },
            ImageType.Gif => new GifEncoder(),
            ImageType.Webp => new WebpEncoder
            {
                FileFormat = options.PreferLossless ? WebpFileFormatType.Lossless : WebpFileFormatType.Lossy,
                NearLossless = !options.PreferLossless,
                Quality = options.PreferLossless ? 100 : options.LossyQuality,
                TransparentColorMode = WebpTransparentColorMode.Preserve
            },
            _ => new PngEncoder
            {
                CompressionLevel = (PngCompressionLevel)Math.Clamp(options.LossyQuality / 10, 0, 9),
                ColorType = options.PreferPalette ? PngColorType.Palette : PngColorType.RgbWithAlpha,
                Quantizer = options.PreferPalette ? new WuQuantizer() : null
            }
        };

        await image.SaveAsync(ms, encoder, cancellationToken);
        return ms.ToArray();
    }
}
