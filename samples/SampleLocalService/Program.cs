using Wafish.Extensions;
using SampleLocalService;
using SampleLocalService.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
if (builder.Configuration.GetValue<bool>("Sample:Orchestrated"))
{
    var port = builder.Configuration.GetValue<int>("BACKEND_HTTP_PORT");
    if (port <= 0)
    {
        throw new InvalidOperationException("Aspire must assign a backend HTTP port.");
    }

    builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
}
else
{
    builder.UseYarpKestrelAutoConfig();
}
// Client: one-liner — auto-register on startup, auto-unregister on shutdown
// Minimal config: just GatewayUrl in code or appsettings.json
var identity = SampleInstanceIdentity.Resolve(builder.Configuration);
builder.Services.AddSingleton(identity);
builder.Services.AddWafishClient(options => options.InstanceId = identity.Value);

// Or with code override (higher priority than config file):
// builder.Services.AddWafishClient(options =>
// {
//     options.GatewayUrl = "http://192.168.1.100:5000";
//     options.MatchPath = "/api/my-service/{**catch-all}";
//     options.Order = 50;
// });

// Your business services
builder.Services.AddControllers();
builder.Services.AddSampleOrders();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRouting();
if (builder.Configuration.GetValue<bool>("Sample:NativeDirectFixture"))
{
    if (!app.Environment.IsDevelopment() || !builder.Configuration.GetValue<bool>("Sample:Orchestrated") ||
        builder.Configuration.GetValue<bool>("Gateway:Registration:Enabled"))
    {
        throw new InvalidOperationException("The native direct fixture is development-only and cannot register with Wafish.");
    }

    app.Use(async (context, next) =>
    {
        if (!HttpMethods.IsGet(context.Request.Method) ||
            context.Request.Path.Value is not ("/health" or "/api/local-service/instance"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await next(context);
    });
}
app.Use(async (context, next) =>
{
    identity.Apply(context);
    await next(context);
});
app.MapControllers();
if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Sample:Orchestrated"))
{
    app.MapOpenApi();
}

app.MapDefaultEndpoints();
app.MapGet("/api/local-service/instance", (SampleInstanceIdentity instance) =>
{
    return Results.Ok(new { instance = instance.Value, traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() });
});

Console.WriteLine("╔══════════════════════════════════════════════════╗");
Console.WriteLine("║  Local service is running                        ║");
Console.WriteLine("║  Flow: client → gateway middleware → YARP → svc  ║");
Console.WriteLine("╚══════════════════════════════════════════════════╝");

await app.RunAsync();
