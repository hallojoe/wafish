using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Wafish.Plugin.ExternalLogin;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Administration.Management;
using Wafish.Runtime.Management;
using Wafish.Storage;

/// <summary>
/// Verifies visitor account behavior in the regression runner.
/// </summary>
internal static partial class VisitorAccountChecks
{
    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="condition">The condition that must be true for the check to pass.</param>
    /// <param name="message">The failure message to display when the assertion fails.</param>
    private static void Check(bool condition, string message) => ClaimsTransformChecks.Check(condition, message);

    /// <summary>
    /// Checks that reject.
    /// </summary>
    /// <param name="action">The action used for visitor account.</param>
    private static async Task Reject<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
            throw new Exception("Expected " + typeof(T).Name);
        }
        catch (T)
        {
        }
    }

    /// <summary>
    /// Runs the regression scenarios for visitor account.
    /// </summary>
    /// <param name="run">The run used for visitor account.</param>
    public static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Visitor accounts: identity ownership, last-method protection, CAS, and idempotent recovery", async () =>
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
            builder.Services.AddWafishExternalLogin(GitHubLoginChecks.Configuration(GitHubLoginChecks.Profile(Path.GetTempPath()), "127.0.0.1:1"), builder.Environment);
            await using var optionalHost = builder.Build();
            Check(optionalHost.Services.GetService<IVisitorAccountLinkRepository>() == null, "Optional account storage became mandatory.");
            using var certificates = ControllerChecks.Certificates.Create();
            await using var controller = await ControllerChecks.Fixture.Controller(certificates);
            var resolve = controller.App.Services.GetRequiredService<IVisitorAccountRepository>();
            var accounts = controller.App.Services.GetRequiredService<IVisitorAccountLinkRepository>();
            var primary = new VisitorIdentity("https://site.test", "github", "https://github.com", "42");
            var secondary = primary with { Provider = "microsoft", Issuer = "https://login.example.test", Subject = "same-display-name" };
            var account = await resolve.ResolveAsync(primary);

            VisitorAccountMutation Mutation(VisitorAccountMutationKind kind, long revision, VisitorIdentity identity) => new(Guid.NewGuid().ToString("N"), kind, account.Site, account.Id, revision, identity);
            var final = await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Unlink, 1, primary));
            Check(final.Outcome == VisitorAccountMutationOutcome.LastIdentity, "Final login method was removed.");
            var request = Mutation(VisitorAccountMutationKind.Link, 1, secondary);
            var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => accounts.ApplyAsync(request)));
            Check(outcomes.All(r => r.Outcome == VisitorAccountMutationOutcome.Applied && r.Snapshot!.Account.Revision == 2), "Retried mutation was not idempotent.");
            Check((await resolve.ResolveAsync(secondary)).Id == account.Id, "Linked provider changed the account ID.");
            await Reject<ArgumentException>(() => accounts.ApplyAsync(request with { Identity = secondary with { Subject = "other" } }));
            var taken = primary with { Provider = "google", Subject = "other-owner" };
            var other = await resolve.ResolveAsync(taken);
            Check((await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Link, 2, taken))).Outcome == VisitorAccountMutationOutcome.Conflict, "Accounts were merged implicitly.");
            Check((await resolve.ResolveAsync(taken)).Id == other.Id, "Conflicting identity ownership changed.");
            Check((await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Link, 2, secondary))).Outcome == VisitorAccountMutationOutcome.AlreadyLinked, "Duplicate method changed revision.");
            var changes = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Link, 2, primary with { Subject = "new-" + i }))));
            Check(changes.Count(r => r.Outcome == VisitorAccountMutationOutcome.Applied) == 1, "Concurrent account changes lost revision checks.");
            var removed = await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Unlink, 3, primary));
            Check(removed.Outcome == VisitorAccountMutationOutcome.Applied && removed.Snapshot!.Account.Id == account.Id, "Unlink changed the account subject.");
            Check((await resolve.ResolveAsync(primary)).Id != account.Id, "Unlinked identity retained account ownership.");
            Check(await accounts.ReadAsync("https://other.test", account.Id) == null, "Account read crossed website boundary.");
            await Reject<ArgumentException>(() => accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Link, 4, primary with { Site = "https://other.test" })));
            await Reject<ArgumentException>(() => accounts.ReadAsync("http://site.test", account.Id));
            await Reject<ArgumentException>(() => accounts.ApplyAsync(request with { ExpectedRevision = 0 }));
            await Reject<ArgumentException>(() => accounts.ApplyAsync(request with { Identity = null! }));
            Check((await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Unlink, 4, primary))).Outcome == VisitorAccountMutationOutcome.NotFound, "Unlink accepted another account's identity.");
            var revision = 4L;

            while ((await accounts.ReadAsync(account.Site, account.Id))!.Identities.Length < 16)
                Check((await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Link, revision++, primary with { Subject = "capacity-" + revision }))).Outcome == VisitorAccountMutationOutcome.Applied, "Bounded account creation failed.");

            Check((await accounts.ApplyAsync(Mutation(VisitorAccountMutationKind.Link, revision, primary with { Subject = "overflow" }))).Outcome == VisitorAccountMutationOutcome.Capacity, "Account identity capacity was exceeded.");
            Check((await accounts.ApplyAsync(request with { OperationId = Guid.NewGuid().ToString("N"), Account = Guid.NewGuid().ToString("N") })).Outcome == VisitorAccountMutationOutcome.NotFound, "Unknown account accepted a link.");
        });
        await run("Visitor accounts: managed identity operations require enrollment and website scope", async () =>
        {
            using var certificates = ControllerChecks.Certificates.Create();
            await using var controller = await ControllerChecks.Fixture.Controller(certificates);
            var fleet = controller.App.Services.GetRequiredService<ControllerService>();
            var state = await fleet.EnrollAsync(new(0, "one", "production", [certificates.Client.GetCertHashString(HashAlgorithmName.SHA256)], false), "operator");
            state = await fleet.PublishAsync(new(state.Revision, "production", new(1, 1, [], [], []) { VisitorSites = ["https://site.test"] }, ["one"]), "operator");
            var options = new ManagedGatewayOptions
            {
                Controller = controller.Address,
                GatewayId = "one",
                Group = "production",
                StateDirectory = Path.GetTempPath(),
                ClientCertificate = () => X509CertificateLoader.LoadPkcs12(certificates.Client.Export(X509ContentType.Pfx), null),
                ControllerTrustRoots = [certificates.Root],
                RevocationMode = X509RevocationMode.NoCheck
            };
            var resolve = new ManagedVisitorAccountRepository(options);
            var accounts = new ManagedVisitorAccountLinkRepository(options);
            var identity = new VisitorIdentity("https://site.test", "github", "https://github.com", "42");
            var account = await resolve.ResolveAsync(identity);
            Check((await accounts.ReadAsync(account.Site, account.Id))!.Identities.Single() == identity, "Managed account snapshot changed.");
            var request = new VisitorAccountMutation(Guid.NewGuid().ToString("N"), VisitorAccountMutationKind.Link, account.Site, account.Id, 1, identity with { Subject = "84" });
            Check((await accounts.ApplyAsync(request)).Outcome == VisitorAccountMutationOutcome.Applied, "Managed linking failed.");
            Check((await accounts.ApplyAsync(request)).Snapshot!.Account.Revision == 2, "Managed receipt replay changed revision.");
            Check(await accounts.ReadAsync(account.Site, Guid.NewGuid().ToString("N")) == null, "Unknown account did not return null.");
            await Reject<HttpRequestException>(() => accounts.ReadAsync("https://other.test", account.Id));
            state = await fleet.EnrollAsync(new(state.Revision, "one", "production", [certificates.Client.GetCertHashString(HashAlgorithmName.SHA256)], true), "operator");
            await Reject<HttpRequestException>(() => accounts.ReadAsync(account.Site, account.Id));
            await controller.App.StopAsync();
            await Reject<HttpRequestException>(() => accounts.ApplyAsync(request));
        });
        await BrowserChecksAsync(run);
    }
}
