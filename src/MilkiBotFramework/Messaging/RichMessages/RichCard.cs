namespace MilkiBotFramework.Messaging.RichMessages;

/// <summary>
/// 表示结构化图文卡片消息（如 QQ 官方图文卡片）。
/// </summary>
public class RichCard : IRichMessage
{
    public RichCard(string title, string description, string url, string picUrl)
    {
        Title = title;
        Description = description;
        Url = url;
        PicUrl = picUrl;
    }

    public string Title { get; set; }
    public string Description { get; set; }
    public string Url { get; set; }
    public string PicUrl { get; set; }

    public virtual ValueTask<string> EncodeAsync() => ValueTask.FromResult($"{Title}\n{Description}\n{Url}");
    public override string ToString() => $"[图文卡片: {Title}]";
}
