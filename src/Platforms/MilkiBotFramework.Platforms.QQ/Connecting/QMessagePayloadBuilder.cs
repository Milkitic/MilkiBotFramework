using System.Text;
using System.Text.Json.Nodes;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

internal static class QMessagePayloadBuilder
{
    public static List<IRichMessage> FlattenParts(IRichMessage richMessage)
    {
        var message = richMessage as RichMessage ?? new RichMessage(richMessage);
        return message.Where(part => part is not RichMessage).ToList();
    }

    public static JsonObject? BuildKeyboardJson(MessageKeyboard? keyboard)
    {
        if (keyboard == null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(keyboard.TemplateId))
        {
            return new JsonObject { ["id"] = keyboard.TemplateId };
        }

        if (keyboard.Rows.Count == 0)
        {
            return null;
        }

        var rowsArray = new JsonArray();
        foreach (var row in keyboard.Rows)
        {
            var buttonsArray = new JsonArray();
            foreach (var btn in row.Buttons)
            {
                var renderData = new JsonObject
                {
                    ["label"] = btn.Label,
                    ["style"] = (int)btn.Style
                };
                if (!string.IsNullOrWhiteSpace(btn.VisitedLabel))
                {
                    renderData["visited_label"] = btn.VisitedLabel;
                }

                var permission = new JsonObject
                {
                    ["type"] = (int)btn.PermissionType
                };
                if (btn.SpecifyUserIds is { Count: > 0 })
                {
                    permission["specify_user_ids"] = new JsonArray(btn.SpecifyUserIds.Select(id => JsonValue.Create(id)).ToArray());
                }

                if (btn.SpecifyRoleIds is { Count: > 0 })
                {
                    permission["specify_role_ids"] = new JsonArray(btn.SpecifyRoleIds.Select(id => JsonValue.Create(id)).ToArray());
                }

                var action = new JsonObject
                {
                    ["type"] = (int)btn.ActionType,
                    ["permission"] = permission
                };

                if (btn.Data != null)
                {
                    action["data"] = btn.Data;
                }

                if (btn.Enter)
                {
                    action["enter"] = true;
                }

                if (btn.Reply)
                {
                    action["reply"] = true;
                }

                if (btn.Anchor.HasValue)
                {
                    action["anchor"] = btn.Anchor.Value;
                }

                if (!string.IsNullOrWhiteSpace(btn.UnsupportTips))
                {
                    action["unsupport_tips"] = btn.UnsupportTips;
                }

                if (btn.ConfirmModal != null)
                {
                    var modal = new JsonObject
                    {
                        ["content"] = btn.ConfirmModal.Content
                    };
                    if (!string.IsNullOrWhiteSpace(btn.ConfirmModal.ConfirmText))
                    {
                        modal["confirm_text"] = btn.ConfirmModal.ConfirmText;
                    }

                    if (!string.IsNullOrWhiteSpace(btn.ConfirmModal.CancelText))
                    {
                        modal["cancel_text"] = btn.ConfirmModal.CancelText;
                    }

                    action["modal"] = modal;
                }

                var btnObj = new JsonObject
                {
                    ["id"] = btn.Id,
                    ["render_data"] = renderData,
                    ["action"] = action
                };
                if (!string.IsNullOrWhiteSpace(btn.GroupId))
                {
                    btnObj["group_id"] = btn.GroupId;
                }

                buttonsArray.Add(btnObj);
            }

            rowsArray.Add(new JsonObject { ["buttons"] = buttonsArray });
        }

        return new JsonObject
        {
            ["content"] = new JsonObject
            {
                ["rows"] = rowsArray
            }
        };
    }

    public static JsonObject BuildCardJson(RichCard card)
    {
        return new JsonObject
        {
            ["type"] = "tuwen",
            ["content"] = new JsonObject
            {
                ["title"] = card.Title,
                ["description"] = card.Description,
                ["url"] = card.Url,
                ["pic_url"] = card.PicUrl
            }
        };
    }

    public static async Task<(string Content, bool ForceVerifyImages)> BuildMarkdownContentAsync(
        IReadOnlyList<IRichMessage> parts,
        string entityType,
        bool isExplicitMarkdown,
        bool defaultForceVerifyImages,
        Func<IRichMessage, CancellationToken, Task<string>> resolveImageUrlAsync,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        var forceVerify = defaultForceVerifyImages;

        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (part)
            {
                case Reply or MessageKeyboard or RichCard:
                    break;
                case Markdown md:
                    if (md.ForceVerifyImageResource)
                    {
                        forceVerify = true;
                    }

                    sb.Append(md.Content);
                    break;
                case Text text:
                    sb.Append(isExplicitMarkdown ? text.Content : QMarkdownHelper.EscapePlainText(text.Content));
                    break;
                case UriText uriText:
                    sb.Append($"[{uriText.Content}]({uriText.Content})");
                    break;
                case AtEveryone:
                    sb.Append(QMarkdownHelper.AtEveryone());
                    break;
                case At at:
                    sb.Append(entityType == "groups"
                        ? QMarkdownHelper.AtUser(at.UserId)
                        : (string.IsNullOrWhiteSpace(at.DisplayName) ? $"@{at.UserId}" : $"@{at.DisplayName}"));
                    break;
                case QCommandInput or QCommandEnter:
                    sb.Append(await part.EncodeAsync());
                    break;
                case LinkImage linkImage:
                    sb.Append(QMarkdownHelper.Image(linkImage.Uri, linkImage.FileName, linkImage.Width, linkImage.Height));
                    break;
                case MemoryImage or FileImage:
                {
                    var imageUrl = await resolveImageUrlAsync(part, cancellationToken);
                    int? w = part is MemoryImage mem ? mem.ImageSource.Width : null;
                    int? h = part is MemoryImage memH ? memH.ImageSource.Height : null;
                    sb.Append(QMarkdownHelper.Image(imageUrl, null, w, h));
                    break;
                }
                default:
                    sb.Append(await part.EncodeAsync());
                    break;
            }
        }

        return (sb.ToString(), forceVerify);
    }

    public static async Task<string> BuildPlainTextAsync(IReadOnlyList<IRichMessage> parts)
    {
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            switch (part)
            {
                case Reply or MessageKeyboard or RichCard:
                    break;
                case AtEveryone:
                    sb.Append(QMarkdownHelper.AtEveryone());
                    break;
                case At:
                    break;
                case Markdown md:
                    sb.Append(md.Content);
                    break;
                case Text text:
                    sb.Append(text.Content);
                    break;
                case UriText uriText:
                    sb.Append(uriText.Content);
                    break;
                default:
                    sb.Append(await part.EncodeAsync());
                    break;
            }
        }

        return sb.ToString();
    }
}
