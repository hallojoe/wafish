using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// Provides extension methods to configure external login in the host.
/// </summary>
public static class ExternalLoginExtensions
{
    /// <summary>
    /// Attaches the visitor cookie scheme without changing host defaults.
    /// </summary>
    /// <param name="endpoint">The endpoint used for external login.</param>
    public static void ConfigureEndpoint(Microsoft.AspNetCore.Builder.EndpointBuilder endpoint)
    {
        var route = endpoint.Metadata.OfType<Yarp.ReverseProxy.Model.RouteModel>().FirstOrDefault()?.Config;
        var binding = ExternalLoginCompiler.Read(route);
        if (binding != null)
        {
            endpoint.Metadata.Add(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(ExternalLoginCatalog.CookieScheme(binding.Site)).RequireAuthenticatedUser().Build());
        }
    }

    /// <summary>
    /// Adds Wafish external login to the current configuration or collection.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    /// <param name="configuration">The configuration source to read for this operation.</param>
    /// <param name="environment">The environment used for external login.</param>
    public static IServiceCollection AddWafishExternalLogin(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        if (services.Any(d => d.ServiceType == typeof(ExternalLoginCatalog)))
        {
            throw new InvalidOperationException("External login is already registered.");
        }

        var options = configuration.GetSection("Gateway:ExternalLogin").Get<ExternalLoginOptions>() ?? throw new ArgumentException("External login settings are required.");
        var catalog = new ExternalLoginCatalog(options);
        services.AddSingleton(catalog);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(sp => new VisitorAccountCoordinator(sp.GetRequiredService<Storage.IVisitorAccountLinkRepository>(), sp.GetRequiredService<RedisVisitorSessionStore>()));
        services.TryAddSingleton(sp => new VisitorApiTokenIssuer(configuration, sp.GetRequiredService<TimeProvider>()));
        // Use an independent provider. Administration cookies retain their existing protection configuration.
        services.AddSingleton<RedisVisitorSessionStore>(sp =>
        {
            var protection = DataProtectionProvider.Create(new DirectoryInfo(options.KeyRingPath), builder =>
            {
                builder.SetApplicationName(options.Namespace);
                if (!string.IsNullOrWhiteSpace(options.KeyCertificatePath))
                {
                    builder.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(options.KeyCertificatePath,
                        options.KeyCertificatePasswordReference == null ? null : configuration[options.KeyCertificatePasswordReference]));
                }
                else if (!environment.IsDevelopment())
                {
                    throw new InvalidOperationException("Production visitor keys require an encryption certificate.");
                }
            });
            return new RedisVisitorSessionStore(Required(configuration, options.RedisConnectionReference), catalog, protection, sp.GetRequiredService<TimeProvider>());
        });
        // Separate protection for OIDC state and cookie handles; all replicas use this key ring.
        var authenticationProtection = DataProtectionProvider.Create(new DirectoryInfo(options.KeyRingPath), builder =>
        {
            builder.SetApplicationName(options.Namespace);
            if (!string.IsNullOrWhiteSpace(options.KeyCertificatePath))
            {
                builder.ProtectKeysWithCertificate(X509CertificateLoader.LoadPkcs12FromFile(options.KeyCertificatePath,
                    options.KeyCertificatePasswordReference == null ? null : configuration[options.KeyCertificatePasswordReference]));
            }
            else if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("Production visitor keys require an encryption certificate.");
            }
        });
        services.AddSingleton(new VisitorAuthenticationProtection(authenticationProtection));
        var authentication = services.AddAuthentication();

        foreach (var site in catalog.Options.Sites)
        {
            var scheme = ExternalLoginCatalog.CookieScheme(site.Id);
            authentication.AddCookie(scheme, cookie =>
            {
                cookie.Cookie.Name = "__Host-wafish-visitor-" + site.Id;
                cookie.Cookie.Path = "/";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.ExpireTimeSpan = TimeSpan.FromMinutes(site.AbsoluteMinutes);
                cookie.SlidingExpiration = false;
                cookie.DataProtectionProvider = authenticationProtection;
                cookie.Events.OnRedirectToLogin = context =>
{
    context.Response.StatusCode = 401;
    return Task.CompletedTask;
};
                cookie.Events.OnRedirectToAccessDenied = context =>
{
    context.Response.StatusCode = 403;
    return Task.CompletedTask;
};
            });
            services.AddOptions<CookieAuthenticationOptions>(scheme).Configure<RedisVisitorSessionStore, TimeProvider>((cookie, store, clock) =>
{
    cookie.SessionStore = store;
    cookie.TimeProvider = clock;
});

            foreach (var provider in options.EnableLiveProviders ? [] : site.Providers)
            {
                var clientId = string.IsNullOrWhiteSpace(provider.ClientIdReference) ? provider.ClientId : Required(configuration, provider.ClientIdReference);
                var clientSecret = Required(configuration, provider.ClientSecretReference);
                catalog.ResolveClient(site.Id, provider.Id, clientId);
                if (provider.Type == "GitHub")
                {
                    GitHubLoginAdapter.Register(authentication, site, provider, catalog, authenticationProtection, clientId, clientSecret);
                    continue;
                }
                authentication.AddOpenIdConnect(ExternalLoginCatalog.OidcScheme(site.Id, provider.Id), _ => { });
                services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<OpenIdConnectOptions>>(new VisitorProviderOptionsSetup<OpenIdConnectOptions>(
                    ExternalLoginCatalog.OidcScheme(site.Id, provider.Id), oidc => ConfigureOidc(oidc, site, provider, catalog, authenticationProtection, clientId, clientSecret)));
            }
        }

        services.AddHttpClient("Wafish.ExternalLogin.Tokens", client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddSingleton<Plugins.IWebsiteVisitorAccount>(sp => sp.GetRequiredService<ExternalLoginRuntime>());
        services.AddSingleton(sp => new ExternalLoginRuntime(catalog, sp.GetRequiredService<RedisVisitorSessionStore>(), sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenIdConnectOptions>>(), sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<TimeProvider>()));
        if (options.EnableLiveProviders)
        {
            VisitorProviderRegistration.Add(services, configuration);
        }

        return services;
    }

    /// <summary>
    /// Configures OIDC for the host.
    /// </summary>
    /// <param name="oidc">The OIDC used for external login.</param>
    /// <param name="site">The site used for external login.</param>
    /// <param name="provider">The provider used for external login.</param>
    /// <param name="catalog">The catalog used for external login.</param>
    /// <param name="authenticationProtection">The authentication protection used for external login.</param>
    /// <param name="clientId">The client ID used for external login.</param>
    /// <param name="clientSecret">The client secret used for external login.</param>
    /// <param name="stamp">The optional stamp for this operation.</param>
    internal static void ConfigureOidc(OpenIdConnectOptions oidc, ExternalLoginSite site, ExternalLoginProvider provider,
        ExternalLoginCatalog catalog, IDataProtectionProvider authenticationProtection, string clientId, string clientSecret, string? stamp = null)
    {
        var scheme = ExternalLoginCatalog.CookieScheme(site.Id);
        oidc.Authority = provider.Authority;
        oidc.ClientId = clientId;
        oidc.ClientSecret = clientSecret;
        oidc.SignInScheme = scheme;
        oidc.CallbackPath = ExternalLoginCatalog.Callback(site.Id, provider.Id);
        oidc.RemoteSignOutPath = PathString.Empty;
        oidc.SignedOutCallbackPath = ExternalLoginCatalog.SignedOut(site.Id, provider.Id);
        oidc.SignedOutRedirectUri = site.Origin + "/";
        oidc.ResponseType = OpenIdConnectResponseType.Code;
        oidc.UsePkce = true;
        oidc.SaveTokens = true;
        oidc.TokenValidationParameters.NameClaimType = "name";
        oidc.MapInboundClaims = false;
        oidc.GetClaimsFromUserInfoEndpoint = false;
        oidc.DataProtectionProvider = authenticationProtection;
        oidc.Scope.Clear();
        foreach (var scope in provider.Scopes)
        {
            oidc.Scope.Add(scope);
        }

        oidc.Events.OnRedirectToIdentityProvider = context =>
        {
            context.ProtocolMessage.RedirectUri = site.Origin + oidc.CallbackPath;
            if (context.Properties.Items.ContainsKey(VisitorAccountLinking.LinkKey))
            {
                context.ProtocolMessage.ResponseMode = OpenIdConnectResponseMode.Query;
                context.ProtocolMessage.Prompt = VisitorAccountLinking.IsGoogle(provider) ? "select_account" : "login";
                context.ProtocolMessage.MaxAge = VisitorAccountLinking.IsGoogle(provider) ? null : "0";
            }
            if (site.EnableAccountLinking && VisitorAccountLinking.IsGoogle(provider))
            {
                context.ProtocolMessage.SetParameter("claims", "{\"id_token\":{\"auth_time\":{\"essential\":true}}}");
            }

            context.Properties.Items[RedisVisitorSessionStore.SiteKey] = site.Id;
            context.Properties.Items[RedisVisitorSessionStore.ProviderKey] = provider.Id;
            context.Properties.Items[".wafish-profile"] = stamp ?? catalog.Stamp(site.Id, provider.Id);
            return Task.CompletedTask;
        };
        oidc.Events.OnPushAuthorization = context =>
        {
            context.ProtocolMessage.RedirectUri = site.Origin + oidc.CallbackPath;
            return Task.CompletedTask;
        };
        oidc.Events.OnTokenValidated = context =>
        {
            var principal = context.Principal!;
            var subject = VisitorSessionIdentity.Single(principal, "sub");
            var sid = VisitorSessionIdentity.Single(principal, "sid");
            var issuer = context.SecurityToken.Issuer;
            var issued = VisitorSessionIdentity.Single(principal, "iat");
            var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds();
            if (!VisitorSessionIdentity.Value(subject) || !VisitorSessionIdentity.Value(issuer, 2048) || sid != null && !VisitorSessionIdentity.Value(sid) ||
                !long.TryParse(issued, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds <= 0 || seconds > now + 60)
            {
                context.Fail("Invalid visitor identity.");
            }
            else
            {
                context.Properties!.Items[VisitorSessionIdentity.IssuerKey] = issuer;
                context.Properties.Items[VisitorSessionIdentity.SubjectKey] = subject;
                if (sid != null)
                {
                    context.Properties.Items[VisitorSessionIdentity.ProviderSessionKey] = sid;
                }
                else
                {
                    context.Properties.Items.Remove(VisitorSessionIdentity.ProviderSessionKey);
                }

                context.Properties.Items[VisitorSessionIdentity.IssuedKey] = checked(seconds * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return Task.CompletedTask;
        };
        oidc.Events.OnRedirectToIdentityProviderForSignOut = context =>
        {
            if (!provider.EnableProviderLogout || !Uri.TryCreate(context.ProtocolMessage.IssuerAddress, UriKind.Absolute, out var endpoint) ||
                endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
            {
                context.HandleResponse();
                context.Response.StatusCode = 204;
                return Task.CompletedTask;
            }
            context.ProtocolMessage.PostLogoutRedirectUri = site.Origin + oidc.SignedOutCallbackPath;
            if (context.Properties.Items.Remove(".wafish-logout-hint", out var hint))
            {
                context.ProtocolMessage.IdTokenHint = hint;
            }

            return Task.CompletedTask;
        };
        oidc.Events.OnSignedOutCallbackRedirect = context =>
        {
            if (ExternalLoginRuntime.Origin(context.Request) != site.Origin)
            {
                context.HandleResponse();
                context.Response.StatusCode = 400;
            }

            return Task.CompletedTask;
        };
        oidc.Events.OnTokenResponseReceived = context =>
        {
            context.Properties!.Items[".wafish-granted-scopes"] = context.TokenEndpointResponse.Scope ?? string.Join(' ', provider.Scopes);
            if (!string.IsNullOrEmpty(context.TokenEndpointResponse.AccessToken) && !string.Equals(context.TokenEndpointResponse.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                context.Fail("Unsupported access token type.");
            }

            return Task.CompletedTask;
        };
        oidc.Events.OnMessageReceived = context =>
        {
            if (ExternalLoginRuntime.Origin(context.Request) != site.Origin)
            {
                context.Fail("Invalid authentication origin.");
            }

            return Task.CompletedTask;
        };
        oidc.Events.OnTicketReceived = async context =>
        {
            if (context.Properties?.Items.GetItem(RedisVisitorSessionStore.SiteKey) != site.Id ||
                context.Properties.Items.GetItem(RedisVisitorSessionStore.ProviderKey) != provider.Id ||
                !catalog.Accepts(site.Id, provider.Id, context.Properties.Items.GetItem(".wafish-profile")) ||
                !ExternalLoginRuntime.VisitorReturn(site, context.ReturnUri))
            {
                ExternalLoginRuntime.RejectTicket(context);
            }
            else
            {
                await VisitorAccounts.AssignAsync(context, catalog, site);
                if (context.Result == null)
                {
                    ExternalLoginRuntime.Count("login_succeeded");
                }
            }
        };
        oidc.Events.OnRemoteFailure = async context =>
        {
            ExternalLoginRuntime.Count("login_failed");
            context.HandleResponse();
            context.Response.StatusCode = 400;
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync("Authentication failed. Start a new login.");
        };
    }

    /// <summary>
    /// Handles required external login.
    /// </summary>
    /// <param name="configuration">The configuration source to read for this operation.</param>
    /// <param name="reference">The reference used for external login.</param>
    internal static string Required(IConfiguration configuration, string reference) => !string.IsNullOrWhiteSpace(configuration[reference])
        ? configuration[reference]! : throw new ArgumentException("Missing external login secret configuration.");
}
