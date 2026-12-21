using Microsoft.Extensions.DependencyInjection;
using MilkiBotFramework.Platforms.QQ.Connecting;
using MilkiBotFramework.Platforms.QQ.ContactsManaging;
using MilkiBotFramework.Platforms.QQ.Dispatching;
using MilkiBotFramework.Platforms.QQ.Messaging;
using MilkiBotFramework.Platforms.QQ.ObjectStore;
using MilkiBotFramework.Plugining.CommandLine;
using MilkiBotFramework.Plugining.Loading;

namespace MilkiBotFramework.Platforms.QQ;

public static class BotBuilderExtensions
{
    public static TBuilder UseQQ<TBot, TBuilder>(this BotBuilderBase<TBot, TBuilder> builder,
        QConnection? connection = null)
        where TBot : Bot where TBuilder : BotBuilderBase<TBot, TBuilder>
    {
        builder
            .ConfigureServices(k =>
            {
                k.AddScoped(typeof(QMessageContext));
                k.AddSingleton<QMediaImageCleanupQueue>();
                k.AddHostedService<QMediaImageCleanupService>();
            })
            .UseCommandLineAnalyzer<CommandLineAnalyzer>(new DefaultParameterConverter())
            .UseContactsManager<QContactsManager>()
            .UseDispatcher<QDispatcher>()
            .UseMessageApi<QApi>()
            .UseOptions<QQBotOptions>(null)
            .UseRichMessageConverter<QMessageConverter>();

        connection ??= ((QQBotOptions)builder.GetOptionInstance()).Connection;
        if (connection.Mode == QEventMode.WebSocket)
        {
            builder.ConfigureServices(services => services.AddHostedService<QGatewayService>());
        }
        else
        {
            builder.ConfigureServices(services => services.AddSingleton<QApiHttpMiddleware>());
        }

        builder.UseConnector<QApiConnector>(connector => connector.Connection = connection);

        var ossOptions = ((QQBotOptions)builder.GetOptionInstance()).OssOptions;

        builder
            .ConfigureServices(k =>
            {
                if (!ossOptions.IsConfigured())
                {
                    return;
                }

                if (ossOptions.OssType == OssType.MinIO)
                {
                    k.AddSingleton<IObjectStorageProvider, MinIOProvider>();
                }
                else if (ossOptions.OssType == OssType.Qiniu)
                {
                    k.AddSingleton<IObjectStorageProvider, QiniuProvider>();
                }
            });

        return (TBuilder)builder;
    }
}
