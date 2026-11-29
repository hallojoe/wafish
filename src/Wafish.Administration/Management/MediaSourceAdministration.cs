using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugin.Media;
using Wafish.Runtime.Management;
using Wafish.Services;
using Wafish.Storage;

namespace Wafish.Administration.Management;

/// <summary>
/// Carries a complete media-source draft and its expected revision.
/// </summary>
public sealed record MediaSourceEdit(long ExpectedRevision, MediaSource[] Sources);
/// <summary>
/// Selects the saved draft and the controller rollout targets.
/// </summary>
public sealed record MediaSourceActivation(long ExpectedRevision, long ExpectedControllerRevision = 0, string[]? Targets = null);

/// <summary>
/// Manages local drafts or publishes a group's sources with its route configuration.
/// </summary>
public sealed class MediaSourceAdministration(IServiceProvider services, IConfiguration configuration)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ControllerService? Controller => services.GetService<ControllerService>();
    private MediaCatalog Catalog => services.GetRequiredService<MediaCatalog>();
    private IMediaSourceRepository Repository => services.GetRequiredService<IMediaSourceRepository>();

    private (bool Allowed, MediaSource[] Host, string[] Profiles) Settings(string scope)
    {
        if (!MediaCatalog.ValidName(scope) || services.GetService<ManagedGatewayOptions>() != null)
        {
            throw new ArgumentException("Invalid management scope.");
        }
        if (Controller == null)
        {
            if (scope != "local")
            {
                throw new ArgumentException("Expected local scope.");
            }
            return (Catalog.AllowManagedSources, Catalog.HostSources.ToArray(), Catalog.Profiles.ToArray());
        }
        var group = configuration.GetSection("Gateway:Media:Groups").GetSection(scope);
        if (!group.Exists())
        {
            throw new ArgumentException("Unknown media deployment group.");
        }
        return (configuration.GetValue<bool>("Gateway:Media:AllowManagedSources"),
            group.GetSection("HostSources").Get<MediaSource[]>() ?? [], group.GetSection("Profiles").Get<string[]>() ?? []);
    }

    public async Task<object> StatusAsync(string scope, CancellationToken token)
    {
        var settings = Settings(scope);
        var document = settings.Allowed ? await Repository.ReadAsync(scope, token) : new MediaSourceDocument(0, "{}");
        var state = MediaSourceState.From(document);
        var fleet = Controller == null ? null : await Controller.ReadAsync(token);
        var group = fleet?.Groups.SingleOrDefault(g => g.Id == scope);
        return new
        {
            document.Revision, state.Draft, active = fleet == null ? state.Active : [],
            activeRevision = fleet == null ? (long?)state.ActiveRevision : null,
            published = group?.Revisions.LastOrDefault()?.Configuration.MediaSources ?? [],
            publishedRevision = group?.Revision,
            hostSources = settings.Host, profiles = settings.Profiles, allowManagedSources = settings.Allowed,
            controllerRevision = fleet?.Revision, gateways = fleet?.Gateways.Where(g => g.Group == scope)
                .Select(g => new { g.Id, g.Desired, g.Downloaded, g.Active, g.Outcome })
        };
    }

    private void Validate(string scope, MediaSource[] sources)
    {
        var settings = Settings(scope);
        if (!settings.Allowed)
        {
            throw new ArgumentException("Managed media sources are disabled.");
        }
        MediaCatalog.ValidateDefinitions(sources);
        MediaCatalog.ValidateDefinitions(settings.Host.Concat(sources).ToArray());
        if (sources.Any(s => !settings.Profiles.Contains(s.Profile, StringComparer.Ordinal)))
        {
            throw new ArgumentException("Unknown media profile.");
        }
    }

    public async Task<object> EditAsync(string scope, MediaSourceEdit edit, string actor, bool save, CancellationToken token)
    {
        Validate(scope, edit.Sources);
        await _gate.WaitAsync(token);
        try
        {
            var state = await ReadExpectedAsync(scope, edit.ExpectedRevision, token);
            if (save)
            {
                await WriteAsync(scope, edit.ExpectedRevision, state with { Draft = edit.Sources }, actor, "save", token);
            }
            return new { valid = true };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<object> ActivateAsync(string scope, MediaSourceActivation edit, string actor, CancellationToken token)
    {
        if (!Settings(scope).Allowed)
        {
            throw new ArgumentException("Managed media sources are disabled.");
        }
        await _gate.WaitAsync(token);
        try
        {
            var state = await ReadExpectedAsync(scope, edit.ExpectedRevision, token);
            Validate(scope, state.Draft);
            if (Controller is { } controller)
            {
                var fleet = await controller.ReadAsync(token);
                var current = fleet.Groups.SingleOrDefault(g => g.Id == scope)?.Revisions.LastOrDefault()?.Configuration;
                if (current == null || edit.Targets is not { Length: > 0 })
                {
                    throw new ArgumentException("Publish group routes and select rollout targets first.");
                }
                var names = Settings(scope).Host.Concat(state.Draft).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                CheckBindings(current.Bindings, names);
                var publish = new ControllerPublish(edit.ExpectedControllerRevision, scope, current with { MediaSources = state.Draft }, edit.Targets);
                await controller.PublishMediaAsync(publish, actor, token);
            }
            else
            {
                var sources = Catalog.Prepare(state.Draft);
                var publisher = services.GetRequiredService<IGatewaySnapshotPublisher>();
                var coordinator = GatewayPublicationCoordinator.For(publisher);
                await coordinator.Gate.WaitAsync(token);
                try
                {
                    var bindings = await services.GetRequiredService<IPluginConfigurationRepository>().GetBindingsAsync(token);
                    CheckBindings(bindings, sources.Keys.ToHashSet(StringComparer.Ordinal));
                    foreach (var plugin in publisher.Current.RouteExecutionPlans.Values.SelectMany(plan => plan.Plugins))
                    {
                        if (plugin.RuntimeConfig is MediaRoute route && !sources.ContainsKey(route.Source.Name))
                        {
                            throw new ArgumentException("A bound media source cannot be removed.");
                        }
                    }
                    await WriteAsync(scope, edit.ExpectedRevision, state with { Active = state.Draft, ActiveRevision = checked(edit.ExpectedRevision + 1) },
                        actor, "activate", token);
                    Catalog.Activate(sources);
                }
                finally
                {
                    coordinator.Gate.Release();
                }
            }
            return new { activated = true };
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void CheckBindings(IEnumerable<Storage.Entities.PluginBindingEntity> bindings, HashSet<string> names)
    {
        foreach (var binding in bindings.Where(b => b.PluginId.Equals("media", StringComparison.OrdinalIgnoreCase)))
        {
            var config = JsonSerializer.Deserialize<MediaBinding>(binding.ConfigJson, MediaCompiler.Json);
            if (config == null || !names.Contains(config.Source))
            {
                throw new ArgumentException("A bound media source cannot be removed.");
            }
        }
    }

    private async Task<MediaSourceState> ReadExpectedAsync(string scope, long expected, CancellationToken token)
    {
        var document = await Repository.ReadAsync(scope, token);
        if (expected != document.Revision)
        {
            throw new ControllerConflictException();
        }
        return MediaSourceState.From(document);
    }

    private async Task WriteAsync(string scope, long expected, MediaSourceState state, string actor, string action, CancellationToken token)
    {
        if (!await Repository.WriteAsync(scope, expected, JsonSerializer.Serialize(state), actor, action, token))
        {
            throw new ControllerConflictException();
        }
    }
}
