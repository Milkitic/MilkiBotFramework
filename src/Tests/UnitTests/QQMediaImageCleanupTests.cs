using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MilkiBotFramework.Imaging;
using MilkiBotFramework.Messaging.RichMessages;
using MilkiBotFramework.Platforms.QQ;
using MilkiBotFramework.Platforms.QQ.Connecting;
using MilkiBotFramework.Platforms.QQ.Messaging.RichMessages;
using MilkiBotFramework.Plugining.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace UnitTests;

public class QQMediaImageCleanupTests
{
    [Fact]
    public async Task DefaultDelay_DestroysUploadedImageAfterTenMinutes()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var queue = new QMediaImageCleanupQueue(timeProvider);
        var options = new QQBotOptions();
        Assert.Equal(600, options.RichMessageOptions.MediaImageDeleteDelaySeconds);
        options.RichMessageOptions.ClearMediaImagesOnStartup = false;

        var transport = new FakeQApiTransport();
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"up-1","presigned_url":"https://cos.example.com/up-1"}""");
        transport.EnqueuePutBinary("https://cos.example.com/up-1", HttpStatusCode.OK, "\"etag-1\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img-10m","url":"qqbot-media://image/v1/10m","ttl":7776000}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, """{"id":"sent-1"}""");
        transport.EnqueueDelete("/v2/media-images/img-10m/delete", HttpStatusCode.OK, "{}");

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            using var image = new Image<Rgba32>(2, 2);
            await api.SendGroupMessageAsync("g-1", new RichMessage(new Markdown("图:"), new MemoryImage(image, ImageType.Png)));

            Assert.Equal(1, queue.PendingCount);
            Assert.True(queue.IsScheduled("img-10m"));
            Assert.DoesNotContain(transport.Requests, r => r.Method == "DELETE");

            // At 9m59s, still not deleted
            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(599));
            await Task.Delay(50);
            Assert.DoesNotContain(transport.Requests, r => r.Method == "DELETE");
            Assert.Equal(1, queue.PendingCount);

            // At 10m00s, deleted
            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await WaitUntilAsync(() => transport.Requests.Any(r => r.Method == "DELETE"));

            Assert.Contains(transport.Requests,
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/img-10m/delete", StringComparison.Ordinal));
            Assert.Equal(0, queue.PendingCount);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task FailedMarkdownSend_SchedulesImmediateCleanup()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var queue = new QMediaImageCleanupQueue(timeProvider);
        var options = new QQBotOptions();
        options.RichMessageOptions.ClearMediaImagesOnStartup = false;

        var transport = new FakeQApiTransport();
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"up-fail","presigned_url":"https://cos.example.com/up-fail"}""");
        transport.EnqueuePutBinary("https://cos.example.com/up-fail", HttpStatusCode.OK, "\"etag-fail\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img-fail","url":"qqbot-media://image/v1/fail","ttl":7776000}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.InternalServerError,
            """{"err_code":50001,"message":"send failed"}""");
        transport.EnqueueDelete("/v2/media-images/img-fail/delete", HttpStatusCode.OK, "{}");

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            using var image = new Image<Rgba32>(2, 2);
            await Assert.ThrowsAsync<QApiException>(() =>
                api.SendGroupMessageAsync("g-1", new RichMessage(new Markdown("图:"), new MemoryImage(image, ImageType.Png))));

            await WaitUntilAsync(() => transport.Requests.Any(r => r.Method == "DELETE"));
            Assert.Contains(transport.Requests,
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/img-fail/delete", StringComparison.Ordinal));
            Assert.Equal(0, queue.PendingCount);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"err_code":50000,"message":"boom"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"err_code":40035008,"message":"image not found"}""")]
    public async Task ImmediateDeleteWithoutQueue_DoesNotFailSendWhenDeleteFails(HttpStatusCode deleteStatus, string deleteBody)
    {
        var options = new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions
            {
                MediaImageDeleteDelaySeconds = 0
            }
        };

        var transport = new FakeQApiTransport();
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"up-0","presigned_url":"https://cos.example.com/up-0"}""");
        transport.EnqueuePutBinary("https://cos.example.com/up-0", HttpStatusCode.OK, "\"etag-0\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img-0","url":"qqbot-media://image/v1/0","ttl":7776000}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, """{"id":"sent-0"}""");
        transport.EnqueueDelete("/v2/media-images/img-0/delete", deleteStatus, deleteBody);

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: null);
        using var image = new Image<Rgba32>(2, 2);

        var result = await api.SendGroupMessageAsync("g-1", new RichMessage(new Markdown("图:"), new MemoryImage(image, ImageType.Png)));

        Assert.Contains("sent-0", result);
        Assert.Contains(transport.Requests,
            r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/img-0/delete", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EphemeralMode_UploadsIdenticalImagesSeparatelyAndSchedulesBoth()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var queue = new QMediaImageCleanupQueue(timeProvider);
        var options = new QQBotOptions();
        var transport = new FakeQApiTransport();

        for (var i = 1; i <= 2; i++)
        {
            transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
                $$"""{"upload_id":"up-{{i}}","presigned_url":"https://cos.example.com/up-{{i}}"}""");
            transport.EnqueuePutBinary($"https://cos.example.com/up-{i}", HttpStatusCode.OK, $"\"etag-{i}\"", "");
            transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
                $$"""{"image_id":"img-{{i}}","url":"qqbot-media://image/v1/{{i}}","ttl":7776000}""");
            transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, $$"""{"id":"sent-{{i}}"}""");
        }

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        using var image = new Image<Rgba32>(2, 2);
        var rich = new RichMessage(new Markdown("图:"), new MemoryImage(image, ImageType.Png));

        await api.SendGroupMessageAsync("g-1", rich);
        await api.SendGroupMessageAsync("g-1", rich);

        Assert.Equal(2, transport.Requests.Count(r => r.Url.EndsWith("/v2/media-images/prepare", StringComparison.Ordinal)));
        Assert.Equal(2, queue.PendingCount);
        Assert.True(queue.IsScheduled("img-1"));
        Assert.True(queue.IsScheduled("img-2"));
    }

    [Fact]
    public async Task StartupCleanup_PaginatesDeletesExpiredToleratesErrorsSkipsScheduledAndSchedulesRecent()
    {
        var now = new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
        var nowUnix = now.ToUnixTimeSeconds();
        var timeProvider = new ManualTimeProvider(now);
        var queue = new QMediaImageCleanupQueue(timeProvider);
        queue.ScheduleDelete("keep-scheduled", TimeSpan.FromMinutes(10));

        var options = new QQBotOptions();
        var transport = new FakeQApiTransport();
        transport.EnqueueGet("/v2/media-images", HttpStatusCode.OK,
            $$"""{"images":[{"image_id":"old-1","url":"qqbot-media://1","created_at":{{nowUnix - 900}}},{"image_id":"gone-1","url":"qqbot-media://2","created_at":{{nowUnix - 600}}}],"next_cursor":"page-2","total":6}""");
        transport.EnqueueGet("/v2/media-images", HttpStatusCode.OK,
            $$"""{"images":[{"image_id":"fail-1","url":"qqbot-media://3","created_at":{{nowUnix - 700}}},{"image_id":"keep-scheduled","url":"qqbot-media://4","created_at":{{nowUnix - 800}}},{"image_id":"old-2","url":"qqbot-media://5","created_at":{{nowUnix - 601}}},{"image_id":"recent-1","url":"qqbot-media://6","created_at":{{nowUnix - 120}}}],"next_cursor":"","total":6}""");
        transport.EnqueueDelete("/v2/media-images/old-1/delete", HttpStatusCode.OK, "{}");
        transport.EnqueueDelete("/v2/media-images/gone-1/delete", HttpStatusCode.NotFound,
            """{"err_code":40035008,"message":"not found"}""");
        transport.EnqueueDelete("/v2/media-images/fail-1/delete", HttpStatusCode.InternalServerError,
            """{"err_code":50000,"message":"temporary"}""");
        transport.EnqueueDelete("/v2/media-images/old-2/delete", HttpStatusCode.OK, "{}");
        transport.EnqueueDelete("/v2/media-images/recent-1/delete", HttpStatusCode.OK, "{}");

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => transport.Requests.Count(r => r.Method == "DELETE") == 4);

            Assert.Equal(2, transport.Requests.Count(r => r.Method == "GET"));
            Assert.DoesNotContain(transport.Requests,
                r => r.Method == "DELETE" && r.Url.Contains("keep-scheduled", StringComparison.Ordinal));
            Assert.DoesNotContain(transport.Requests,
                r => r.Method == "DELETE" && r.Url.Contains("recent-1", StringComparison.Ordinal));
            Assert.True(queue.IsScheduled("keep-scheduled"));
            Assert.True(queue.IsScheduled("recent-1"));
            Assert.Contains(transport.Requests,
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/old-1/delete", StringComparison.Ordinal));
            Assert.Contains(transport.Requests,
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/old-2/delete", StringComparison.Ordinal));

            // recent-1 was created 120s ago, so it should be deleted 480s later
            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(479));
            await Task.Delay(50);
            Assert.DoesNotContain(transport.Requests,
                r => r.Method == "DELETE" && r.Url.Contains("recent-1", StringComparison.Ordinal));

            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await WaitUntilAsync(() => transport.Requests.Any(
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/recent-1/delete", StringComparison.Ordinal)));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StartupCleanup_ZeroDelayDeletesAllRegardlessOfAge()
    {
        var now = new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
        var nowUnix = now.ToUnixTimeSeconds();
        var options = new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions
            {
                MediaImageDeleteDelaySeconds = 0
            }
        };
        var queue = new QMediaImageCleanupQueue(new ManualTimeProvider(now));
        var transport = new FakeQApiTransport();
        transport.EnqueueGet("/v2/media-images", HttpStatusCode.OK,
            $$"""{"images":[{"image_id":"fresh-1","url":"qqbot-media://1","created_at":{{nowUnix - 5}}},{"image_id":"old-1","url":"qqbot-media://2","created_at":{{nowUnix - 900}}}],"next_cursor":"","total":2}""");
        transport.EnqueueDelete("/v2/media-images/fresh-1/delete", HttpStatusCode.OK, "{}");
        transport.EnqueueDelete("/v2/media-images/old-1/delete", HttpStatusCode.OK, "{}");

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(() => transport.Requests.Count(r => r.Method == "DELETE") == 2);
            Assert.Contains(transport.Requests,
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/fresh-1/delete", StringComparison.Ordinal));
            Assert.Contains(transport.Requests,
                r => r.Method == "DELETE" && r.Url.EndsWith("/v2/media-images/old-1/delete", StringComparison.Ordinal));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StartupCleanup_NegativeDelayDisablesStartupCleanup()
    {
        var options = new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions
            {
                MediaImageDeleteDelaySeconds = -1,
                ClearMediaImagesOnStartup = true
            }
        };
        var queue = new QMediaImageCleanupQueue();
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await service.StopAsync(CancellationToken.None);

        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task StartupCleanupDisabled_DoesNotQueryMediaImages()
    {
        var options = new QQBotOptions
        {
            RichMessageOptions = new QRichMessageOptions
            {
                ClearMediaImagesOnStartup = false
            }
        };
        var queue = new QMediaImageCleanupQueue();
        var transport = new FakeQApiTransport();
        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await service.StopAsync(CancellationToken.None);

        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task QuotaExceeded40035007_DefaultAutoCleanupTolerates40035008AndCancelsQueue()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var queue = new QMediaImageCleanupQueue(timeProvider);
        queue.ScheduleDelete("old-1", TimeSpan.FromMinutes(5));
        queue.ScheduleDelete("old-2", TimeSpan.FromMinutes(5));

        var options = new QQBotOptions();
        Assert.True(options.RichMessageOptions.AutoCleanupMediaImages);

        var transport = new FakeQApiTransport();
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.BadRequest,
            """{"err_code":40035007,"message":"image quota exceeded"}""");
        transport.EnqueueGet("/v2/media-images", HttpStatusCode.OK,
            """{"images":[{"image_id":"old-2","url":"qqbot-media://2","created_at":200},{"image_id":"old-1","url":"qqbot-media://1","created_at":100}],"next_cursor":"","total":2}""");
        transport.EnqueueDelete("/v2/media-images/old-1/delete", HttpStatusCode.NotFound,
            """{"err_code":40035008,"message":"already deleted"}""");
        transport.EnqueueDelete("/v2/media-images/old-2/delete", HttpStatusCode.OK, "{}");
        transport.EnqueuePost("/v2/media-images/prepare", HttpStatusCode.OK,
            """{"upload_id":"up-retry","presigned_url":"https://cos.example.com/up-retry"}""");
        transport.EnqueuePutBinary("https://cos.example.com/up-retry", HttpStatusCode.OK, "\"etag-retry\"", "");
        transport.EnqueuePost("/v2/media-images/complete", HttpStatusCode.OK,
            """{"image_id":"img-retry","url":"qqbot-media://image/v1/retry","ttl":7776000}""");
        transport.EnqueuePost("/v2/groups/g-1/messages", HttpStatusCode.OK, """{"id":"sent-retry"}""");

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        using var image = new Image<Rgba32>(2, 2);
        await api.SendGroupMessageAsync("g-1", new RichMessage(new Markdown("图:"), new MemoryImage(image, ImageType.Png)));

        Assert.False(queue.IsScheduled("old-1"));
        Assert.False(queue.IsScheduled("old-2"));
        Assert.True(queue.IsScheduled("img-retry"));
    }

    [Fact]
    public async Task ScheduledDelete_RetriesAfterTransientFailure()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));
        var queue = new QMediaImageCleanupQueue(timeProvider);
        var options = new QQBotOptions();
        options.RichMessageOptions.ClearMediaImagesOnStartup = false;

        var transport = new FakeQApiTransport();
        transport.EnqueueDelete("/v2/media-images/img-r/delete", HttpStatusCode.InternalServerError,
            """{"err_code":50000,"message":"temporary"}""");
        transport.EnqueueDelete("/v2/media-images/img-r/delete", HttpStatusCode.OK, "{}");

        var api = new QApi(transport, null, options, mediaImageCleanupQueue: queue);
        var service = new QMediaImageCleanupService(api, queue, options, NullLogger<QMediaImageCleanupService>.Instance);

        queue.ScheduleDelete("img-r", TimeSpan.FromSeconds(5));
        await service.StartAsync(CancellationToken.None);
        try
        {
            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => transport.Requests.Count == 1);
            Assert.True(queue.IsScheduled("img-r"));

            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(29));
            await Task.Delay(50);
            Assert.Single(transport.Requests);

            await timeProvider.WaitForActiveTimerAsync();
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await WaitUntilAsync(() => transport.Requests.Count == 2);
            Assert.Equal(0, queue.PendingCount);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(QEventMode.Webhook)]
    [InlineData(QEventMode.WebSocket)]
    public async Task UseQQ_RegistersQueueAndCleanupServiceWithoutCircularDependency(QEventMode mode)
    {
        var path = Path.GetTempFileName();
        try
        {
            var builder = new QBotBuilder();
            builder.UseOptions<QQBotOptions>(path).GetOptionInstance();
            builder
                .UseUrl("http://127.0.0.1:0")
                .UseQQ(new QConnection { Mode = mode })
                .ConfigureServices(s => s.AddSingleton<IConfiguration<PluginSwitchingConfiguration>>(new TestPluginSwitchingConfiguration()))
                .ConfigureLogger(_ => { });
            var bot = builder.Build();
            await using var app = bot.ServiceProvider.GetRequiredService<WebApplication>();

            var api = bot.ServiceProvider.GetRequiredService<QApi>();
            var queue = bot.ServiceProvider.GetRequiredService<QMediaImageCleanupQueue>();
            var hostedServices = bot.ServiceProvider.GetServices<IHostedService>().ToList();

            Assert.NotNull(api);
            Assert.NotNull(queue);
            Assert.Contains(hostedServices, s => s is QMediaImageCleanupService);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class TestPluginSwitchingConfiguration : IConfiguration<PluginSwitchingConfiguration>
    {
        public PluginSwitchingConfiguration Instance { get; } = new();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                Assert.Fail($"Condition was not met within {timeoutMs}ms.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _lock = new();
        private DateTimeOffset _now;
        private readonly List<ManualTimer> _timers = [];

        public ManualTimeProvider(DateTimeOffset start)
        {
            _now = start;
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return _now;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime, period);
            lock (_lock)
            {
                _timers.Add(timer);
            }

            if (dueTime == TimeSpan.Zero)
            {
                FireTimer(timer);
            }

            return timer;
        }

        public async Task WaitForActiveTimerAsync(int timeoutMs = 5000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                lock (_lock)
                {
                    if (_timers.Any(t => !t.Disposed && t.DueAt.HasValue))
                    {
                        return;
                    }
                }

                if (Environment.TickCount64 >= deadline)
                {
                    Assert.Fail($"No active timer registered within {timeoutMs}ms.");
                }

                await Task.Delay(5);
            }
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> toFire;
            lock (_lock)
            {
                _now += delta;
                toFire = _timers.Where(t => !t.Disposed && t.DueAt.HasValue && t.DueAt.Value <= _now).ToList();
                foreach (var timer in toFire)
                {
                    timer.MarkFired(_now);
                }
            }

            foreach (var timer in toFire)
            {
                FireTimer(timer);
            }
        }

        private static void FireTimer(ManualTimer timer)
        {
            ThreadPool.QueueUserWorkItem(_ => timer.InvokeIfAlive());
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private TimeSpan _period;
            public DateTimeOffset? DueAt { get; private set; }
            public bool Disposed { get; private set; }

            public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                _period = period;
                UpdateDueAt(dueTime);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_owner._lock)
                {
                    if (Disposed) return false;
                    _period = period;
                    UpdateDueAt(dueTime);
                }

                if (dueTime == TimeSpan.Zero)
                {
                    FireTimer(this);
                }

                return true;
            }

            public void MarkFired(DateTimeOffset now)
            {
                if (_period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero)
                {
                    DueAt = null;
                }
                else
                {
                    DueAt = now + _period;
                }
            }

            public void InvokeIfAlive()
            {
                lock (_owner._lock)
                {
                    if (Disposed) return;
                }

                _callback(_state);
            }

            public void Dispose()
            {
                lock (_owner._lock)
                {
                    Disposed = true;
                    DueAt = null;
                    _owner._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }

            private void UpdateDueAt(TimeSpan dueTime)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan
                    ? null
                    : _owner._now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            }
        }
    }
}
