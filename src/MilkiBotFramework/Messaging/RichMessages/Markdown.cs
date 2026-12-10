namespace MilkiBotFramework.Messaging.RichMessages;

/// <summary>
/// 表示一段 Markdown 富文本消息内容。
/// </summary>
public class Markdown : IRichMessage
{
    public Markdown(string content) => Content = content;

    public string Content { get; set; }

    /// <summary>
    /// 是否校验 Markdown 内图片资源转存结果；为 <c>true</c> 时若转存失败将中断发送并返回错误。
    /// </summary>
    public bool ForceVerifyImageResource { get; set; }

    public static implicit operator Markdown(string content) => new(content);
    public virtual ValueTask<string> EncodeAsync() => ValueTask.FromResult(Content);
    public override string ToString() => Content;
}
