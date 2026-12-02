using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Wafish.Administration;
using Wafish.Administration.Management;
using Wafish.Dashboard.Infrastructure;
using Wafish.Runtime;
using Wafish.Runtime.Management;
using Wafish.Storage.Sqlite;

var builder = WebApplication.CreateBuilder(args);
var role = builder.Configuration["FleetRole"] ?? throw new InvalidOperationException("Test host requires a fleet role.");
using var ca = X509CertificateLoader.LoadCertificateFromFile("/certs/ca.pem");
builder.Configuration["Gateway:Storage:Sqlite:ConnectionString"] = "Data Source=/state/gateway.db;Pooling=False";
builder.Services.AddWafishStorage();
if (role == "managed")
{
    var id = builder.Configuration["GatewayId"] ?? throw new InvalidOperationException("Test gateway requires an ID.");
    if (id == "east")
    {
        builder.Services.AddAuthorization(options => options.AddPolicy("east-only", policy => policy.RequireAuthenticatedUser()));
    }
    builder.Services.AddWafishManagedGateway(new()
    {
        Controller = new Uri("https://controller:8443/"),
        Group = "production",
        GatewayId = id,
        StateDirectory = "/state",
        ClientCertificate = () => X509CertificateLoader.LoadPkcs12FromFile("/certs/client.pfx", null),
        ControllerTrustRoots = [ca],
        RevocationMode = X509RevocationMode.NoCheck,
        PollInterval = TimeSpan.FromSeconds(1)
    });
    builder.WebHost.UseUrls("http://0.0.0.0:8080");
}
else
{
    var controller = role == "controller";
    builder.WebHost.ConfigureKestrel(server => server.ListenAnyIP(8443, listen => listen.UseHttps(https =>
    {
        https.ServerCertificate = X509CertificateLoader.LoadPkcs12FromFile("/certs/server.pfx", null);
        if (controller)
        {
            https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
            https.ClientCertificateValidation = (certificate, _, _) =>
            {
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
                // The isolated fixture CA issues short-lived certificates without a revocation service.
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(certificate);
            };
        }
    })));
    void Configure(DashboardOptions options)
    {
        options.RoutePrefix = "ops";
        options.Auth.AuthMode = DashboardAuthMode.ApiKey;
        options.Auth.ApiKey = File.ReadAllText("/certs/key");
    }
    if (controller)
    {
        builder.Services.AddWafishController(Configure);
    }
    else
    {
        builder.Services.AddWafishRuntime();
        builder.Services.AddWafishAdministration(Configure);
    }
}
var app = builder.Build();
if (role == "controller")
{
    app.MapWafishController();
}
else
{
    app.UseWafishRuntime();
    if (role == "standalone")
    {
        app.MapWafishAdministration();
    }
    app.MapWafishProxy();
    app.MapHealthChecks("/ready");
}
app.Run();
