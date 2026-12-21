using System.Net;
using Sts2LanConnect.Scripts;

namespace Sts2LanConnect.Tests.Lobby.Chat;

public class LanConnectServerPickerStreamingTests
{
    private sealed class Handler(Func<string, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => respond(request.RequestUri!.AbsolutePath).WaitAsync(ct);
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task First_result_is_visible_before_other_requests_finish(bool pingFirst)
    {
        var health = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metrics = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calibration = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        using var client = new HttpClient(new Handler(async path =>
        {
            if (path == "/peers/health")
            {
                await (Interlocked.Increment(ref count) == 1 ? health : calibration).Task;
                return Json("""{"displayName":"Health"}""");
            }
            await metrics.Task;
            return Json("""{"rooms":7,"displayName":"Metrics","serviceVersion":"0.6.4","modSyncProtocolVersion":1}""");
        }));
        var entry = new ServerListEntry { Address = "https://example.test" };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var task = LanConnectServerListBootstrap.EnrichAsync(entry, client, timeout.Token, e =>
        {
            first.TrySetResult();
            if (e.Rooms.HasValue && e.PingMs.HasValue) both.TrySetResult();
        });
        (pingFirst ? health : metrics).SetResult();
        await first.Task.WaitAsync(timeout.Token);
        Assert.Equal(pingFirst ? "Health" : "Metrics", entry.DisplayName);
        Assert.Equal(pingFirst, entry.PingMs.HasValue);
        Assert.Equal(!pingFirst, entry.Rooms.HasValue);
        (pingFirst ? metrics : health).SetResult();
        await both.Task.WaitAsync(timeout.Token);
        Assert.False(task.IsCompleted);
        calibration.SetResult();
        await task.WaitAsync(timeout.Token);
        Assert.Equal("Metrics", entry.DisplayName);
        Assert.Equal(7, entry.Rooms);
        Assert.True(entry.Enriched);
    }

    [Fact]
    public async Task Legacy_version_and_ping_share_first_probe()
    {
        int probes = 0;
        using var client = new HttpClient(new Handler(path =>
        {
            if (path != "/probe") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            Interlocked.Increment(ref probes);
            return Task.FromResult(Json("""{"ok":true}"""));
        }));
        var entry = new ServerListEntry { Address = "https://legacy.test" };
        await LanConnectServerListBootstrap.EnrichAsync(entry, client, default, null);
        Assert.Equal(2, probes);
        Assert.NotNull(entry.PingMs);
    }
}
