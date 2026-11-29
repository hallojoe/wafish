using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugin.Media;
using Wafish.Services;

internal static partial class MediaChecks
{
    private const string Path = "/media/catalog/";
    private const string Admin = "/ops/api/media-sources/local";

    public static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Media: routes stream ranges, authorize reads and protect signed links", DeliveryAsync);
        await run("Media: local sources support drafts, activation, conflicts and restart", SourcesAsync);
        await run("Media: controller rollout, gateway rejection and active generation", FleetAsync);
        await run("Media: slow object streaming, replacement, and cancellation", StreamingAsync);
        await ProviderCasesAsync(run);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static Task<RedirectChecks.Fixture> Start(FakeOrigin origin, bool managed = true, string? directory = null) =>
        RedirectChecks.Fixture.Start(services =>
        {
            services.AddWafishMedia();
            services.AddSingleton<IMediaProvider>(origin);
        }, directory: directory, settings: settings => settings.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:Media:AllowManagedSources"] = managed.ToString(),
            ["Gateway:Media:Profiles:approved:Provider"] = "fake",
            ["Gateway:Media:Profiles:approved:RootPrefix"] = "root",
            ["Gateway:Media:Sources:0:Name"] = "catalog",
            ["Gateway:Media:Sources:0:Profile"] = "approved"
        }));

    private static async Task Bind(RedirectChecks.Fixture fixture, string name, string prefix, string source, string delivery = "stream")
    {
        var config = fixture.App.Services.GetRequiredService<IDynamicYarpConfigService>();
        var result = await config.TryAddRouteConfig(new() { RouteId = name, Match = new() { Path = prefix + "{**key}" } });
        Check(result.Success, result.Message);
        await fixture.WaitRoute(name);
        await fixture.Bind(name, "media", System.Text.Json.JsonSerializer.Serialize(new { source, delivery }));
    }

    private static async Task DeliveryAsync()
    {
        var origin = new FakeOrigin();
        await using var fixture = await Start(origin);
        await Bind(fixture, "photos", Path, "catalog");
        var url = Path + "winter/caf%C3%A9%20one";
        using var first = await fixture.Client.GetAsync(url);
        Check(first.IsSuccessStatusCode && await first.Content.ReadAsStringAsync() == FakeOrigin.Text, "Media read failed: " + first.StatusCode);
        Check(origin.Key == "root/winter/café one", "Incorrect object key: " + origin.Key);
        using var range = new HttpRequestMessage(HttpMethod.Get, url);
        range.Headers.Range = new(2, 5);
        using var partial = await fixture.Client.SendAsync(range);
        Check(partial.StatusCode == HttpStatusCode.PartialContent && await partial.Content.ReadAsStringAsync() == "2345", "Range mismatch.");
        Check(origin.Offset == 2 && origin.Count == 4, "Origin fetched the wrong byte range.");
        var reads = origin.Reads;
        using var head = await fixture.Client.SendAsync(new(HttpMethod.Head, url));
        using var unchanged = new HttpRequestMessage(HttpMethod.Get, url);
        unchanged.Headers.TryAddWithoutValidation("If-None-Match", "\"v1\"");
        using var cached = await fixture.Client.SendAsync(unchanged);
        using var tooFar = new HttpRequestMessage(HttpMethod.Get, url);
        tooFar.Headers.Range = new(1000, null);
        using var beyond = await fixture.Client.SendAsync(tooFar);
        Check(head.Content.Headers.ContentLength == FakeOrigin.Text.Length && cached.StatusCode == HttpStatusCode.NotModified &&
            beyond.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && reads == origin.Reads, "Metadata-only request opened the object.");
        using var missing = await fixture.Client.GetAsync(Path + "missing");
        Check(missing.StatusCode == HttpStatusCode.NotFound, "Missing object response.");
        using var empty = await fixture.Client.GetAsync(Path + "empty");
        Check(empty.IsSuccessStatusCode && empty.Content.Headers.ContentLength == 0 && reads == origin.Reads, "Empty object read failed.");
        await Bind(fixture, "links", "/links/", "catalog", "redirect");
        await fixture.Bind("links", "proxy-log", """{"captureResponseHeaders":true}""");
        using var signed = await fixture.Client.SendAsync(new(HttpMethod.Head, "/links/item"));
        Check((int)signed.StatusCode == 307 && signed.Headers.Location?.Host == "storage.test" &&
            signed.Headers.CacheControl?.NoStore == true && origin.Method == "HEAD", "Invalid signed redirect.");
        var logs = fixture.App.Services.GetRequiredService<Wafish.Plugin.ProxyLog.Services.IProxyLogStore>().GetRecent().Entries;
        Check(logs.Any(e => e.RouteId == "links") && !System.Text.Json.JsonSerializer.Serialize(logs).Contains("sig=example"),
            "The signed URL appeared in proxy logs.");
        using var write = await fixture.Client.PostAsync("/links/item", null);
        Check((int)write.StatusCode == 405, "A read-only route accepted a write.");
        using var noKey = await fixture.Client.GetAsync(Path);
        Check(noKey.StatusCode == HttpStatusCode.NotFound, "An empty key reached storage.");
        await fixture.Bind("links", "route-authorization", """{"allowedScopes":["media.read"]}""");
        var calls = origin.Calls;
        using var denied = await fixture.Client.GetAsync("/links/item");
        Check((int)denied.StatusCode is 401 or 403 && origin.Calls == calls, "Denied request reached storage.");
        foreach (var key in new[] { "..", "../outside", "a/../b", "bad\\key", "a%2fb", "/bucket" })
        {
            Check(!MediaCatalog.ValidKey(key), "Unsafe key accepted.");
        }
    }

    private static async Task SourcesAsync()
    {
        var origin = new FakeOrigin();
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "media-restart-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var fixture = await Start(origin, directory: directory))
            {
                using var status = await fixture.Client.GetAsync(Admin);
                Check(status.IsSuccessStatusCode && (await status.Content.ReadAsStringAsync()).Contains("hostSources"), "Missing local source status.");
                using var names = await fixture.Client.GetAsync(Admin + "/names");
                Check(names.IsSuccessStatusCode && (await names.Content.ReadAsStringAsync()).Contains("catalog"), "Binding names unavailable.");
                using var duplicate = await fixture.Client.PostAsJsonAsync(Admin + "/validate", new { expectedRevision = 0, sources = new[] { new MediaSource("catalog", "approved") } });
                using var badProfile = await fixture.Client.PostAsJsonAsync(Admin + "/validate", new { expectedRevision = 0, sources = new[] { new MediaSource("files", "unknown") } });
                Check(duplicate.StatusCode == HttpStatusCode.BadRequest && badProfile.StatusCode == HttpStatusCode.BadRequest, "Host ownership validation failed.");
                var edit = new { expectedRevision = 0, sources = new[] { new MediaSource("downloads", "approved", "private") } };
                using var validated = await fixture.Client.PostAsJsonAsync(Admin + "/validate", edit);
                Check(validated.IsSuccessStatusCode, "Draft validation failed.");
                using var saved = await fixture.Client.PostAsJsonAsync(Admin + "/draft", edit);
                using var stale = await fixture.Client.PostAsJsonAsync(Admin + "/draft", edit);
                Check(saved.IsSuccessStatusCode && stale.StatusCode == HttpStatusCode.Conflict, "Draft concurrency failed.");
                using var active = await fixture.Client.PostAsJsonAsync(Admin + "/activate", new { expectedRevision = 1 });
                Check(active.IsSuccessStatusCode, "Activation failed.");
                await Bind(fixture, "photos", Path, "downloads");
                using var read = await fixture.Client.GetAsync(Path + "one");
                Check(read.IsSuccessStatusCode && origin.Key == "root/private/one", "Active source did not serve requests.");
                using var remove = await fixture.Client.PostAsJsonAsync(Admin + "/draft", new { expectedRevision = 2, sources = Array.Empty<MediaSource>() });
                using var rejected = await fixture.Client.PostAsJsonAsync(Admin + "/activate", new { expectedRevision = 3 });
                Check(remove.IsSuccessStatusCode && rejected.StatusCode == HttpStatusCode.BadRequest, "Removed a bound source.");
            }
            await using (var restored = await Start(origin, directory: directory))
            {
                using var read = await restored.Client.GetAsync(Path + "two");
                Check(read.IsSuccessStatusCode && origin.Key == "root/private/two", "Restart lost the previous active revision.");
            }
            await using var locked = await Start(origin, false);
            using var blocked = await locked.Client.PostAsJsonAsync(Admin + "/draft", new { expectedRevision = 0, sources = Array.Empty<MediaSource>() });
            Check(blocked.StatusCode == HttpStatusCode.BadRequest, "Host management flag was ignored.");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private sealed class FakeOrigin : IMediaOrigin, IMediaProvider
    {
        internal const string Text = "0123456789";
        public string Kind => "fake";
        public string Key = "";
        public string Method = "";
        public long Offset, Count;
        public int Calls, Reads;
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IMediaOrigin Connect(IConfigurationSection profile, IConfiguration config) => this;
        public Task<MediaProperties> DescribeAsync(string key, CancellationToken token)
        {
            Calls++;
            Key = key;
            if (key.EndsWith("/missing"))
            {
                throw new MediaOriginException(404);
            }
            return Task.FromResult(new MediaProperties(key.EndsWith("/empty") ? 0 : key.EndsWith("/slow") ? 64 * 1024 * 1024 : Text.Length, "text/plain", "\"v1\"", DateTimeOffset.UnixEpoch));
        }
        public Task<Stream> OpenAsync(string key, string etag, long offset, long count, CancellationToken token)
        {
            Reads++;
            Offset = offset;
            Count = count;
            if (key.EndsWith("/slow"))
            {
                return Task.FromResult<Stream>(new SlowObject(Cancelled));
            }
            return Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(Text.Substring((int)offset, (int)count))));
        }
        public Task<Uri> SignAsync(string key, string method, DateTimeOffset expires, CancellationToken token)
        {
            Calls++;
            Method = method;
            return Task.FromResult(new Uri("https://storage.test/item?sig=example"));
        }
        public void Dispose() { }
    }
}
