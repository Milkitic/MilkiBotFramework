namespace MilkiBotFramework.Messaging.RichMessages;

public class Voice : IRichMessage
{
    public Voice(string path) => Path = path;

    public string? Path { get; set; }
    public string? Uri { get; set; }
    public string? WavUrl { get; set; }
    public string? FileName { get; set; }
    public byte[]? Data { get; set; }
    public long? Size { get; set; }
    public string? AsrReferText { get; set; }

    public static Voice FromUri(string uri, string? wavUrl = null, string? asrReferText = null,
        string? fileName = null, long? size = null)
    {
        return new Voice(string.Empty)
        {
            Path = null,
            Uri = uri,
            WavUrl = wavUrl,
            AsrReferText = asrReferText,
            FileName = fileName,
            Size = size
        };
    }

    public static Voice FromBytes(byte[] data, string fileName)
    {
        return new Voice(string.Empty)
        {
            Path = null,
            Data = data,
            FileName = fileName,
            Size = data.LongLength
        };
    }

    public virtual ValueTask<string> EncodeAsync()
    {
        return ValueTask.FromResult(string.IsNullOrWhiteSpace(AsrReferText) ? "[Voice]" : $"[Voice: {AsrReferText}]");
    }

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(AsrReferText) ? "[语音]" : $"[语音: {AsrReferText}]";
    }
}