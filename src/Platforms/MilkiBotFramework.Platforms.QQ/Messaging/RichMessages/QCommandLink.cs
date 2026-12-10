using MilkiBotFramework.Messaging.RichMessages;

namespace MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;

/// <summary>
/// QQ Markdown 参数指令标签（点击后填入输入框）。
/// </summary>
public sealed class QCommandInput : IRichMessage
{
    public QCommandInput(string text, string? show = null, bool reference = false)
    {
        Text = text;
        Show = show;
        Reference = reference;
    }

    public string Text { get; set; }
    public string? Show { get; set; }
    public bool Reference { get; set; }

    public ValueTask<string> EncodeAsync()
    {
        return ValueTask.FromResult(QMarkdownHelper.CommandInput(Text, Show, Reference));
    }

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(Show) ? Text : Show;
    }
}

/// <summary>
/// QQ Markdown 回车指令标签（点击后直接发送，仅支持单聊等支持场景）。
/// </summary>
public sealed class QCommandEnter : IRichMessage
{
    public QCommandEnter(string text)
    {
        Text = text;
    }

    public string Text { get; set; }

    public ValueTask<string> EncodeAsync()
    {
        return ValueTask.FromResult(QMarkdownHelper.CommandEnter(Text));
    }

    public override string ToString() => Text;
}
