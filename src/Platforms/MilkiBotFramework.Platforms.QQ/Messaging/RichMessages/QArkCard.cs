using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Connecting.Models;

namespace MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;

/// <summary>
/// 表示入站 QQ 结构化卡片消息（<c>message_type = 3</c>）。
/// </summary>
public sealed class QArkCard : IRichMessage
{
    public QArkCard(QArkData data)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
    }

    public QArkData Data { get; }

    public ValueTask<string> EncodeAsync()
    {
        return ValueTask.FromResult(ToString());
    }

    public override string ToString()
    {
        var label = string.IsNullOrWhiteSpace(Data.ArkName) ? (Data.ArkType ?? "卡片") : Data.ArkName;
        var summary = !string.IsNullOrWhiteSpace(Data.Prompt)
            ? Data.Prompt
            : (Data.Fields.TryGetValue("title", out var title) ? title : null);
        return string.IsNullOrWhiteSpace(summary) ? $"[卡片消息: {label}]" : $"[卡片消息({label}): {summary}]";
    }
}
