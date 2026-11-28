using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wafish.Plugin.ExternalLogin;
using Wafish.Runtime.Management;
using Wafish.Storage;
namespace Wafish.Administration.Management;

public sealed class VisitorProviderAdministrationOptions
{
    /// <summary>Controller startup imports, keyed by deployment group. Values contain credential references only.</summary>
    public Dictionary<string, VisitorProviderSite[]> StartupProfiles { get; init; } = [];
}
public sealed record VisitorProviderEdit(long ExpectedRevision, VisitorProviderSite[] Sites);
public sealed record VisitorProviderActivation(long ExpectedRevision, long ExpectedControllerRevision = 0, string[]? Targets = null);
public static class VisitorProviderAdministrationRegistration
{
    public static IServiceCollection AddWafishVisitorProviderAdministration(this IServiceCollection services, VisitorProviderAdministrationOptions? options = null)
    {
        services.TryAddSingleton(options ?? new());
        services.TryAddSingleton<VisitorProviderAdministration>();
        return services;
    }
}

public sealed class VisitorProviderAdministration(IServiceProvider services, IVisitorProviderRepository repository,
    VisitorProviderAdministrationOptions options, TimeProvider clock)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool Controller => services.GetService<ControllerProcessRole>() != null;
    private VisitorProviderManager Manager => services.GetRequiredService<VisitorProviderManager>();
    private void Scope(string scope)
    {
        if (services.GetService<ManagedGatewayOptions>() != null || !ManagedConfigurationRules.Id(scope) || !Controller && scope != "local")
            throw new ArgumentException("Manage providers on their owning controller or combined host.");
    }
    public async Task<VisitorProviderProfiles> ReadAsync(string scope, CancellationToken token = default)
    {
        Scope(scope);
        var document = await repository.ReadAsync(scope, token);
        return document.Revision == 0 ? VisitorProviderProfiles.Empty : JsonSerializer.Deserialize<VisitorProviderProfiles>(document.Json)!;
    }
    public async Task<object> StatusAsync(string scope, CancellationToken token = default)
    {
        var profiles = await ReadAsync(scope, token);
        if (!Controller) return new { profiles, activeRevision = Manager.ActiveRevision, activeGeneration = Manager.ActiveGeneration };
        var state = await services.GetRequiredService<ControllerService>().ReadAsync(token);
        var group = state.Groups.SingleOrDefault(g => g.Id == scope);
        return new { profiles, controllerRevision = state.Revision, publishedRevision = group?.Revision,
            gateways = state.Gateways.Where(g => g.Group == scope).Select(g => new { g.Id, g.Desired, g.Downloaded, g.Active, g.Outcome,
                activeGeneration = group?.Revisions.SingleOrDefault(r => r.Revision == g.Active)?.Configuration.VisitorProviders?.DesiredGeneration }) };
    }
    public async Task<VisitorProviderProfiles> ImportAsync(string scope, long expected, string actor, CancellationToken token = default)
    {
        var current = await ReadAsync(scope, token);
        if (expected != 0 || current.Revision != 0) throw new ControllerConflictException();
        var sites = Controller ? options.StartupProfiles.GetValueOrDefault(scope) ?? throw new ArgumentException("No startup profiles for this group.") : Manager.StartupProfiles;
        return await SaveDraftAsync(scope, new(expected, sites), actor, token);
    }
    public async Task<VisitorProviderProfiles> SaveDraftAsync(string scope, VisitorProviderEdit request, string actor, CancellationToken token = default)
    {
        var current = await ReadAsync(scope, token);
        if (current.Revision != request.ExpectedRevision) throw new ControllerConflictException();
        VisitorProviderProfileRules.Validate(request.Sites);
        var fixedSites = current.Revision == 0 ? (Controller ? options.StartupProfiles.GetValueOrDefault(scope) : Manager.StartupProfiles) : current.Draft;
        if (fixedSites == null || request.Sites.Length != fixedSites.Length || request.Sites.Any(s => !fixedSites.Any(f => f.Id == s.Id && f.Origin == s.Origin)))
            throw new ArgumentException("Website identities must match the explicit startup import.");
        var next = current with { Revision = checked(current.Revision + 1), Draft = request.Sites };
        if (!await repository.SaveAsync(scope, new(next.Revision, JsonSerializer.Serialize(next)), current.Revision, actor, token)) throw new ControllerConflictException();
        return next;
    }
    public async Task ValidateAsync(string scope, VisitorProviderEdit request, CancellationToken token = default)
    {
        var current = await ReadAsync(scope, token);
        if (current.Revision != request.ExpectedRevision) throw new ControllerConflictException();
        VisitorProviderProfileRules.Validate(request.Sites);
        var fixedSites = current.Revision == 0 ? (Controller ? options.StartupProfiles.GetValueOrDefault(scope) : Manager.StartupProfiles) : current.Draft;
        if (fixedSites == null || request.Sites.Length != fixedSites.Length || request.Sites.Any(s => !fixedSites.Any(f => f.Id == s.Id && f.Origin == s.Origin)))
            throw new ArgumentException("Website identities must match the startup import.");
        if (!Controller) { await using var prepared = Manager.Prepare(Candidate(current with { Draft = request.Sites }, scope)); }
    }
    private VisitorProviderProfiles Candidate(VisitorProviderProfiles current, string scope)
    {
        var now = clock.GetUtcNow();
        var history = current.Generations.Select(g => g.Id == current.DesiredGeneration ? g with { RetireAfter = now + VisitorProviderProfileRules.CallbackRetention } : g)
            .Where(g => g.RetireAfter > now).ToArray();
        if (history.Length >= 8) throw new ArgumentException("Wait for pending callback generations before another activation.");
        var previous = current.Generations.SingleOrDefault(g => g.Id == current.DesiredGeneration);
        var baseline = previous?.Sites ?? (Controller ? options.StartupProfiles.GetValueOrDefault(scope) : Manager.StartupProfiles) ?? [];
        if (previous == null) history = [new("startup", now, baseline, now + VisitorProviderProfileRules.CallbackRetention)];
        var epochs = new Dictionary<string, string>();
        foreach (var site in current.Draft)
            foreach (var provider in site.Providers)
            {
                var key = "Wafish.Visitor." + site.Id + "." + provider.Id;
                var old = baseline.SingleOrDefault(s => s.Id == site.Id)?.Providers.SingleOrDefault(p => p.Id == provider.Id);
                var same = old != null && (old.Enabled != false) == (provider.Enabled != false) && old.Type == provider.Type && old.Authority == provider.Authority &&
                    old.ClientId == provider.ClientId && old.ClientIdReference == provider.ClientIdReference && old.Scopes.SequenceEqual(provider.Scopes);
                epochs[key] = same ? previous?.SessionEpochs?.GetValueOrDefault(key, "startup") ?? "startup" : Guid.NewGuid().ToString("N");
            }
        var generation = new VisitorProviderGeneration(Guid.NewGuid().ToString("N"), now, current.Draft, SessionEpochs: epochs, Revision: checked(current.Revision + 1));
        return current with { Revision = checked(current.Revision + 1), DesiredGeneration = generation.Id, Generations = [.. history, generation] };
    }
    public async Task<object> ActivateAsync(string scope, VisitorProviderActivation request, string actor, CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            var current = await ReadAsync(scope, token);
            if (current.Revision == 0 || current.Revision != request.ExpectedRevision) throw new ControllerConflictException();
            var next = Candidate(current, scope);
            await using var preparation = Controller ? null : Manager.Prepare(next);
            ControllerState? controller = Controller ? await services.GetRequiredService<ControllerService>().ReadAsync(token) : null;
            if (controller != null && controller.Revision != request.ExpectedControllerRevision) throw new ControllerConflictException();
            var configuration = controller?.Groups.SingleOrDefault(g => g.Id == scope)?.Revisions.LastOrDefault()?.Configuration;
            if (controller != null && configuration == null) throw new ArgumentException("Publish a deployment group before activating providers.");
            if (!await repository.SaveAsync(scope, new(next.Revision, JsonSerializer.Serialize(next)), current.Revision, actor, token)) throw new ControllerConflictException();
            // Desired state is durable before publication. A publish conflict remains visible and can be retried.
            if (controller != null) await services.GetRequiredService<ControllerService>().PublishAsync(new(controller.Revision, scope,
                configuration! with { VisitorProviders = next }, request.Targets ?? []), actor, token);
            else preparation!.Commit();
            return await StatusAsync(scope, token);
        }
        finally { _gate.Release(); }
    }
}
