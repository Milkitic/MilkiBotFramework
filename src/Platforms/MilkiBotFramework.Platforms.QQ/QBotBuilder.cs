using MilkiBotFramework.Aspnetcore;

namespace MilkiBotFramework.Platforms.QQ;

/// <summary>兼容已有的 QQ 应用。回调中间件由 UseQQ 注册的连接器提供。</summary>
public class QBotBuilder : AspnetcoreBotBuilder;
