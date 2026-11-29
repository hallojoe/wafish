using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;
using Wafish.Plugin.ExternalLogin;

/// <summary>
/// Verifies visitor logout behavior in the regression runner.
/// </summary>
internal static class VisitorLogoutChecks
{
    private const string Issuer = "https://identity.test/realms/test";
    private const string Event = "http://schemas.openid.net/event/backchannel-logout";

    /// <summary>
    /// Fails this regression check when the expected condition is false.
    /// </summary>
    /// <param name="value">The value used for visitor logout.</param>
    /// <param name="reason">The reason used for visitor logout.</param>
    private static void Check(bool value, string reason) => ClaimsTransformChecks.Check(value, reason);

    /// <summary>
    /// Handles payload visitor logout.
    /// </summary>
    /// <param name="subject">The subject used for visitor logout.</param>
    /// <param name="sid">The sid used for visitor logout.</param>
    private static Dictionary<string, object?> Payload(string? subject = "visitor", string? sid = "sso-one")
    {
        var value = new Dictionary<string, object?>
        {
            ["iss"] = Issuer,
            ["aud"] = "gateway",
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["events"] = new Dictionary<string, object> { [Event] = new { } }
        };
        if (subject != null)
        {
            value["sub"] = subject;
        }

        if (sid != null)
        {
            value["sid"] = sid;
        }

        return value;
    }

    /// <summary>
    /// Handles token visitor logout.
    /// </summary>
    /// <param name="key">The key used for visitor logout.</param>
    /// <param name="payload">The payload used for visitor logout.</param>
    /// <param name="rawPayload">The optional raw payload for this operation.</param>
    /// <param name="algorithm">The algorithm used for visitor logout.</param>
    /// <param name="tokenType">The token type used for visitor logout.</param>
    private static string Token(RSA key, Dictionary<string, object?> payload, string? rawPayload = null, string algorithm = "RS256", string tokenType = "logout+jwt")
    {
        var header = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = algorithm, kid = "logout", typ = tokenType }));
        var body = Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(rawPayload ?? JsonSerializer.Serialize(payload)));
        var input = header + "." + body;
        return input + "." + Base64UrlEncoder.Encode(key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    /// <summary>
    /// Handles OIDC visitor logout.
    /// </summary>
    /// <param name="key">The key used for visitor logout.</param>
    private static OpenIdConnectOptions Oidc(RSA key) => new()
    {
        ClientId = "gateway",
        Configuration = new OpenIdConnectConfiguration
        {
            Issuer = Issuer,
            EndSessionEndpoint = Issuer + "/logout",
            SigningKeys = { new RsaSecurityKey(key) { KeyId = "logout" } }
        }
    };

    /// <summary>
    /// Handles ticket visitor logout.
    /// </summary>
    /// <param name="catalog">The catalog used for visitor logout.</param>
    /// <param name="subject">The subject used for visitor logout.</param>
    /// <param name="sid">The sid used for visitor logout.</param>
    /// <param name="site">The site used for visitor logout.</param>
    /// <param name="provider">The provider used for visitor logout.</param>
    /// <param name="issuer">The issuer used for visitor logout.</param>
    private static AuthenticationTicket Ticket(ExternalLoginCatalog catalog, string subject = "visitor", string? sid = "sso-one", string site = "website", string provider = "local", string issuer = Issuer)
    {
        var ticket = ExternalLoginChecks.Ticket();
        ticket.Properties.Items[RedisVisitorSessionStore.SiteKey] = site;
        ticket.Properties.Items[RedisVisitorSessionStore.ProviderKey] = provider;
        ticket.Properties.Items[".wafish-profile"] = catalog.Stamp(site);
        ticket.Properties.Items[VisitorSessionIdentity.IssuedKey] = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var claims = new List<Claim> { new("sub", subject, ClaimValueTypes.String, issuer), new("iss", issuer), new("name", subject) };
        if (sid != null)
        {
            claims.Add(new("sid", sid));
        }

        return new(new ClaimsPrincipal(new ClaimsIdentity(claims, ExternalLoginCatalog.CookieScheme(site))), ticket.Properties, ExternalLoginCatalog.CookieScheme(site));
    }

    /// <summary>
    /// Handles configuration visitor logout.
    /// </summary>
    /// <param name="options">The options used for visitor logout.</param>
    /// <param name="redis">The Redis used for visitor logout.</param>
    private static IConfiguration Configuration(ExternalLoginOptions options, string redis) => new ConfigurationBuilder().AddJsonStream(
        new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { Gateway = new { ExternalLogin = options }, Secrets = new { Redis = redis, Client = "logout-test-secret" } }))).Build();

    /// <summary>
    /// Runs the regression scenarios for visitor logout.
    /// </summary>
    /// <param name="run">The run used for visitor logout.</param>
    internal static async Task RunAsync(Func<string, Func<Task>, Task> run)
    {
        await run("Visitor logout: signed OIDC messages validate issuer, audience, time, event, nonce, and identity", async () =>
        {
            using var key = RSA.Create(2048);
            var options = Oidc(key);

            foreach (var (subject, sid) in new[] { ("visitor", "sso-one"), ("visitor", (string?)null), ((string?)null, "sso-one") })
            {
                var result = await VisitorLogoutTokenValidator.ValidateAsync(Token(key, Payload(subject, sid)), options, TimeProvider.System, default);
                Check(result.Subject == subject && result.Session == sid && result.Issuer == Issuer, "Valid logout identity changed.");
            }

            foreach (var mutate in new Action<Dictionary<string, object?>>[] {
                p => p["iss"] = "https://attacker.test", p => p["aud"] = "other-client", p => p.Remove("iat"),
                p => p["iat"] = "not-a-number", p => p["iat"] = DateTimeOffset.UtcNow.AddMinutes(-6).ToUnixTimeSeconds(),
                p => p["iat"] = DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds(), p => p.Remove("jti"), p => p["jti"] = "",
                p => p["nonce"] = "login-token", p => p.Remove("events"), p => p["events"] = new { other = new { } },
                p => p["events"] = new Dictionary<string, object> { [Event] = new { extra = true } },
                p =>
{
p.Remove("sub");
p.Remove("sid");
}, p => p["sub"] = 42,
                p => p["sid"] = new string('x', 257), p => p["exp"] = DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeSeconds(), p => p["exp"] = "invalid"
            })
            {
                var payload = Payload();
                mutate(payload);

                try
                {
                    await VisitorLogoutTokenValidator.ValidateAsync(Token(key, payload), options, TimeProvider.System, default);
                    throw new Exception("Invalid logout token accepted.");
                }
                catch (Exception error) when (error is SecurityTokenException or ArgumentException or JsonException or FormatException)
                {
                }
            }

            options.TokenValidationParameters.ValidAlgorithms = ["RS512"];

            try
            {
                await VisitorLogoutTokenValidator.ValidateAsync(Token(key, Payload()), options, TimeProvider.System, default);
                throw new Exception("Configured signing restrictions were ignored.");
            }
            catch (SecurityTokenException)
            {
            }

            options.TokenValidationParameters.ValidAlgorithms = null;
            using var other = RSA.Create(2048);

            foreach (var token in new[] { Token(other, Payload()), Token(key, Payload(), algorithm: "HS256"), Token(key, Payload(), tokenType: "at+jwt"), new string('x', 16385), "invalid.token",
                Token(key, Payload(), JsonSerializer.Serialize(Payload())[..^1] + ",\"sub\":\"duplicate\"}") })
            {
                try
                {
                    await VisitorLogoutTokenValidator.ValidateAsync(token, options, TimeProvider.System, default);
                    throw new Exception("Forged or ambiguous logout token accepted.");
                }
                catch (Exception error) when (error is SecurityTokenException or ArgumentException or JsonException or FormatException)
                {
                }
            }
        });
        await run("Visitor logout: key rotation, unavailable discovery, and cancellation cannot accept unverified messages", async () =>
        {
            using var key = RSA.Create(2048);
            using var stale = RSA.Create(2048);
            var current = Oidc(key).Configuration!;
            var previous = new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { new RsaSecurityKey(stale) { KeyId = "old" } } };
            var discovery = new RotatingDiscovery(previous, current);
            var options = new OpenIdConnectOptions { ClientId = "gateway", ConfigurationManager = discovery };
            var payload = Payload();
            payload["exp"] = DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds();
            await VisitorLogoutTokenValidator.ValidateAsync(Token(key, payload), options, TimeProvider.System, default);
            Check(discovery.Refreshes == 1 && discovery.Reads == 2, "Signing key rotation did not refresh discovery once.");
            options.ConfigurationManager = new RotatingDiscovery(previous, previous);

            try
            {
                await VisitorLogoutTokenValidator.ValidateAsync(Token(key, Payload()), options, TimeProvider.System, default);
                throw new Exception("Unknown signing key accepted.");
            }
            catch (HttpRequestException)
            {
            }

            options.ConfigurationManager = new CancelledDiscovery();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            try
            {
                await VisitorLogoutTokenValidator.ValidateAsync(Token(key, Payload()), options, TimeProvider.System, cancelled.Token);
                throw new Exception("Discovery cancellation ignored.");
            }
            catch (OperationCanceledException)
            {
            }
        });
        await run("Visitor logout: immutable identity tuples validate legacy issuers, subjects, sessions, and timestamps", () =>
        {
            var catalog = new ExternalLoginCatalog(ExternalLoginChecks.Options(Path.GetTempPath()));
            var legacy = ExternalLoginChecks.Ticket();
            legacy.Properties.IssuedUtc = DateTimeOffset.UtcNow;
            var identity = VisitorSessionIdentity.FromTicket(legacy, catalog, TimeProvider.System);
            Check(identity.Issuer == Issuer && identity.ProviderSession == null && identity.Indexes.Length == 1 && !identity.SubjectIndex.Contains("visitor"), "Legacy issuer fallback or private index failed.");
            var claims = new ClaimsIdentity([new("sub", "visitor", ClaimValueTypes.String, "https://tenant.test")], "test");
            var issued = new AuthenticationTicket(new ClaimsPrincipal(claims), legacy.Properties, "test");
            Check(VisitorSessionIdentity.FromTicket(issued, catalog, TimeProvider.System).Issuer == "https://tenant.test", "Validated claim issuer was lost.");
            var github = ExternalLoginChecks.Options(Path.GetTempPath());
            github.Sites[0].Providers[0].Type = "GitHub";
            github.Sites[0].Providers[0].Authority = "";
            github.Sites[0].Providers[0].Scopes = [];
            Check(VisitorSessionIdentity.FromTicket(legacy, new(github), TimeProvider.System).Issuer == "https://github.com", "GitHub issuer fallback failed.");

            foreach (var mutate in new Action<AuthenticationTicket>[] {
                t => t.Properties.Items[RedisVisitorSessionStore.ProviderKey] = "missing",
                t => t.Principal.Identities.First().AddClaim(new("sub", "other")),
                t => t.Principal.Identities.First().RemoveClaim(t.Principal.FindFirst("sub")!),
                t => t.Properties.Items[VisitorSessionIdentity.IssuerKey] = "",
                t => t.Properties.Items[VisitorSessionIdentity.SubjectKey] = "other",
                t => t.Properties.Items[VisitorSessionIdentity.ProviderSessionKey] = new string('s', 257),
                t => t.Properties.Items[VisitorSessionIdentity.IssuedKey] = "invalid",
                t => t.Properties.Items[VisitorSessionIdentity.IssuedKey] = "0"
            })
            {
                var invalid = ExternalLoginChecks.Ticket();
                mutate(invalid);

                try
                {
                    VisitorSessionIdentity.FromTicket(invalid, catalog, TimeProvider.System);
                    throw new Exception("Invalid session identity accepted.");
                }
                catch (InvalidOperationException)
                {
                }
            }

            Check(!VisitorSessionIdentity.Value("bad\nsubject"), "Control characters were accepted in an identity.");
            return Task.CompletedTask;
        });
        await run("Visitor logout: provider opt-in preserves defaults and rejects GitHub backchannel settings", () =>
        {
            var options = ExternalLoginChecks.Options(Path.GetTempPath());
            var before = ExternalLoginCatalog.ProfileStamp(options.Sites[0]);
            var json = JsonSerializer.Serialize(options.Sites[0]);
            Check(!json.Contains("EnableBackchannelLogout") && !json.Contains("EnableProviderLogout"), "Default logout settings changed persisted profiles.");
            options.Sites[0].Providers[0].EnableBackchannelLogout = true;
            Check(new ExternalLoginCatalog(options).Stamp("website") != before, "Logout opt-in did not update the profile stamp.");
            options.Sites[0].Providers[0].Type = "GitHub";
            options.Sites[0].Providers[0].Authority = "";
            options.Sites[0].Providers[0].Scopes = [];

            try
            {
                _ = new ExternalLoginCatalog(options);
                throw new Exception("GitHub accepted OIDC logout.");
            }
            catch (ArgumentException)
            {
            }

            return Task.CompletedTask;
        });
        if (Environment.GetEnvironmentVariable("WAFISH_EXTERNALLOGIN_REDIS") is not { Length: > 0 } redis)
        {
            return;
        }

        await run("Visitor logout: indexed revocation isolates identities and fences refresh, renewal, replay, and late login", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-logout-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var options = ExternalLoginChecks.Options(directory);
                options.Namespace = "logout-" + Guid.NewGuid().ToString("N");
                options.Sites[0].Providers = [options.Sites[0].Providers[0], new() { Id = "other", Authority = Issuer, ClientId = "gateway", ClientSecretReference = "Secrets:Client" }];
                var secondSite = ExternalLoginChecks.Options(directory).Sites[0];
                secondSite.Id = "other";
                secondSite.Origin = "https://other.test";
                options.Sites = [options.Sites[0], secondSite];
                var catalog = new ExternalLoginCatalog(options);
                var protection = DataProtectionProvider.Create(new DirectoryInfo(directory));
                using var first = new RedisVisitorSessionStore(redis, catalog, protection, TimeProvider.System);
                using var second = new RedisVisitorSessionStore(redis, catalog, protection, TimeProvider.System);
                var key = await first.StoreAsync(Ticket(catalog));
                var another = await first.StoreAsync(Ticket(catalog, sid: "sso-two"));
                var user = await first.StoreAsync(Ticket(catalog, subject: "someone-else"));
                var provider = await first.StoreAsync(Ticket(catalog, provider: "other"));
                var site = await first.StoreAsync(Ticket(catalog, site: "other"));
                var issuer = await first.StoreAsync(Ticket(catalog, issuer: "https://other-issuer.test"));
                var session = (await first.ReadAsync(key))!;
                Check(await first.BeginRefreshAsync(session, "refresh"), "Refresh ownership failed.");
                Check(await second.RevokeIdentityAsync(session) == 2, "All-session logout selected the wrong sessions.");
                Check(await first.ReadAsync(key) == null && await first.ReadAsync(another) == null, "Revoked sessions remained active.");
                Check(!await first.CompleteRefreshAsync(session, "refresh"), "Refresh resurrected a revoked session.");

                try
                {
                    await first.RenewAsync(key, Ticket(catalog));
                    throw new Exception("Renewal resurrected a session.");
                }
                catch (InvalidOperationException)
                {
                }

                foreach (var retained in new[] { user, provider, site, issuer })
                {
                    Check(await first.ReadAsync(retained) != null, "Revocation crossed an identity boundary.");
                }

                var fresh = await first.StoreAsync(Ticket(catalog));
                Check(await first.ReadAsync(fresh) != null, "Local logout prevented a new login.");
                var cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() * 1000;
                var races = await Task.WhenAll(first.RevokeProviderAsync("website", "local", Issuer, "visitor", "sso-one", cutoff, "one-token"),
                    second.RevokeProviderAsync("website", "local", Issuer, "visitor", "sso-one", cutoff, "one-token"));
                Check(races.Count(value => value == -1) == 1 && races.Count(value => value == 1) == 1, "Replay protection was not atomic with revocation.");
                Check(await first.ReadAsync(fresh) == null && await first.ReadAsync(user) != null, "Combined subject/session logout revoked another account.");

                try
                {
                    await first.StoreAsync(Ticket(catalog));
                    throw new Exception("Old identity token restored a revoked provider session.");
                }
                catch (InvalidOperationException)
                {
                }

                Check(await first.RevokeProviderAsync("website", "local", Issuer, null, "sso-one", cutoff, "session-token") == 1 && await first.ReadAsync(user) == null, "Session-only logout failed.");
                var newTicket = Ticket(catalog);
                newTicket.Properties.Items[VisitorSessionIdentity.IssuedKey] = (cutoff + 1000).ToString();
                var newKey = await first.StoreAsync(newTicket);
                Check(await second.ReadAsync(newKey) != null, "New provider proof could not create a session.");

                foreach (var retained in new[] { newKey, provider, site, issuer })
                {
                    await first.RemoveAsync(retained);
                }
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
        await run("Visitor logout: bounded indices and legacy tickets preserve safe upgrade behavior", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-logout-legacy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var options = ExternalLoginChecks.Options(directory);
                options.Namespace = "logout-" + Guid.NewGuid().ToString("N");
                var catalog = new ExternalLoginCatalog(options);
                var protection = DataProtectionProvider.Create(new DirectoryInfo(directory));
                using var store = new RedisVisitorSessionStore(redis, catalog, protection, TimeProvider.System);
                using var connection = await ConnectionMultiplexer.ConnectAsync(redis);
                var db = connection.GetDatabase();
                var keys = new List<string>();

                for (var i = 0; i < 128; i++)
                    keys.Add(await store.StoreAsync(Ticket(catalog, sid: null)));

                try
                {
                    await store.StoreAsync(Ticket(catalog, sid: null));
                    throw new Exception("Session index capacity was unbounded.");
                }
                catch (InvalidOperationException)
                {
                }

                Check(await store.RevokeIdentityAsync((await store.ReadAsync(keys[0]))!) == 128, "Bounded revocation missed sessions.");
                var legacy = Ticket(catalog, subject: "legacy");
                var legacyKey = await store.StoreAsync(legacy);
                var prefix = options.Namespace + ":session:";

                foreach (var index in VisitorSessionIdentity.FromTicket(legacy, catalog, TimeProvider.System).Indexes)
                {
                    await db.SortedSetRemoveAsync(prefix + "index:" + index, prefix + legacyKey);
                }

                await db.HashDeleteAsync(prefix + legacyKey, ["idx1", "idx2", "idx3"]);
                Check(await store.ReadAsync(legacyKey) != null && await db.HashExistsAsync(prefix + legacyKey, "idx1"), "Legacy ticket was not indexed on use.");
                var old = Ticket(catalog, subject: "unseen");
                var oldKey = await store.StoreAsync(old);

                foreach (var index in VisitorSessionIdentity.FromTicket(old, catalog, TimeProvider.System).Indexes)
                {
                    await db.SortedSetRemoveAsync(prefix + "index:" + index, prefix + oldKey);
                }

                await db.HashDeleteAsync(prefix + oldKey, ["idx1", "idx2", "idx3"]);
                await store.RevokeProviderAsync("website", "local", Issuer, "unseen", null, DateTimeOffset.UtcNow.ToUnixTimeSeconds() * 1000, "legacy-token");
                Check(await store.ReadAsync(oldKey) == null, "Unindexed legacy session escaped revocation.");
                await store.RemoveAsync(legacyKey);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
        await RunHttpAsync(run, redis);
    }

    /// <summary>
    /// Runs HTTP for the current operation.
    /// </summary>
    /// <param name="run">The run used for visitor logout.</param>
    /// <param name="redis">The Redis used for visitor logout.</param>
    private static async Task RunHttpAsync(Func<string, Func<Task>, Task> run, string redis)
    {
        await run("Visitor logout: HTTP all-session, signed backchannel, provider redirect, and local failure fallback", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-logout-http-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                using var key = RSA.Create(2048);
                var options = ExternalLoginChecks.Options(directory);
                options.Namespace = "logout-" + Guid.NewGuid().ToString("N");
                options.Sites[0].Providers[0].EnableBackchannelLogout = true;
                options.Sites[0].Providers[0].EnableProviderLogout = true;
                var metadata = Oidc(key).Configuration!;
                await using var fixture = await RedirectChecks.Fixture.Start(trustedForwarding: true, configure: services =>
                {
                    services.AddWafishExternalLogin(Configuration(options, redis), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
                    services.PostConfigure<OpenIdConnectOptions>(ExternalLoginCatalog.OidcScheme("website", "local"), oidc =>
                    {
                        oidc.Configuration = metadata;
                        oidc.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                    });
                });
                fixture.Client.DefaultRequestHeaders.Host = "site.test";
                fixture.Client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
                var catalog = fixture.App.Services.GetRequiredService<ExternalLoginCatalog>();

                async Task<string> Cookie(string subject = "visitor", string sid = "sso-one")
                {
                    await using var scope = fixture.App.Services.CreateAsyncScope();
                    var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
                    context.Request.Scheme = "https";
                    context.Request.Host = new("site.test");
                    var ticket = Ticket(catalog, subject, sid);
                    ticket.Properties.StoreTokens([new() { Name = "id_token", Value = "test-id-token" }]);
                    await context.SignInAsync(ExternalLoginCatalog.CookieScheme("website"), ticket.Principal, ticket.Properties);
                    return context.Response.Headers.SetCookie.Single()!.Split(';')[0];
                }

                async Task<bool> Active(string cookie)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, "/_wafish/auth/session");
                    request.Headers.Add("Cookie", cookie);
                    using var response = await fixture.Client.SendAsync(request);
                    var body = await response.Content.ReadAsStringAsync();
                    Check(!body.Contains("test-id-token") && !body.Contains("access_token"), "Session status exposed provider tokens.");
                    return body.Contains("\"authenticated\":true");
                }

                async Task<HttpResponseMessage> Logout(string cookie, string action, bool valid = true, bool form = false)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/_wafish/auth/logout" + action);
                    request.Headers.Add("Cookie", cookie);
                    request.Headers.Add("Origin", "https://site.test");
                    if (form)
                    {
                        request.Content = new FormUrlEncodedContent([new("csrfToken", new string(valid ? 'A' : 'B', 64))]);
                    }
                    else
                    {
                        request.Headers.Add(ExternalLoginRuntime.CsrfHeader, new string(valid ? 'A' : 'B', 64));
                    }

                    return await fixture.Client.SendAsync(request);
                }
                var first = await Cookie();
                var second = await Cookie(sid: "sso-two");
                using var denied = await Logout(first, "/all", valid: false);
                Check(denied.StatusCode == HttpStatusCode.Forbidden && await Active(second), "Invalid CSRF revoked sessions.");
                using var all = await Logout(first, "/all", form: true);
                Check(all.StatusCode == HttpStatusCode.NoContent && !await Active(second), "All-session logout left another device active.");
                var backchannelCookie = await Cookie("backchannel", "backchannel-sid");
                var token = Token(key, Payload("backchannel", "backchannel-sid"));
                var path = ExternalLoginCatalog.Backchannel("website", "local");
                using var backchannel = await fixture.Client.PostAsync(path, new FormUrlEncodedContent([new("logout_token", token)]));
                Check(backchannel.StatusCode == HttpStatusCode.OK && !await Active(backchannelCookie), "Signed backchannel request did not revoke the session.");
                using var replay = await fixture.Client.PostAsync(path, new FormUrlEncodedContent([new("logout_token", token)]));
                Check(replay.StatusCode == HttpStatusCode.BadRequest, "Backchannel replay was accepted.");
                var wrong = Payload();
                wrong["iss"] = "https://attacker.test";
                using var invalid = await fixture.Client.PostAsync(path, new FormUrlEncodedContent([new("logout_token", Token(key, wrong))]));
                Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Wrong issuer reached revocation.");
                using var get = await fixture.Client.GetAsync(path);
                Check(get.StatusCode == HttpStatusCode.MethodNotAllowed, "Backchannel accepted GET.");
                using var json = await fixture.Client.PostAsync(path, new StringContent("{}", Encoding.UTF8, "application/json"));
                Check(json.StatusCode == HttpStatusCode.UnsupportedMediaType, "Backchannel accepted JSON.");
                var remoteCookie = await Cookie("provider", "provider-sid");
                using var remote = await Logout(remoteCookie, "/provider", form: true);
                Check(remote.StatusCode == HttpStatusCode.Redirect && remote.Headers.Location?.AbsoluteUri.StartsWith(metadata.EndSessionEndpoint, StringComparison.Ordinal) == true &&
                    remote.Headers.Location.Query.Contains("id_token_hint=test-id-token") && remote.Headers.Location.Query.Contains("post_logout_redirect_uri="), "Provider logout did not use the registered endpoint and hint.");
                Check(!await Active(remoteCookie), "Provider redirect retained the Wafish session.");
                var state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(remote.Headers.Location!.Query)["state"].ToString();
                using var returned = await fixture.Client.GetAsync(ExternalLoginCatalog.SignedOut("website", "local") + "?state=" + Uri.EscapeDataString(state));
                Check(returned.StatusCode == HttpStatusCode.Redirect && returned.Headers.Location?.AbsoluteUri == "https://site.test/", "Provider logout callback did not return to the fixed website origin.");
                var failedCookie = await Cookie("unavailable", "unavailable-sid");
                var oidc = fixture.App.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(ExternalLoginCatalog.OidcScheme("website", "local"));
                oidc.Configuration = null;
                oidc.ConfigurationManager = new FailingDiscovery();
                using var unavailable = await Logout(failedCookie, "/provider");
                Check(unavailable.StatusCode == HttpStatusCode.NoContent && unavailable.Headers.Location == null && !await Active(failedCookie), "Provider failure undid local logout.");
                var untouched = await Cookie("frontchannel", "frontchannel-sid");
                using var unsigned = new HttpRequestMessage(HttpMethod.Get, "/signout-oidc?sid=frontchannel-sid");
                unsigned.Headers.Add("Cookie", untouched);
                using var unsignedResponse = await fixture.Client.SendAsync(unsigned);
                Check(unsignedResponse.StatusCode == HttpStatusCode.NotFound && await Active(untouched), "Unsigned default front-channel endpoint revoked a session.");
                metadata.EndSessionEndpoint = "http://unsafe.test/logout";
                oidc.Configuration = metadata;
                oidc.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                var unsafeCookie = await Cookie("unsafe-provider", "unsafe-sid");
                using var unsafeLogout = await Logout(unsafeCookie, "/provider");
                Check(unsafeLogout.StatusCode == HttpStatusCode.NoContent && unsafeLogout.Headers.Location == null && !await Active(unsafeCookie), "Unsafe provider logout endpoint received a redirect.");
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Coordinates rotating discovery operations for the test host.
    /// </summary>
    /// <param name="old">The old included in this rotating discovery.</param>
    /// <param name="next">The next included in this rotating discovery.</param>
    private sealed class RotatingDiscovery(OpenIdConnectConfiguration old, OpenIdConnectConfiguration next) : Microsoft.IdentityModel.Protocols.IConfigurationManager<OpenIdConnectConfiguration>
    {
        public int Refreshes, Reads;

        /// <inheritdoc/>
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
        {
            Reads++;
            return Task.FromResult(Refreshes == 0 ? old : next);
        }

        /// <inheritdoc/>
        public void RequestRefresh() => Refreshes++;
    }

    /// <summary>
    /// Coordinates cancelled discovery operations for the test host.
    /// </summary>
    private sealed class CancelledDiscovery : Microsoft.IdentityModel.Protocols.IConfigurationManager<OpenIdConnectConfiguration>
    {
        /// <inheritdoc/>
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            throw new Exception("Unexpected completion.");
        }

        /// <inheritdoc/>
        public void RequestRefresh()
        {
        }
    }

    /// <summary>
    /// Coordinates failing discovery operations for the test host.
    /// </summary>
    private sealed class FailingDiscovery : Microsoft.IdentityModel.Protocols.IConfigurationManager<OpenIdConnectConfiguration>
    {
        /// <inheritdoc/>
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => throw new HttpRequestException("test discovery unavailable");

        /// <inheritdoc/>
        public void RequestRefresh()
        {
        }
    }
}
