using System.Net.Http.Json;
using Wafish.Plugin.Media;

internal static partial class MediaChecks
{
    private static async Task StreamingAsync()
    {
        var origin = new FakeOrigin();
        await using var fixture = await Start(origin);
        async Task Publish(long expected, string prefix)
        {
            using var save = await fixture.Client.PostAsJsonAsync(Admin + "/draft", new { expectedRevision = expected, sources = new[] { new MediaSource("files", "approved", prefix) } });
            save.EnsureSuccessStatusCode();
            using var activate = await fixture.Client.PostAsJsonAsync(Admin + "/activate", new { expectedRevision = expected + 1 });
            activate.EnsureSuccessStatusCode();
        }
        await Publish(0, "v1");
        await Bind(fixture, "downloads", "/downloads/", "files");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = new HttpClient(new SocketsHttpHandler { MaxResponseDrainSize = 0 }) { BaseAddress = fixture.Client.BaseAddress };
        using (var download = await client.GetAsync("/downloads/slow", HttpCompletionOption.ResponseHeadersRead, timeout.Token))
        {
            download.EnsureSuccessStatusCode();
            using var stream = await download.Content.ReadAsStreamAsync(timeout.Token);
            var first = new byte[128];
            await stream.ReadExactlyAsync(first, timeout.Token);
            Check(download.Content.Headers.ContentLength == 64 * 1024 * 1024 && origin.Key == "root/v1/slow", "Download did not stream before completion.");
            await Publish(2, "v2");
            Check(await fixture.Client.GetStringAsync("/downloads/other") == FakeOrigin.Text && origin.Key == "root/v2/other",
                "New requests did not pick up the replacement.");
        }
        await origin.Cancelled.Task.WaitAsync(timeout.Token);
    }

    private sealed class SlowObject(TaskCompletionSource cancelled) : MemoryStream
    {
        private bool _sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span.Clear();
                return buffer.Length;
            }
            using var subscription = token.Register(() => cancelled.TrySetResult());
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        }
    }
}
