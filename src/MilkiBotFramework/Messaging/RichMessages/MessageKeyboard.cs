namespace MilkiBotFramework.Messaging.RichMessages;

/// <summary>
/// 表示附带在消息底部的交互式内嵌键盘。
/// </summary>
public class MessageKeyboard : IRichMessage
{
    public MessageKeyboard()
    {
    }

    public MessageKeyboard(string templateId) => TemplateId = templateId;

    public MessageKeyboard(params MessageButtonRow[] rows) => Rows.AddRange(rows);

    public string? TemplateId { get; set; }
    public List<MessageButtonRow> Rows { get; } = [];

    public virtual ValueTask<string> EncodeAsync() => ValueTask.FromResult(string.Empty);
    public override string ToString() => "[交互按钮]";
}

/// <summary>
/// 内嵌键盘中的一行按钮。
/// </summary>
public sealed class MessageButtonRow
{
    public MessageButtonRow()
    {
    }

    public MessageButtonRow(params MessageButton[] buttons) => Buttons.AddRange(buttons);

    public List<MessageButton> Buttons { get; } = [];
}

/// <summary>
/// 内嵌键盘按钮定义。
/// </summary>
public sealed class MessageButton
{
    public required string Id { get; set; }
    public required string Label { get; set; }
    public string? VisitedLabel { get; set; }
    public MessageButtonStyle Style { get; set; } = MessageButtonStyle.BlueOutline;
    public MessageButtonActionType ActionType { get; set; } = MessageButtonActionType.Command;
    public string? Data { get; set; }
    public bool Enter { get; set; }
    public bool Reply { get; set; }
    public int? Anchor { get; set; }
    public MessageButtonPermissionType PermissionType { get; set; } = MessageButtonPermissionType.Everyone;
    public List<string>? SpecifyUserIds { get; set; }
    public List<string>? SpecifyRoleIds { get; set; }
    public string? UnsupportTips { get; set; }
    public string? GroupId { get; set; }
    public MessageButtonConfirmModal? ConfirmModal { get; set; }
}

/// <summary>
/// 按钮样式。
/// </summary>
public enum MessageButtonStyle
{
    GrayOutline = 0,
    BlueOutline = 1,
    WhiteRedText = 3,
    BlueFilled = 4
}

/// <summary>
/// 按钮点击行为类型。
/// </summary>
public enum MessageButtonActionType
{
    Link = 0,
    Callback = 1,
    Command = 2
}

/// <summary>
/// 按钮可操作权限类型。
/// </summary>
public enum MessageButtonPermissionType
{
    SpecificUsers = 0,
    Admin = 1,
    Everyone = 2
}

/// <summary>
/// 按钮二次确认弹窗配置。
/// </summary>
public sealed class MessageButtonConfirmModal
{
    public required string Content { get; set; }
    public string? ConfirmText { get; set; }
    public string? CancelText { get; set; }
}
