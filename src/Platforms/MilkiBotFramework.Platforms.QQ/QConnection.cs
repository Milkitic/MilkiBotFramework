using System.ComponentModel;
using MilkiBotFramework.Platforms.QQ.Connecting;

namespace MilkiBotFramework.Platforms.QQ;

public class QConnection
{
    [Description("事件接入方式（Webhook 或 WebSocket）")]
    public QEventMode Mode { get; set; } = QEventMode.Webhook;

    [Description("WebSocket 事件订阅，按开放平台权限配置")]
    public Intents Intents { get; set; } = Intents.GroupAndC2CEvent | Intents.Interaction;

    [Description("是否为沙箱环境")]
    public bool IsDevelopment { get; set; }
    
    [Description("应用ID")]
    public string? AppId { get; set; }
    
    [Description("Bot密钥")]
    public string? ClientSecret { get; set; }
    
    [Description("Webhook 回调路径或完整 URL，默认 /qq/callback")]
    public string? CallbackPath { get; set; }

    [Description("自定义 API 域名（留空则使用官方默认 api.bot.qq.com / sandbox.api.sgroup.qq.com）")]
    public string? ApiHost { get; set; }
}

/// <summary>QQ 机器人接收事件的方式，发送消息始终使用 OpenAPI。</summary>
public enum QEventMode
{
    Webhook,
    WebSocket
}
