using System.Security.Claims;
using Meetup.Services;
using Microsoft.Extensions.FileProviders;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var role = builder.Configuration["Role"] ?? "api";
builder.AddServiceDefaults();
builder.Services.AddProblemDetails();
if (role != "site")
{
    builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("meetup")
        ?? throw new InvalidOperationException("Set the meetup database connection.")));
}

if (role == "worker")
{
    builder.Services.AddHttpClient("messaging", client =>
    {
        client.BaseAddress = new Uri(builder.Configuration["MessagingOrigin"]!);
        client.DefaultRequestHeaders.Add("X-Wafish-Client", "booking");
        client.DefaultRequestHeaders.Authorization = new("Bearer", builder.Configuration["MessagingCredential"]);
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    builder.Services.AddHostedService<MessageWorker>();
}
else if (role == "api")
{
    builder.Services.AddSingleton<BookingStore>();
    builder.Services.AddAuthentication("Bearer").AddJwtBearer(options =>
    {
        var issuer = builder.Configuration["Issuer"]!;
        options.MetadataAddress = issuer + "/token-metadata";
        options.Audience = "meetup-api";
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidIssuer = issuer;
        options.TokenValidationParameters.ValidAlgorithms = ["RS256"];
        options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
    });
    builder.Services.AddAuthorization(options =>
    {
        foreach (var scope in new[] { "meetup:book", "meetup:host" })
        {
            options.AddPolicy(scope, policy => policy.RequireAuthenticatedUser().RequireClaim("sub").RequireClaim("scope", scope));
        }
    });
}

var app = builder.Build();
app.UseExceptionHandler();
app.MapGet("/ready", () => Results.Ok());
if (role == "site")
{
    var files = new PhysicalFileProvider(builder.Configuration["SitePath"]!);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
}
else if (role == "api")
{
    var store = app.Services.GetRequiredService<BookingStore>();
    await store.ImportAsync(Path.Combine(builder.Configuration["SitePath"]!, "catalog.json"));
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapGet("/api/events", () => store.ListAsync("""
        SELECT id,title,zone,venue,starts,deadline,capacity,seats,waitlist,question,cancelled FROM schedule ORDER BY starts
        """));
    var me = app.MapGroup("/api/me").RequireAuthorization("meetup:book");
    me.MapGet("/", (ClaimsPrincipal user) => store.ListAsync("""
        SELECT event,title,starts,zone,venue,status,cancelled,
          CASE WHEN status='waiting' THEN (SELECT count(*) FROM bookings q
            WHERE q.event=b.event AND q.status='waiting' AND q.ticket<=b.ticket) END AS position
        FROM bookings b JOIN schedule ON id=event WHERE account=$1 ORDER BY starts
        """, user.FindFirstValue("sub")!));
    me.MapPost("/{id}", (string id, Signup signup, ClaimsPrincipal user) => store.BookAsync(id, user.FindFirstValue("sub")!, signup));
    me.MapDelete("/{id}", (string id, ClaimsPrincipal user) => store.LeaveAsync(id, user.FindFirstValue("sub")!));
    var host = app.MapGroup("/api/host").RequireAuthorization("meetup:host");
    const string assignment = "community";
    host.MapGet("/", () => store.ListAsync("SELECT * FROM schedule WHERE host=$1 ORDER BY starts", assignment));
    host.MapGet("/{id}", (string id) => store.ListAsync("""
        SELECT email,answer,status FROM bookings JOIN schedule ON id=event WHERE id=$1 AND host=$2 ORDER BY ticket
        """, id, assignment));
    host.MapPut("/{id}", (string id, EventChange change) => store.UpdateAsync(id, assignment, change));
}
else if (role != "worker")
{
    throw new InvalidOperationException("Unknown meetup role.");
}

await app.RunAsync();
