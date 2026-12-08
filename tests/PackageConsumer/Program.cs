using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Wafish.Runtime;
using Wafish.Storage.Sqlite;
using Wafish.Storage;
using Wafish.Services;
#if S3 || AZUREBLOB
using Wafish.Plugin.Media;
#endif
#if S3
using Wafish.Plugin.Media.S3;
#elif AZUREBLOB
using Wafish.Plugin.Media.AzureBlob;
#endif
#if MESSAGING
using Wafish.Messaging;
using Wafish.Messaging.Administration;
#endif
#if ADMIN || UI || MESSAGING
using Wafish.Administration;
#endif
#if UI
using Wafish.ReactUi;
#endif

var directory = Path.Combine(Path.GetTempPath(), "wafish-consumer-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
var password = Guid.NewGuid().ToString("N");
try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory, EnvironmentName = "Development" });
    builder.Logging.ClearProviders();
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Gateway:Storage:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "gateway.db"), Password = password }.ToString(),
        ["Gateway:Dashboard:Auth:AuthMode"] = "ApiKey",
        ["Gateway:Dashboard:Auth:ApiKey"] = password,
        ["Gateway:Dashboard:RoutePrefix"] = "manage"
    });
    builder.Services.AddWafishStorage().AddWafishRuntime();
#if S3
    builder.Services.AddWafishMedia().AddWafishS3Media();
#elif AZUREBLOB
    builder.Services.AddWafishMedia().AddWafishAzureBlobMedia();
#endif
#if UI
    builder.Services.AddWafishReactUi();
#elif MESSAGING
    builder.Configuration["Gateway:Dashboard:Auth:Permissions:0"] = "Read";
    builder.Configuration["Gateway:Messaging:Websites:sample:Origin"] = "https://sample.example.test";
    builder.Services.AddWafishMessaging().AddWafishAdministration();
#elif ADMIN
    builder.Services.AddWafishAdministration();
#endif
    await using var app = builder.Build();
    app.Urls.Add("http://127.0.0.1:0");
    app.UseWafishRuntime();
    app.MapWafishProxy();
#if ADMIN || UI || MESSAGING
    app.MapWafishAdministration();
#if MESSAGING
    app.MapWafishMessaging();
    app.MapWafishMessagingAdministration();
#endif
#endif
#if UI
    app.MapWafishReactUi();
#endif
    await app.StartAsync();

    try
    {
        var config = app.Services.GetRequiredService<IDynamicYarpConfigService>();
        if (config.GetRoutes().Count != 0)
            throw new Exception("Unexpected routes");

        var plugins = app.Services.GetRequiredService<Wafish.Plugins.IGatewayPluginManager>();
        if (!plugins.GetAllManifests().Any(m => m.Id == "response-cache"))
            throw new Exception("Plugin composition failed");
        if (!plugins.GetAllManifests().Any(m => m.Id == "redirect"))
            throw new Exception("Redirect plugin is missing");

        var redirect = Wafish.Plugin.Redirect.RedirectEvaluator.Compile(new() { Target = "/new" },
            new Yarp.ReverseProxy.Configuration.RouteConfig { RouteId = "redirect-consumer", Match = new() { Path = "/old" } });
        var request = new DefaultHttpContext().Request;
        request.Scheme = "https";
        request.Host = new HostString("example.com");
        request.Path = "/old";
        if (Wafish.Plugin.Redirect.RedirectEvaluator.Evaluate(redirect, request).Location != "/new")
            throw new Exception("Packaged redirect evaluation failed");

        var factory = app.Services.GetRequiredService<SqliteConnectionFactory>();
        await using var connection = factory.CreateConnection();
        await connection.OpenAsync();
        await using var query = connection.CreateCommand();
        query.CommandText = "SELECT sqlite3mc_version()";
        if (string.IsNullOrEmpty(Convert.ToString(await query.ExecuteScalarAsync())))
            throw new Exception("Native encryption provider missing");
        await using (var reopened = new SqliteConnection(new SqliteConnectionStringBuilder(connection.ConnectionString) { Pooling = false }.ToString()))
        {
            await reopened.OpenAsync();
            await using var read = reopened.CreateCommand();
            read.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            if (Convert.ToInt64(await read.ExecuteScalarAsync()) == 0)
                throw new Exception("Encrypted database did not reopen");
        }
        var rejected = false;

        try
        {
            await using var wrongKey = new SqliteConnection(new SqliteConnectionStringBuilder(connection.ConnectionString) { Password = "wrong-key", Pooling = false }.ToString());
            await wrongKey.OpenAsync();
            await using var read = wrongKey.CreateCommand();
            read.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            await read.ExecuteScalarAsync();
        }
        catch (SqliteException)
        {
            rejected = true;
        }

        if (!rejected)
            throw new Exception("Encrypted database accepted a wrong key");

        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
#if UI
        var html = await client.GetStringAsync("/console");
        var asset = System.Text.RegularExpressions.Regex.Match(html, "src=\"\\./(assets/[^\"]+)\"").Groups[1].Value;
        if (asset.Length == 0 || !(await client.GetAsync("/console/" + asset)).IsSuccessStatusCode)
            throw new Exception("Embedded asset missing");
#endif
#if ADMIN || UI || MESSAGING
        using var denied = await client.GetAsync("/manage/api/routes");
        if (denied.StatusCode != System.Net.HttpStatusCode.Unauthorized)
            throw new Exception("Administration authentication failed");

        client.DefaultRequestHeaders.Add("X-Api-Key", password);
        using var allowed = await client.GetAsync("/manage/api/routes");
        if (!allowed.IsSuccessStatusCode)
            throw new Exception("Administration API unavailable: " + allowed.StatusCode);
#if MESSAGING
        using var sites = await client.GetAsync("/manage/api/messaging/websites");
        if (!sites.IsSuccessStatusCode || !(await sites.Content.ReadAsStringAsync()).Contains("sample"))
            throw new Exception("Optional messaging administration unavailable");
        using var contacts = await client.GetAsync("/manage/api/messaging/sample/records/contacts");
        using var write = await client.PostAsJsonAsync("/manage/api/messaging/sample/lists", new { name = "news", title = "News" });
        if (!contacts.IsSuccessStatusCode || write.StatusCode != System.Net.HttpStatusCode.Forbidden)
            throw new Exception("Read-only messaging permission failed");
#endif
#else
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "Besitos.dll")) || File.Exists(Path.Combine(AppContext.BaseDirectory, "MailKit.dll")))
            throw new Exception("Unregistered package profile carries messaging transport dependencies");
        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name is "Wafish.Administration" or "Wafish.ReactUi")) throw new Exception("Runtime loaded presentation packages");
#endif
        Console.WriteLine("PASS: isolated package host, plugin composition, native encryption, and selected endpoints");
    }
    finally
    {
        await app.StopAsync();
    }
}
finally
{
    SqliteConnection.ClearAllPools();
    Directory.Delete(directory, true);
}
