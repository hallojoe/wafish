using Wafish.Runtime;
using Wafish.Dashboard.Infrastructure.Auth;
using Wafish.Plugin.ProxyLog.Models;
using Wafish.Plugin.ProxyLog.Services;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Wafish.Administration;
using Wafish.Dashboard.Infrastructure.I18n;
using Wafish.Dashboard.Modules.Dashboard.Services;
using Wafish.Storage.Sqlite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed partial class AdministrationRegressionSuite
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="name">The name used for administration regression suite.</param>
    /// <param name="action">The action used for administration regression suite.</param>
    private async Task Check(string name, Func<Task> action)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        try
        {
            await action();
            report.Record(name, started);
            Console.WriteLine("PASS: " + name);
        }
        catch (Exception ex)
        {
            report.Record(name, started, ex);
            failures.Add(name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// Starts host and makes it ready for use.
    /// </summary>
    /// <param name="mode">The mode used for administration regression suite.</param>
    /// <param name="enableAi">The enable AI used for administration regression suite.</param>
    /// <param name="environment">The environment used for administration regression suite.</param>
    /// <param name="allowAnonymousLoopback">The allow anonymous loopback used for administration regression suite.</param>
    /// <param name="enableMcp">The enable MCP used for administration regression suite.</param>
    /// <param name="mcpPort">The MCP port used for administration regression suite.</param>
    /// <param name="certificate">The optional certificate for this operation.</param>
    /// <param name="configure">The optional configure for this operation.</param>
    /// <param name="registration">The registration used for administration regression suite.</param>
    private async Task<WebApplication> StartHost(string mode, bool enableAi = false, string environment = "Development", bool allowAnonymousLoopback = false, bool enableMcp = false, int mcpPort = 8090, System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null, Action<IServiceCollection>? configure = null, bool registration = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment, ContentRootPath = path });
        builder.Logging.ClearProviders();
        if (certificate == null)
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }
        else
        {
            builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate));
        });
        }

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:Storage:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(path, "admin.db"), Password = key }.ToString(),
            ["Gateway:Dashboard:RoutePrefix"] = "ops",
            ["Gateway:Dashboard:Locale"] = "fr-FR",
            ["Gateway:Security:ControlPlane:AllowAnonymousLoopback"] = allowAnonymousLoopback.ToString(),
            ["Gateway:Dashboard:Auth:AuthMode"] = mode,
            ["Gateway:Dashboard:Auth:ApiKey"] = key,
            ["Gateway:Dashboard:Auth:JwtPassword"] = key,
            ["Gateway:Dashboard:Auth:JwtUsername"] = "admin",
            ["Gateway:Dashboard:Auth:TwoFactorStatePath"] = Path.Combine(path, "twofactor.json"),
            ["Gateway:Dashboard:Auth:JwtSecret"] = new string('x', 64),
            ["AI:Enabled"] = "true",
            ["AI:McpServer:Enabled"] = "true",
            ["AI:McpServer:Port"] = mcpPort.ToString()
        });
        builder.Services.AddWafishStorage();
        builder.Services.AddWafishRuntime(enableRegistration: registration);
        builder.Services.AddWafishAdministration();
        builder.Services.AddWafishAdministration();
        if (enableAi)
        {
            builder.Services.AddWafishAI();
        }

        if (enableMcp)
        {
            builder.Services.AddWafishMcp();
        }

        configure?.Invoke(builder.Services);
        var app = builder.Build();
        app.MapWafishAdministration();

        try
        {
            await app.StartAsync();
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Handles client administration regression suite.
    /// </summary>
    /// <param name="app">The app used for administration regression suite.</param>
    private static HttpClient Client(WebApplication app) => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
        Timeout = TimeSpan.FromSeconds(15)
    };

    /// <summary>
    /// Reads JSON for the current operation.
    /// </summary>
    /// <param name="response">The HTTP response returned by the remote server.</param>
    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            Require(response.Content.Headers.ContentType?.MediaType == "application/json", "Expected JSON response.");
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }
    }

    /// <summary>
    /// Checks the required conditions for hub.
    /// </summary>
    /// <param name="baseAddress">The base address used for administration regression suite.</param>
    /// <param name="name">The name used for administration regression suite.</param>
    /// <param name="invocation">The invocation used for administration regression suite.</param>
    /// <param name="expected">The expected used for administration regression suite.</param>
    private async Task VerifyHub(Uri baseAddress, string name, string? invocation, string expected)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Api-Key", key);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await socket.ConnectAsync(new UriBuilder(baseAddress) { Scheme = "ws", Path = "/ops/hubs/" + name }.Uri, timeout.Token);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"), WebSocketMessageType.Text, true, timeout.Token);
        if (invocation != null)
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(invocation), WebSocketMessageType.Text, true, timeout.Token);
        }

        var received = new StringBuilder();
        var buffer = new byte[16384];

        while (!received.ToString().Contains(expected, StringComparison.Ordinal))
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
            Require(result.MessageType == WebSocketMessageType.Text, "Hub closed before the expected message.");
            received.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
        }

        Require(!received.ToString().Contains("\"error\"", StringComparison.Ordinal), "Hub returned an error.");
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Check completed", timeout.Token);
    }

    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
