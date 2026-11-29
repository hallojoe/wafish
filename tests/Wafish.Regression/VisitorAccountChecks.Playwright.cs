using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wafish.Plugin.ExternalLogin;

internal static partial class VisitorAccountChecks
{
    /// <summary>
    /// Handles real browser check.
    /// </summary>
    /// <param name="run">The run used for visitor account.</param>
    /// <param name="redis">The Redis used for visitor account.</param>
    private static async Task RealBrowserCheckAsync(Func<string, Func<Task>, Task> run, string redis)
    {
        if (Environment.GetEnvironmentVariable("WAFISH_ACCOUNT_BROWSER") != "1")
        {
            return;
        }

        await run("Visitor accounts: real browser consent, secure cookies, provider redirects, and accessible account page", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "wafish-account-real-browser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                var profile = GitHubLoginChecks.Profile(Path.Combine(directory, "keys"));
                profile.Sites[0].EnableAccountLinking = true;
                profile.Sites[0].Providers = [profile.Sites[0].Providers[0], new() { Id = "github-two", Type = "GitHub", ClientIdReference = "GITHUB_CLIENT_ID", ClientSecretReference = "GITHUB_CLIENT_SECRET" }];
                await using var fixture = await RedirectChecks.Fixture.Start(directory: directory, trustedForwarding: true, configure: services =>
                {
                    services.AddWafishExternalLogin(GitHubLoginChecks.Configuration(profile, redis), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });

                    foreach (var id in new[] { "github", "github-two" })
                    {
                        services.Configure<OAuthOptions>(ExternalLoginCatalog.OidcScheme("website", id), options =>
                        {
                            options.AuthorizationEndpoint = "https://provider.test/authorize";
                            options.Backchannel = new HttpClient(new BrowserProvider(id));
                        });
                    }
                });
                var root = Directory.GetCurrentDirectory();

                while (!File.Exists(Path.Combine(root, "Wafish.slnx")))
                    root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("Repository root not found.");

                var start = new ProcessStartInfo("node") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                start.ArgumentList.Add("tests/Wafish.Regression/scripts/visitor-account-browser.mjs");
                start.ArgumentList.Add(fixture.Client.BaseAddress!.AbsoluteUri);
                using var process = Process.Start(start)!;

                try
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
                    Check(process.ExitCode == 0, "Account browser failed: " + await error + await output);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync();
                    }
                }
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }

    /// <summary>
    /// Supplies browser data to callers.
    /// </summary>
    /// <param name="provider">The provider included in this browser provider.</param>
    private sealed class BrowserProvider(string provider) : HttpMessageHandler
    {
        private readonly HashSet<string> _codes = [];

        /// <summary>
        /// Sends browser provider to its target.
        /// </summary>
        /// <param name="request">The outgoing HTTP request and its headers.</param>
        /// <param name="cancellationToken">A token that cancels the operation.</param>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/login/oauth/access_token")
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
                var code = form["code"].ToString();
                Check(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) == code && _codes.Add(code), "Browser PKCE or code replay failed.");
                Check(form["redirect_uri"] == "https://site.test/_wafish/auth/callback/website/" + provider, "Browser callback changed.");
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"fixture-token\",\"token_type\":\"bearer\"}") };
            }
            Check(request.Headers.Authorization?.Parameter == "fixture-token", "Browser provider proof omitted its access token.");
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"id\":" + (provider == "github" ? "42" : "84") + ",\"login\":\"fixture-user\"}") };
        }
    }
}
