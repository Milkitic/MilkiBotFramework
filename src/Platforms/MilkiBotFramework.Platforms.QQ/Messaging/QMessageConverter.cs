using System.Text;
using System.Text.RegularExpressions;
using MilkiBotFramework.Messaging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;

namespace MilkiBotFramework.Platforms.QQ.Messaging;

public partial class QMessageConverter : IPlatformRichMessageConverter
{
    public string PlatformId => PlatformIds.Qq;

    [GeneratedRegex("""<qqbot-at-user\s+id="(?<id>[^"]+)"\s*/>|<qqbot-at-everyone\s*/>|<@!?(?<legacyId>[A-Za-z0-9_-]+)>""", RegexOptions.CultureInvariant)]
    private static partial Regex QQTagRegex();

    public async ValueTask<string> EncodeAsync(IRichMessage message)
    {
        if (message is RichMessage rich)
        {
            var sb = new StringBuilder();
            foreach (var sub in rich.RichMessages)
            {
                sb.Append(await EncodeAsync(sub));
            }

            return sb.ToString();
        }

        if (message is At at)
        {
            return QMarkdownHelper.AtUser(at.UserId);
        }

        if (message is AtEveryone)
        {
            return QMarkdownHelper.AtEveryone();
        }

        return await message.EncodeAsync();
    }

    public RichMessage Decode(ReadOnlyMemory<char> message)
    {
        var input = message.ToString();
        if (string.IsNullOrEmpty(input))
        {
            return new RichMessage(new Text(string.Empty));
        }

        var matches = QQTagRegex().Matches(input);
        if (matches.Count == 0)
        {
            return new RichMessage(new Text(input));
        }

        var parts = new List<IRichMessage>();
        var cursor = 0;

        foreach (Match match in matches)
        {
            if (match.Index > cursor)
            {
                parts.Add(new Text(input[cursor..match.Index]));
            }

            if (match.Groups["id"].Success)
            {
                parts.Add(new At(match.Groups["id"].Value));
            }
            else if (match.Groups["legacyId"].Success)
            {
                parts.Add(new At(match.Groups["legacyId"].Value));
            }
            else
            {
                parts.Add(new AtEveryone());
            }

            cursor = match.Index + match.Length;
        }

        if (cursor < input.Length)
        {
            parts.Add(new Text(input[cursor..]));
        }

        return new RichMessage(parts);
    }
}
