using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Administration.Management;
using Wafish.Plugin.Media;
using Wafish.Runtime.Management;
using Wafish.Storage.Entities;

internal static partial class MediaChecks
{
    private static async Task FleetAsync()
    {
        using var credentials = ControllerChecks.Certificates.Create();
        await using var controller = await ControllerChecks.Fixture.Controller(credentials, settings: c =>
            c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:Media:AllowManagedSources"] = "true",
                ["Gateway:Media:Groups:production:Profiles:0"] = "approved"
            }));
        var fleet = controller.App.Services.GetRequiredService<ControllerService>();
        var admin = controller.App.Services.GetRequiredService<MediaSourceAdministration>();
        var state = await fleet.EnrollAsync(new(0, "one", "production", [credentials.Client.GetCertHashString(HashAlgorithmName.SHA256)], false), "tester");
        state = await fleet.PublishAsync(new(state.Revision, "production", new(1, 1, [], [], []), []), "tester");
        MediaSource[] sources = [new("catalog", "approved", "first")];
        await admin.EditAsync("production", new(0, sources), "tester", true, default);
        await admin.ActivateAsync("production", new(1, state.Revision, ["one"]), "tester", default);
        state = await fleet.ReadAsync();
        _ = await admin.StatusAsync("production", default);
        var config = state.Groups.Single().Revisions.Last().Configuration;
        Check(config.MediaSources!.SequenceEqual(sources), "Controller omitted managed sources.");
        var route = new Yarp.ReverseProxy.Configuration.RouteConfig { RouteId = "media", Match = new() { Path = "/files/{**item}" } };
        var binding = new PluginBindingEntity { Id = "binding", PluginId = "media", Scope = PluginBindingScope.Route,
            ScopeId = "media", Enabled = true, ConfigJson = """{"source":"catalog"}""" };
        state = await fleet.PublishAsync(new(state.Revision, "production", config with { Routes = [route], Bindings = [binding], MediaSources = null }, ["one"]), "tester");
        var revision = state.Groups.Single().Revision;
        try
        {
            await fleet.PublishAsync(new(state.Revision, "production", config with { MediaSources = [] }, ["one"]), "tester");
            throw new InvalidOperationException("Ordinary publication replaced media settings.");
        }
        catch (ArgumentException) { }

        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wafish-media-group-" + Guid.NewGuid().ToString("N"));
        var origin = new FakeOrigin();
        try
        {
            await using var gateway = await ControllerChecks.Fixture.Gateway(credentials, controller.Address, directory, services =>
            {
                services.AddWafishMedia().AddSingleton<IMediaProvider>(origin);
            }, c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:Media:AllowManagedSources"] = "true", ["Gateway:Media:Profiles:approved:Provider"] = "fake"
            }));
            var status = gateway.App.Services.GetRequiredService<ManagedGatewayState>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (status.Report.Active != revision)
            {
                await Task.Delay(50, timeout.Token);
            }
            using var client = new HttpClient { BaseAddress = gateway.Address };
            Check(await client.GetStringAsync("/files/photo") == FakeOrigin.Text && origin.Key == "first/photo", "Gateway lost source mapping.");
            var activator = gateway.App.Services.GetRequiredService<ManagedGatewayActivator>();
            try
            {
                await activator.ApplyAsync(new("production", revision + 1, config with { MediaSources = [new("catalog", "unknown")] }), false, default);
                throw new InvalidOperationException("Gateway accepted an unapproved profile.");
            }
            catch (ArgumentException) { }
            Check(status.Report.Active == revision && await client.GetStringAsync("/files/photo") == FakeOrigin.Text, "Rejection replaced active media.");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
