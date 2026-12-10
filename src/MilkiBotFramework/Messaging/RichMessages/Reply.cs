namespace MilkiBotFramework.Messaging.RichMessages;

public class Reply : IRichMessage
{
    public Reply(string messageId, bool isReference = false)
    {
        MessageId = messageId;
        IsReference = isReference;
    }

    public string MessageId { get; set; }

    /// <summary>
    /// 指示是否作为显式引用消息（如 QQ <c>message_reference</c>）发送。
    /// </summary>
    public bool IsReference { get; set; }

    public virtual ValueTask<string> EncodeAsync() => ValueTask.FromResult($"[Reply {MessageId}]");

    public override string ToString()
    {
        return "[回复]";
    }
}