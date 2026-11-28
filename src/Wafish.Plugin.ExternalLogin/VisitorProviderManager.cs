using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wafish.Storage;

namespace Wafish.Plugin.ExternalLogin;

public interface IVisitorProviderSource
{
    Task<VisitorProviderProfiles> ReadAsync(CancellationToken cancellationToken);
}
internal sealed class RepositoryVisitorProviderSource(IVisitorProviderRepository repository) : IVisitorProviderSource
{
    public async Task<VisitorProviderProfiles> ReadAsync(CancellationToken cancellationToken)
    {
        var document = await repository.ReadAsync("local", cancellationToken);
        return document.Revision == 0 ? VisitorProviderProfiles.Empty : JsonSerializer.Deserialize<VisitorProviderProfiles>(document.Json)!;
    }
}

/// <summary>Owns immutable provider options and bounded callback generations. Secrets are resolved only in this process.</summary>
public sealed class VisitorProviderManager : IHostedService, IAsyncDisposable
{
    private sealed class Generation(string id, ExternalLoginCatalog catalog, Dictionary<string, RemoteAuthenticationOptions> options, string fingerprint, DateTimeOffset expires, long revision)
    {
        internal readonly string Id = id;
        internal readonly long Revision = revision;
        internal readonly ExternalLoginCatalog Catalog = catalog;
        internal readonly Dictionary<string, RemoteAuthenticationOptions> Options = options;
        internal readonly string Fingerprint = fingerprint;
        internal DateTimeOffset Expires = expires;
        internal int Readers;
        internal readonly TaskCompletionSource Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _disposed;
        internal void Dispose()
        {
            if (_disposed) return; _disposed = true;
            foreach (var option in Options.Values) option.Backchannel?.Dispose();
            Drained.TrySetResult();
        }
    }
    private readonly object _gate = new();
    private readonly Dictionary<string, Generation> _known = new(StringComparer.Ordinal);
    private readonly IServiceProvider _services;
    private readonly ExternalLoginCatalog _catalog;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;
    private readonly VisitorAuthenticationProtection _protection;
    private readonly IVisitorProviderSource _source;
    private readonly ILogger<VisitorProviderManager> _logger;
    private Generation? _current;
    private bool _stopping;
    private long _revision;
    private static readonly object RequestGeneration = new();
    internal VisitorProviderManager(IServiceProvider services, ExternalLoginCatalog catalog, IConfiguration configuration,
        TimeProvider clock, VisitorAuthenticationProtection protection, IVisitorProviderSource source, ILogger<VisitorProviderManager> logger)
    { _services = services; _catalog = catalog; _configuration = configuration; _clock = clock; _protection = protection; _source = source; _logger = logger; }
    private VisitorProviderSite[] _startupProfiles = [];
    public VisitorProviderSite[] StartupProfiles => JsonSerializer.Deserialize<VisitorProviderSite[]>(JsonSerializer.Serialize(_startupProfiles))!;
    public string? ActiveGeneration { get { lock (_gate) return _current?.Id; } }
    public long ActiveRevision { get { lock (_gate) return _current?.Revision ?? 0; } }
    private Task? _startTask;
    public Task StartAsync(CancellationToken cancellationToken)
    { lock (_gate) return _startTask ??= StartCoreAsync(cancellationToken); }
    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        var startup = new VisitorProviderGeneration("startup", _clock.GetUtcNow(), _catalog.Options.Sites.Select(s => new VisitorProviderSite(s.Id, s.Origin, s.Providers)).ToArray());
        _startupProfiles = JsonSerializer.Deserialize<VisitorProviderSite[]>(JsonSerializer.Serialize(startup.Sites))!;
        var stored = await _source.ReadAsync(cancellationToken);
        if (stored.DesiredGeneration != null)
        {
            try { await using var preparation = Prepare(stored); preparation.Commit(); return; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { _logger.LogWarning("Persisted visitor providers could not activate: {Failure}", error.GetType().Name); }
            foreach (var previous in stored.Generations.Where(g => g.Id != stored.DesiredGeneration).Reverse())
                try
                {
                    await using var preparation = Prepare(stored with { DesiredGeneration = previous.Id });
                    preparation.Commit(); return;
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
            throw new InvalidOperationException("No persisted visitor provider generation can activate.");
        }
        var first = Build(startup);
        lock (_gate) { _known.Add(first.Id, first); first.Expires = DateTimeOffset.MaxValue; _current = first; _catalog.Activate(first.Catalog); }
    }

    public Task StopAsync(CancellationToken cancellationToken) => DisposeAsync().AsTask();
    public async ValueTask DisposeAsync()
    {
        Task[] draining;
        lock (_gate)
        {
            _stopping = true;
            foreach (var generation in _known.Values) if (generation.Readers == 0) generation.Dispose();
            draining = _known.Values.Select(g => g.Drained.Task).ToArray();
        }
        await Task.WhenAll(draining);
    }
    internal bool TryOptions<T>(string name, HttpContext? context, out T? options) where T : class
    {
        lock (_gate)
        {
            var generation = context?.Items[RequestGeneration] as Generation ?? _current;
            options = generation?.Options.GetValueOrDefault(name) as T;
            return options != null;
        }
    }
    public VisitorProviderPreparation Prepare(VisitorProviderProfiles profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        profiles = JsonSerializer.Deserialize<VisitorProviderProfiles>(JsonSerializer.Serialize(profiles))!;
        if (profiles.Revision < 1 || profiles.Draft == null || profiles.Generations is not { Length: >= 1 and <= 8 } || profiles.Generations.Where(g => g != null).Select(g => g.Id).Distinct().Count() != profiles.Generations.Length ||
            profiles.Generations.Any(g => g == null || g.Sites == null || g.Id is not { Length: > 0 and <= 64 } || !g.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) ||
            !profiles.Generations.Any(g => g.Id == profiles.DesiredGeneration)) throw new ArgumentException("Invalid visitor provider generation history.");
        var built = new List<Generation>();
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_stopping, this);
                Prune();
                if (profiles.Revision == _revision && profiles.DesiredGeneration == _current?.Id)
                {
                    if (_current!.Fingerprint != Fingerprint(profiles.Generations.Single(g => g.Id == profiles.DesiredGeneration)))
                        throw new ArgumentException("Provider generation identifiers cannot be reused.");
                    return new VisitorProviderPreparation(() =>
                    {
                        lock (_gate)
                            if (_stopping || _revision != profiles.Revision || _current?.Id != profiles.DesiredGeneration)
                                throw new InvalidOperationException("Provider activation changed during preparation.");
                    }, () => { });
                }
                foreach (var generation in profiles.Generations)
                {
                    if (generation.Id != profiles.DesiredGeneration && generation.RetireAfter <= _clock.GetUtcNow()) continue;
                    if (_known.TryGetValue(generation.Id, out var existing))
                    {
                        if (existing.Fingerprint != Fingerprint(generation)) throw new ArgumentException("Provider generation identifiers cannot be reused.");
                        continue;
                    }
                    try { built.Add(Build(generation)); }
                    catch (Exception error) when (generation.Id != profiles.DesiredGeneration && error is ArgumentException or InvalidOperationException)
                    { _logger.LogWarning("An old visitor callback generation is unavailable."); }
                }
                if (_known.Count + built.Count > 9) throw new InvalidOperationException("Wait for pending callback generations before another activation.");
            }
            return new VisitorProviderPreparation(() =>
            {
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_stopping, this);
                    if (profiles.Revision <= _revision) throw new InvalidOperationException("Stale provider activation.");
                    if (built.Any(g => _known.ContainsKey(g.Id))) throw new InvalidOperationException("Concurrent provider activation. Retry with current revision.");
                    if (_known.Count + built.Count > 9 || !_known.ContainsKey(profiles.DesiredGeneration!) && !built.Any(g => g.Id == profiles.DesiredGeneration))
                        throw new InvalidOperationException("Provider preparation expired or exceeded callback capacity.");
                    foreach (var generation in built) _known.Add(generation.Id, generation);
                    var selected = _known[profiles.DesiredGeneration!];
                    if (_current != null && _current != selected) _current.Expires = _clock.GetUtcNow() + VisitorProviderProfileRules.CallbackRetention;
                    selected.Expires = DateTimeOffset.MaxValue;
                    _current = selected; _revision = profiles.Revision; _catalog.Activate(selected.Catalog);
                    Prune();
                }
            }, () => { foreach (var generation in built) generation.Dispose(); });
        }
        catch { foreach (var generation in built) generation.Dispose(); throw; }
    }
    private Generation Build(VisitorProviderGeneration generation)
    {
        var catalog = new ExternalLoginCatalog(VisitorProviderProfileRules.Apply(_catalog.Options, generation.Sites));
        catalog.SessionEpochs = generation.SessionEpochs == null ? [] : new(generation.SessionEpochs);
        var options = new Dictionary<string, RemoteAuthenticationOptions>(StringComparer.Ordinal);
        try
        {
            foreach (var site in catalog.Options.Sites)
                foreach (var provider in site.Providers)
                {
                    if (provider.Enabled == false) continue;
                    var client = string.IsNullOrWhiteSpace(provider.ClientIdReference) ? provider.ClientId : ExternalLoginExtensions.Required(_configuration, provider.ClientIdReference);
                    catalog.ResolveClient(site.Id, provider.Id, client);
                    var secret = ExternalLoginExtensions.Required(_configuration, provider.ClientSecretReference);
                    var name = ExternalLoginCatalog.OidcScheme(site.Id, provider.Id);
                    var stamp = catalog.Stamp(site.Id, provider.Id);
                    if (provider.Type == "GitHub")
                    {
                        var option = new OAuthOptions();
                        GitHubLoginAdapter.Configure(option, site, provider, _catalog, _protection.Provider, client, secret, stamp);
                        options.Add(name, option);
                        Configure(name, option); option.StateDataFormat = new GenerationState(generation.Id, option.StateDataFormat);
                    }
                    else
                    {
                        var option = new OpenIdConnectOptions();
                        ExternalLoginExtensions.ConfigureOidc(option, site, provider, _catalog, _protection.Provider, client, secret, stamp);
                        options.Add(name, option);
                        Configure(name, option); option.StateDataFormat = new GenerationState(generation.Id, option.StateDataFormat);
                    }
                }
            return new(generation.Id, catalog, options, Fingerprint(generation), generation.RetireAfter ?? _clock.GetUtcNow() + VisitorProviderProfileRules.CallbackRetention, generation.Revision);
        }
        catch { foreach (var option in options.Values) option.Backchannel?.Dispose(); throw; }
    }
    private void Configure<T>(string name, T options) where T : RemoteAuthenticationOptions
    {
        foreach (var setup in _services.GetServices<IConfigureOptions<T>>().Where(s => s is not IVisitorProviderOptionsSetup))
            if (setup is IConfigureNamedOptions<T> named) named.Configure(name, options); else setup.Configure(options);
        foreach (var setup in _services.GetServices<IPostConfigureOptions<T>>()) setup.PostConfigure(name, options);
        options.Validate(name);
    }
    internal ExternalLoginCatalog CatalogFor(HttpContext context)
    { lock (_gate) return (context.Items[RequestGeneration] as Generation ?? _current)?.Catalog ?? _catalog; }
    internal IDisposable Lease(HttpContext context)
    {
        var generation = Acquire(context, null);
        return new RequestLease(() => Release(context, generation));
    }
    private sealed class RequestLease(Action release) : IDisposable
    { private Action? _release = release; public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke(); }
    public async Task ChallengeAsync(HttpContext context, string site, string provider, AuthenticationProperties properties)
    {
        var generation = Acquire(context, null);
        try
        {
            if (!generation.Catalog.Accepts(site, provider, generation.Catalog.Stamp(site, provider))) throw new InvalidOperationException("Provider is disabled.");
            properties.Items[".wafish-profile"] = generation.Catalog.Stamp(site, provider);
            var handler = await HandlerAsync(context, generation, site, provider);
            await handler.ChallengeAsync(properties);
        }
        finally { Release(context, generation); }
    }
    public async Task SignOutAsync(HttpContext context, string site, string provider, AuthenticationProperties properties)
    {
        var generation = Acquire(context, null);
        try
        {
            var handler = await HandlerAsync(context, generation, site, provider);
            if (handler is not IAuthenticationSignOutHandler logout) throw new InvalidOperationException("Provider logout is unavailable.");
            await logout.SignOutAsync(properties);
        }
        finally { Release(context, generation); }
    }
    public async Task<bool> CallbackAsync(HttpContext context, ExternalLoginSite site)
    {
        var path = context.Request.Path.Value!;
        var prefix = ExternalLoginRuntime.Prefix;
        var callback = path.StartsWith(prefix + "/callback/" + site.Id + "/", StringComparison.Ordinal);
        var signedOut = path.StartsWith(prefix + "/signed-out/" + site.Id + "/", StringComparison.Ordinal);
        if (!callback && !signedOut) return false;
        var provider = path[(path.LastIndexOf('/') + 1)..];
        var active = _catalog.Site(site.Id).Providers.SingleOrDefault(p => p.Id == provider && p.Enabled != false);
        if (active == null || signedOut && !active.EnableProviderLogout) { context.Response.StatusCode = 400; return true; }
        var state = context.Request.Query["state"];
        if (context.Request.HasFormContentType && HttpMethods.IsPost(context.Request.Method)) state = (await context.Request.ReadFormAsync(context.RequestAborted))["state"];
        if (state.Count != 1 || state[0] is not { Length: > 0 and <= 32768 } value || value.IndexOf('.') is not (> 0 and <= 64))
        { context.Response.StatusCode = 400; return true; }
        Generation generation;
        try { generation = Acquire(context, value[..value.IndexOf('.')]); }
        catch (InvalidOperationException) { context.Response.StatusCode = 400; return true; }
        try
        {
            if (!generation.Catalog.Options.Sites.Single(s => s.Id == site.Id).Providers.Any(p => p.Id == provider) ||
                !_catalog.Accepts(site.Id, provider, generation.Catalog.Stamp(site.Id, provider)))
            { context.Response.StatusCode = 400; return true; }
            var handler = (IAuthenticationRequestHandler)await HandlerAsync(context, generation, site.Id, provider);
            if (!await handler.HandleRequestAsync()) context.Response.StatusCode = 400;
        }
        finally { Release(context, generation); }
        return true;
    }
    private async Task<IAuthenticationHandler> HandlerAsync(HttpContext context, Generation generation, string site, string provider)
    {
        var name = ExternalLoginCatalog.OidcScheme(site, provider);
        var option = generation.Options.GetValueOrDefault(name) ?? throw new InvalidOperationException("Provider generation is unavailable.");
        IAuthenticationHandler handler = option is OpenIdConnectOptions ? ActivatorUtilities.CreateInstance<OpenIdConnectHandler>(context.RequestServices)
            : ActivatorUtilities.CreateInstance<OAuthHandler<OAuthOptions>>(context.RequestServices);
        await handler.InitializeAsync(new AuthenticationScheme(name, provider, handler.GetType()), context);
        return handler;
    }
    private Generation Acquire(HttpContext context, string? id)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this); Prune();
            var generation = id == null ? _current : _known.GetValueOrDefault(id);
            if (generation == null || generation.Expires <= _clock.GetUtcNow()) throw new InvalidOperationException("Provider callback expired.");
            generation.Readers++; context.Items[RequestGeneration] = generation; return generation;
        }
    }
    private void Release(HttpContext context, Generation generation)
    {
        lock (_gate)
        {
            context.Items.Remove(RequestGeneration); generation.Readers--;
            if (_stopping && generation.Readers == 0) generation.Dispose(); else Prune();
        }
    }
    private void Prune()
    {
        foreach (var item in _known.Where(p => p.Value != _current && p.Value.Readers == 0 && p.Value.Expires <= _clock.GetUtcNow()).ToArray())
        { _known.Remove(item.Key); item.Value.Dispose(); }
    }
    private static string Fingerprint(VisitorProviderGeneration generation)
    {
        var sites = JsonSerializer.Deserialize<VisitorProviderSite[]>(JsonSerializer.Serialize(generation.Sites))!;
        foreach (var provider in sites.SelectMany(s => s.Providers))
            if (provider.Type == "Oidc" && provider.Scopes.Length == 0) provider.Scopes = ["openid", "profile"];
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Sites = sites, generation.SessionEpochs, generation.Revision })));
    }
    private sealed class GenerationState(string generation, ISecureDataFormat<AuthenticationProperties> inner) : ISecureDataFormat<AuthenticationProperties>
    {
        public string Protect(AuthenticationProperties data) => Protect(data, null);
        public string Protect(AuthenticationProperties data, string? purpose)
        { data.Items[".wafish-generation"] = generation; return generation + "." + inner.Protect(data, purpose); }
        public AuthenticationProperties? Unprotect(string? text) => Unprotect(text, null);
        public AuthenticationProperties? Unprotect(string? text, string? purpose)
        {
            var properties = text?.StartsWith(generation + ".", StringComparison.Ordinal) == true ? inner.Unprotect(text[(generation.Length + 1)..], purpose) : null;
            return properties?.Items.GetItem(".wafish-generation") == generation ? properties : null;
        }
    }
}

public sealed class VisitorProviderPreparation(Action commit, Action dispose) : IAsyncDisposable
{
    private readonly object _gate = new();
    private int _state;
    public void Commit() { lock (_gate) { if (_state != 0) throw new InvalidOperationException("Provider activation already completed."); commit(); _state = 1; } }
    public ValueTask DisposeAsync() { lock (_gate) { if (_state == 0) { _state = 2; dispose(); } } return ValueTask.CompletedTask; }
}
