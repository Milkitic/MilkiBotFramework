using System.Text;

namespace MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;

/// <summary>
/// QQ 官方 Bot Markdown 语法与交互标签构造辅助类。
/// </summary>
public static class QMarkdownHelper
{
    /// <summary>
    /// 构造群聊 Markdown 中 @指定成员 的交互标签（新版格式，替代即将弃用的 &lt;@userid&gt;）。
    /// </summary>
    public static string AtUser(string memberOpenId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberOpenId);
        return $"<qqbot-at-user id=\"{EscapeAttribute(memberOpenId)}\" />";
    }

    /// <summary>
    /// 构造 @全体成员 交互标签（需机器人为群管理员，每群每日限 1 次）。
    /// </summary>
    public static string AtEveryone() => "<qqbot-at-everyone />";

    /// <summary>
    /// 构造点击后将指令填入输入框的标签（<c>qqbot-cmd-input</c>）。
    /// </summary>
    public static string CommandInput(string text, string? show = null, bool reference = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var encodedText = Uri.EscapeDataString(text);
        var encodedShow = Uri.EscapeDataString(string.IsNullOrEmpty(show) ? text : show);
        var refStr = reference ? "true" : "false";
        return $"<qqbot-cmd-input text=\"{encodedText}\" show=\"{encodedShow}\" reference=\"{refStr}\" />";
    }

    /// <summary>
    /// 构造点击后直接发送指令的标签（<c>qqbot-cmd-enter</c>，注意群聊与文字子频道暂不支持）。
    /// </summary>
    public static string CommandEnter(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return $"<qqbot-cmd-enter text=\"{Uri.EscapeDataString(text)}\" />";
    }

    /// <summary>
    /// 构造 Markdown 图片引用语法（支持公网 URL 与 <c>qqbot-media://</c> 协议链接）。
    /// </summary>
    public static string Image(string url, string? alt = null, int? width = null, int? height = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var desc = string.IsNullOrWhiteSpace(alt) ? "image" : alt;
        var sizeBuilder = new StringBuilder(desc);
        if (width is > 0)
        {
            sizeBuilder.Append($" #{width.Value}px");
        }

        if (height is > 0)
        {
            sizeBuilder.Append($" #{height.Value}px");
        }

        return $"![{sizeBuilder}]({url})";
    }

    /// <summary>
    /// 对普通纯文本进行基础 Markdown 转义，避免自动混排时误触发加粗、斜体或标题格式。
    /// </summary>
    public static string EscapePlainText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 8);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\':
                case '*':
                case '_':
                case '~':
                case '`':
                case '[':
                case ']':
                case '#':
                case '>':
                    sb.Append('\\');
                    sb.Append(ch);
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }

    private static string EscapeAttribute(string value)
    {
        return value.Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
