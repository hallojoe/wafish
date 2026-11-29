using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Wafish.Plugin.ExternalLogin;
using Wafish.Storage;
using Wafish.Storage.Sqlite;

internal static partial class VisitorAccountChecks
{
    /// <summary>
    /// Handles browser checks.
    /// </summary>
    /// <param name="run">The run used for visitor account.</param>
    private static async Task BrowserChecksAsync(Func<string, Func<Task>, Task> run)
    {
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        foreach (var live in new[] { false, true })
        {
            await run("Visitor accounts: " + (live ? "live" : "static") + " providers enforce consent, cookie binding, linking, and unlinking", async () =>
            {
                await using var browser = await Browser.Create(redis, live);
                using (var anonymous = await browser.Get(VisitorAccountLinking.Page))
                    Check(anonymous.StatusCode == HttpStatusCode.Redirect, "Anonymous account page did not require login.");
                var cookie = await browser.Login("github", VisitorAccountLinking.Page);
                var ticket = await browser.Ticket(cookie);
                var account = ticket.Properties.Items[VisitorAccounts.AccountKey]!;
                var first = (await browser.Accounts.ReadAsync("https://site.test", account))!;
                using (var page = await browser.Get(VisitorAccountLinking.Page, cookie))
                {
                    var html = await page.Content.ReadAsStringAsync();
                    Check(html.Contains("Your account") && html.Contains("Link github-two") && !html.Contains("<button>Unlink") && html.Contains("Link Google"), "Account page actions do not match available methods.");
                    Check(page.Headers.CacheControl?.NoStore == true && !html.Contains("test-secret") && !html.Contains("github-access"), "Account page exposed secrets or allowed caching.");
                }
                using (var csrf = await browser.Form("link", cookie, first.Account.Revision, "github-two", csrf: "bad"))
                    Check(csrf.StatusCode == HttpStatusCode.Forbidden, "Link omitted CSRF validation.");
                using (var consent = await browser.Form("link", cookie, 1, "github-two", consent: false))
                    Check(consent.StatusCode == HttpStatusCode.Forbidden, "Link omitted explicit consent.");
                using (var origin = await browser.Form("link", cookie, 1, "github-two", origin: "https://other.test"))
                    Check(origin.StatusCode == HttpStatusCode.Forbidden, "Link accepted a foreign origin.");
                using (var stale = await browser.Form("link", cookie, 0, "github-two"))
                    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale account revision accepted.");
                using (var unknown = await browser.Form("link", cookie, 1, "missing"))
                    Check(unknown.StatusCode == HttpStatusCode.BadRequest, "Unknown provider accepted.");
                foreach (var invalid in new Action<AuthenticationProperties>[] { p => p.RedirectUri = "https://attacker.test", p => p.Items[".wafish-profile"] = "invalid", p => p.Items[RedisVisitorSessionStore.SiteKey] = "other" })
                {
                    using (var rejected = await browser.BadTicket(invalid))
                        Check(rejected.StatusCode == HttpStatusCode.BadRequest && (!rejected.Headers.TryGetValues("Set-Cookie", out var cookies) || !cookies.Any(c => c.StartsWith("__Host-wafish-visitor-website="))), "Rejected callback issued a visitor session.");
                }

                var missingCookie = await browser.Link(cookie, 1);
                using (var denied = await browser.Callback(missingCookie))
                    Check(denied.StatusCode == HttpStatusCode.Forbidden, "Link callback accepted without the initiating cookie: " + denied.StatusCode);
                var older = await browser.Link(cookie, 1);
                var newer = await browser.Link(cookie, 1);
                using (var denied = await browser.Callback(older, cookie))
                    Check(denied.StatusCode == HttpStatusCode.BadRequest, "Replaced linking intent remained valid.");
                using (var linked = await browser.Callback(newer, cookie))
                {
                    Check(linked.StatusCode == HttpStatusCode.SeeOther, "Verified linking failed: " + linked.StatusCode);
                    Check(!linked.Headers.GetValues("Set-Cookie").Any(c => c.StartsWith("__Host-wafish-visitor-website=") && c.Split(';')[0].Length > "__Host-wafish-visitor-website=".Length), "Link callback silently signed into another identity.");
                }
                using (var replay = await browser.Callback(newer, cookie))
                    Check(replay.StatusCode == HttpStatusCode.BadRequest, "Linking intent replay accepted.");
                Check(!await browser.Authenticated(cookie), "Account change retained an old session.");
                var linkedAccount = (await browser.Accounts.ReadAsync("https://site.test", account))!;
                Check(linkedAccount.Account.Id == account && linkedAccount.Identities.Length == 2 && linkedAccount.Account.Revision == 2, "Link changed account identity or lost a method.");
                var secondCookie = await browser.Login("github-two");
                var secondTicket = await browser.Ticket(secondCookie);
                Check(secondTicket.Properties.Items[VisitorAccounts.AccountKey] == account && !secondTicket.Principal.IsInRole("primary-admin"), "Link changed account subject or combined provider permissions.");
                using (var removed = await browser.Unlink(secondCookie, linkedAccount, linkedAccount.Identities.Single(i => i.Provider == "github")))
                    Check(removed.StatusCode == HttpStatusCode.SeeOther, "Unlink failed.");
                Check(!await browser.Authenticated(secondCookie), "Unlink retained affected sessions.");
                var remaining = (await browser.Accounts.ReadAsync("https://site.test", account))!;
                Check(remaining.Account.Id == account && remaining.Identities.Single().Provider == "github-two", "Unlink changed the remaining account.");
                var current = await browser.Login("github-two");
                using (var last = await browser.Unlink(current, remaining, remaining.Identities.Single()))
                    Check(last.StatusCode == HttpStatusCode.Conflict, "Final login method removed through HTTP.");
                Check(await browser.Authenticated(current), "Rejected final-method unlink revoked the session.");
                var expired = await browser.Link(current, 3);
                browser.Clock.Now += TimeSpan.FromMinutes(6);
                using (var denied = await browser.Callback(expired, current))
                    Check(denied.StatusCode == HttpStatusCode.BadRequest, "Expired linking intent accepted.");
                using (var old = await browser.Form("link", current, 3, "github"))
                    Check(old.StatusCode == HttpStatusCode.Forbidden, "Old authentication allowed account changes.");
                using var oldPage = await browser.Get(VisitorAccountLinking.Page, current);
                Check((await oldPage.Content.ReadAsStringAsync()).Contains("Sign in again before changing"), "Account page omitted recent-authentication guidance.");
            });
        }

        await RealBrowserCheckAsync(run, redis);
        await run("Visitor accounts: conflicts, cancelled proof, and durable recovery after uncertain persistence", async () =>
        {
            await using var browser = await Browser.Create(redis, true);
            var primary = await browser.Login("github");
            var account = (await browser.Ticket(primary)).Properties.Items[VisitorAccounts.AccountKey]!;
            using (var duplicate = await browser.Callback(await browser.Link(primary, 1, "github"), primary))
            {
                var html = await duplicate.Content.ReadAsStringAsync();
                Check(duplicate.StatusCode == HttpStatusCode.Conflict && html.Contains("already linked to your account") && html.Contains("Return to your account"), "Duplicate linking did not explain recovery.");
                Check(duplicate.Content.Headers.ContentType?.MediaType == "text/html" && duplicate.Headers.CacheControl?.NoStore == true, "Linking error lost browser response protections.");
            }
            Check((await browser.Accounts.ReadAsync("https://site.test", account))!.Identities.Length == 1, "Duplicate linking changed account ownership.");
            primary = await browser.Login("github");
            var foreign = await browser.Login("github-two");
            var foreignAccount = (await browser.Ticket(foreign)).Properties.Items[VisitorAccounts.AccountKey]!;
            Check(foreignAccount != account, "Unlinked identities merged automatically.");
            var wrongBrowser = await browser.Link(primary, 1);
            using (var denied = await browser.Callback(wrongBrowser, foreign))
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "A different visitor cookie completed account linking.");
            var challenge = await browser.Link(primary, 1);
            using (var conflict = await browser.Callback(challenge, primary))
                Check(conflict.StatusCode == HttpStatusCode.Conflict, "Identity owned by another account was linked: " + conflict.StatusCode);
            Check((await browser.Accounts.ReadAsync("https://site.test", account))!.Identities.Length == 1, "Conflicting link changed account ownership.");
            primary = await browser.Login("github");
            browser.Secondary.User = "{\"id\":99,\"login\":\"new-identity\"}";
            challenge = await browser.Link(primary, 1);
            using (var denied = await browser.Callback(challenge, primary, denied: true))
                Check(denied.StatusCode == HttpStatusCode.BadRequest, "Denied provider consent linked an account.");
            Check((await browser.Accounts.ReadAsync("https://site.test", account))!.Identities.Length == 1, "Denied proof persisted an identity.");
            challenge = await browser.Link(primary, 1);
            browser.Faults.FailAfterCommit = true;
            var refreshing = (await browser.Sessions.ReadAsync((await browser.Ticket(primary)).Properties.Items[RedisVisitorSessionStore.SessionKey]!))!;
            Check(await browser.Sessions.BeginRefreshAsync(refreshing, "owned-refresh"), "Refresh fixture did not acquire ownership.");
            using (var unavailable = await browser.Callback(challenge, primary))
                Check(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable, "Uncertain persistence reported success.");
            Check(!await browser.Sessions.CompleteRefreshAsync(refreshing, "owned-refresh"), "An uncertain account change allowed refresh completion.");
            Check(!await browser.Authenticated(primary), "Uncertain account mutation allowed session reuse.");
            var recovered = await browser.Login("github");
            Check(await browser.Authenticated(recovered) && (await browser.Ticket(recovered)).Properties.Items[VisitorAccounts.AccountKey] == account, "A fresh login could not recover the committed account change.");
            var snapshot = (await browser.Accounts.ReadAsync("https://site.test", account))!;
            Check(snapshot.Account.Revision == 2 && snapshot.Identities.Length == 2, "Recovery repeated the mutation instead of its receipt.");
        });
    }

    /// <summary>
    /// Provides a controlled clock for clock checks.
    /// </summary>
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        /// <summary>
        /// Returns UTC now for the current operation.
        /// </summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// Reads and writes persisted fault data.
    /// </summary>
    /// <param name="inner">The repository used to access visitor account link data.</param>
    private sealed class FaultRepository(IVisitorAccountLinkRepository inner) : IVisitorAccountLinkRepository
    {
        internal bool FailAfterCommit;

        /// <inheritdoc/>
        public Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken cancellationToken = default) => inner.ReadAsync(site, account, cancellationToken);

        /// <inheritdoc/>
        public async Task<VisitorAccountMutationResult> ApplyAsync(VisitorAccountMutation mutation, CancellationToken cancellationToken = default)
        {
            var result = await inner.ApplyAsync(mutation, cancellationToken);
            if (FailAfterCommit)
            {
                FailAfterCommit = false;
                throw new HttpRequestException("Simulated lost mutation response.");
            }

            return result;
        }
    }

    /// <summary>
    /// Holds the data needed to complete an operation in the visitor account checks.
    /// </summary>
    /// <param name="Provider">The provider included in this challenge.</param>
    /// <param name="State">The state included in this challenge.</param>
    /// <param name="Correlation">The correlation included in this challenge.</param>
    /// <param name="Pkce">The pkce included in this challenge.</param>
    private sealed record Challenge(string Provider, string State, string Correlation, string Pkce);

    /// <summary>
    /// Coordinates browser operations for the test host.
    /// </summary>
    /// <param name="fixture">The fixture included in this browser.</param>
    /// <param name="clock">The clock included in this browser.</param>
    /// <param name="primary">The primary included in this browser.</param>
    /// <param name="secondary">The secondary included in this browser.</param>
    /// <param name="faults">The repository used to access fault data.</param>
    /// <param name="directory">The directory included in this browser.</param>
    private sealed class Browser(RedirectChecks.Fixture fixture, Clock clock, GitHubLoginChecks.GitHubHandler primary, GitHubLoginChecks.GitHubHandler secondary, FaultRepository faults, string directory) : IAsyncDisposable
    {
        internal Clock Clock => clock;
        internal RedisVisitorSessionStore Sessions => fixture.App.Services.GetRequiredService<RedisVisitorSessionStore>();
        internal GitHubLoginChecks.GitHubHandler Secondary => secondary;
        internal FaultRepository Faults => faults;
        internal IVisitorAccountLinkRepository Accounts => faults;

        /// <summary>
        /// Creates browser from the supplied inputs.
        /// </summary>
        /// <param name="redis">The Redis used for browser.</param>
        /// <param name="live">The live used for browser.</param>
        internal static async Task<Browser> Create(string redis, bool live)
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-account-browser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var profile = GitHubLoginChecks.Profile(Path.Combine(directory, "keys"));
            profile.EnableLiveProviders = live;
            profile.Sites[0].EnableAccountLinking = true;
            profile.Sites[0].Providers = [profile.Sites[0].Providers[0], new() { Id = "github-two", Type = "GitHub", ClientIdReference = "GITHUB_CLIENT_ID", ClientSecretReference = "GITHUB_CLIENT_SECRET" },
                new() { Id = "google", DisplayName = "Google", Authority = "https://accounts.google.com", ClientId = "google-test", ClientSecretReference = "GITHUB_CLIENT_SECRET", Scopes = ["openid", "email"] }];
            var clock = new Clock();
            var primary = new GitHubLoginChecks.GitHubHandler { User = "{\"id\":42,\"login\":\"primary\"}" };
            var secondary = new GitHubLoginChecks.GitHubHandler { User = "{\"id\":84,\"login\":\"secondary\"}", Callback = "https://site.test/_wafish/auth/callback/website/github-two" };
            FaultRepository? faults = null;
            var address = 1;
            var fixture = await RedirectChecks.Fixture.Start(directory: directory, trustedForwarding: true, beforeGateway: app => app.Use((context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2." + Interlocked.Increment(ref address));
                return next(context);
            }), configure: services =>
                        {
                            services.AddSingleton<TimeProvider>(clock);
                            services.Replace(ServiceDescriptor.Singleton<IVisitorAccountLinkRepository>(sp => faults = new(new SqliteVisitorAccountLinkRepository(sp.GetRequiredService<SqliteConnectionFactory>()))));
                            services.AddWafishExternalLogin(GitHubLoginChecks.Configuration(profile, redis), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });

                            foreach (var id in new[] { "github", "github-two" })
                            {
                                services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", id), options =>
                                {
                                    options.Backchannel = new HttpClient(id == "github" ? primary : secondary, false);
                                    var create = options.Events.OnCreatingTicket;
                                    options.Events.OnCreatingTicket = async context =>
                                    {
                                        await create(context);
                                        if (id == "github")
                                        {
                                            context.Principal!.Identities.First().AddClaim(new(ClaimTypes.Role, "primary-admin"));
                                        }
                                    };
                                });
                            }
                        });
            fixture.Client.DefaultRequestHeaders.Host = "site.test";
            fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
            _ = fixture.App.Services.GetRequiredService<IVisitorAccountLinkRepository>();
            return new(fixture, clock, primary, secondary, faults!, directory);
        }

        /// <summary>
        /// Returns browser for the current operation.
        /// </summary>
        /// <param name="path">The path used for browser.</param>
        /// <param name="cookie">The optional cookie for this operation.</param>
        internal async Task<HttpResponseMessage> Get(string path, string? cookie = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (cookie != null)
            {
                request.Headers.Add("Cookie", cookie);
            }

            return await fixture.Client.SendAsync(request);
        }

        /// <summary>
        /// Checks the conditions for authenticated browser.
        /// </summary>
        /// <param name="cookie">The cookie used for browser.</param>
        internal async Task<bool> Authenticated(string cookie)
        {
            using var response = await Get("/_wafish/auth/session", cookie);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("authenticated").GetBoolean();
        }

        /// <summary>
        /// Handles csrf browser.
        /// </summary>
        /// <param name="cookie">The cookie used for browser.</param>
        internal async Task<string> Csrf(string cookie)
        {
            using var response = await Get("/_wafish/auth/session", cookie);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("csrfToken").GetString() ?? "";
        }

        /// <summary>
        /// Reads the supplied input as browser.
        /// </summary>
        /// <param name="response">The HTTP response returned by the remote server.</param>
        /// <param name="provider">The provider to parse.</param>
        private static Challenge Parse(HttpResponseMessage response, string provider)
        {
            Check(response.StatusCode == HttpStatusCode.Redirect, "Provider challenge failed: " + response.StatusCode);
            var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
            return new(provider, query["state"].ToString(), string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])), query["code_challenge"].ToString());
        }

        /// <summary>
        /// Handles login browser.
        /// </summary>
        /// <param name="provider">The provider used for browser.</param>
        /// <param name="returnUrl">The optional return URL for this operation.</param>
        internal async Task<string> Login(string provider, string? returnUrl = null)
        {
            using var response = await Get("/_wafish/auth/login/" + provider + (returnUrl == null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl)));
            var challenge = Parse(response, provider);
            using var callback = await Callback(challenge);
            Check(callback.StatusCode == HttpStatusCode.Redirect, "Account login failed: " + callback.StatusCode);
            if (returnUrl != null)
            {
                Check(callback.Headers.Location!.OriginalString == returnUrl, "Account return path was rejected.");
            }

            return callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-wafish-visitor-website=")).Split(';')[0];
        }

        /// <summary>
        /// Handles callback browser.
        /// </summary>
        /// <param name="challenge">The challenge used for browser.</param>
        /// <param name="cookie">The optional cookie for this operation.</param>
        /// <param name="denied">The denied used for browser.</param>
        internal async Task<HttpResponseMessage> Callback(Challenge challenge, string? cookie = null, bool denied = false)
        {
            (challenge.Provider == "github" ? primary : secondary).Challenge = challenge.Pkce;
            return await Get(ExternalLoginCatalog.Callback("website", challenge.Provider) + "?" + (denied ? "error=access_denied" : "code=" + Guid.NewGuid().ToString("N")) + "&state=" + Uri.EscapeDataString(challenge.State),
                challenge.Correlation + (cookie == null ? "" : "; " + cookie));
        }

        /// <summary>
        /// Handles bad ticket.
        /// </summary>
        /// <param name="mutate">The mutate used for browser.</param>
        internal async Task<HttpResponseMessage> BadTicket(Action<AuthenticationProperties> mutate)
        {
            using var challenge = await Get("/_wafish/auth/login/github");
            var parsed = Parse(challenge, "github");
            var options = fixture.App.Services.GetRequiredService<IOptionsMonitor<OAuthOptions>>().Get(ExternalLoginCatalog.OidcScheme("website", "github"));
            var properties = options.StateDataFormat.Unprotect(parsed.State)!;
            mutate(properties);
            return await Callback(parsed with { State = options.StateDataFormat.Protect(properties) });
        }

        /// <summary>
        /// Handles form browser.
        /// </summary>
        /// <param name="action">The action used for browser.</param>
        /// <param name="cookie">The cookie used for browser.</param>
        /// <param name="revision">The revision used for browser.</param>
        /// <param name="provider">The provider used for browser.</param>
        /// <param name="csrf">The optional csrf for this operation.</param>
        /// <param name="consent">The consent used for browser.</param>
        /// <param name="origin">The origin used for browser.</param>
        /// <param name="identity">The optional identity for this operation.</param>
        internal async Task<HttpResponseMessage> Form(string action, string cookie, long revision, string provider, string? csrf = null, bool consent = true, string origin = "https://site.test", VisitorIdentity? identity = null)
        {
            var fields = new Dictionary<string, string> { ["csrfToken"] = csrf ?? await Csrf(cookie), ["revision"] = revision.ToString(CultureInfo.InvariantCulture), ["consent"] = consent ? "yes" : "no" };
            if (identity == null)
            {
                fields["provider"] = provider;
            }
            else
            {
                fields["identity"] = WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(identity));
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, VisitorAccountLinking.Page + "/" + action) { Content = new FormUrlEncodedContent(fields) };
            request.Headers.Add("Cookie", cookie);
            request.Headers.Add("Origin", origin);
            return await fixture.Client.SendAsync(request);
        }

        /// <summary>
        /// Handles link browser.
        /// </summary>
        /// <param name="cookie">The cookie used for browser.</param>
        /// <param name="revision">The revision used for browser.</param>
        /// <param name="provider">The provider used for browser.</param>
        internal async Task<Challenge> Link(string cookie, long revision, string provider = "github-two")
        {
            using var response = await Form("link", cookie, revision, provider);
            return Parse(response, provider);
        }

        /// <summary>
        /// Handles unlink browser.
        /// </summary>
        /// <param name="cookie">The cookie used for browser.</param>
        /// <param name="snapshot">The snapshot used for browser.</param>
        /// <param name="identity">The identity used for browser.</param>
        internal Task<HttpResponseMessage> Unlink(string cookie, VisitorAccountSnapshot snapshot, VisitorIdentity identity) => Form("unlink", cookie, snapshot.Account.Revision, "", identity: identity);

        /// <summary>
        /// Handles ticket browser.
        /// </summary>
        /// <param name="cookie">The cookie used for browser.</param>
        internal async Task<AuthenticationTicket> Ticket(string cookie)
        {
            var options = fixture.App.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(ExternalLoginCatalog.CookieScheme("website"));
            var handle = options.TicketDataFormat.Unprotect(cookie.Split('=', 2)[1])!;
            return (await options.SessionStore!.RetrieveAsync(handle.Principal.FindFirst("Microsoft.AspNetCore.Authentication.Cookies-SessionId")!.Value))!;
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            await fixture.DisposeAsync();
            primary.Dispose();
            secondary.Dispose();
            Directory.Delete(directory, true);
        }
    }
}
