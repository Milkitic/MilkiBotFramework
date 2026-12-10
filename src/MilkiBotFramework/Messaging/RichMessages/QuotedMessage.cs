namespace MilkiBotFramework.Messaging.RichMessages;

/// <summary>
/// 表示引用回复上下文中的被引用消息元素（如 QQ <c>message_type = 103</c>）。
/// </summary>
public class QuotedMessage : IRichMessage
{
    public QuotedMessage(string? messageIdx = null, string? content = null, IReadOnlyList<IRichMessage>? elements = null)
    {
        MessageIdx = messageIdx;
        Content = content;
        Elements = elements ?? Array.Empty<IRichMessage>();
    }

    public string? MessageIdx { get; set; }
    public string? Content { get; set; }
    public IReadOnlyList<IRichMessage> Elements { get; set; }

    public virtual ValueTask<string> EncodeAsync()
    {
        if (!string.IsNullOrWhiteSpace(Content))
        {
            return ValueTask.FromResult($"[引用: {Content}]");
        }

        return ValueTask.FromResult("[引用消息]");
    }

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(Content) ? "[引用消息]" : $"[引用: {Content}]";
    }
}
