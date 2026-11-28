using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Wafish.Runtime.Management;
using Wafish.Storage;

namespace Wafish.Administration.Management;

public sealed class ControllerConflictException : Exception;
public sealed class GatewayNotEnrolledException : Exception;

/// <summary>Controller-owned configuration and explicit rollout. Every mutation is revision checked and audited.</summary>
public sealed class ControllerService(IControllerRepository repository, TimeProvider clock)
{
    public async Task<ControllerState> ReadAsync(CancellationToken cancellationToken = default)
    {
        var stored = await repository.ReadAsync(cancellationToken);
        var state = stored.Revision == 0 ? new ControllerState(0, [], []) : JsonSerializer.Deserialize<ControllerState>(stored.Json, ManagedConfigurationRules.Json)!;
        var observations = (await repository.ObservationsAsync(cancellationToken)).ToDictionary(r => r.Gateway);
        return state with { Gateways = state.Gateways.Select(g => observations.TryGetValue(g.Id, out var report)
            ? g with { Downloaded = report.Downloaded, Active = report.Active, Seen = report.Seen, Outcome = report.Outcome, Observation = report.Revision } : g).ToArray() };
    }
    public async Task<ControllerState> EnrollAsync(ControllerEnrollment request, string actor, CancellationToken cancellationToken = default)
    {
        if (!ManagedConfigurationRules.Id(request.Id) || !ManagedConfigurationRules.Id(request.Group) || request.Certificates is not { Length: >= 1 and <= 2 } ||
            request.Certificates.Any(c => c.Length != 64 || !c.All(char.IsAsciiHexDigit))) throw new ArgumentException("Enrollment requires SHA256 certificate fingerprints.");
        var state = await ExpectedAsync(request.ExpectedRevision, cancellationToken);
        var previous = state.Gateways.SingleOrDefault(g => g.Id == request.Id);
        if (previous is null && state.Gateways.Length >= 1000) throw new ArgumentException("Gateway capacity reached.");
        if (previous != null && previous.Group != request.Group) throw new ArgumentException("Gateway group changes require a new gateway identity.");
        var certificates = request.Certificates.Select(c => c.ToUpperInvariant()).Distinct().ToArray();
        if (state.Gateways.Any(g => g.Id != request.Id && g.Certificates.Intersect(certificates).Any())) throw new ArgumentException("Certificate already enrolled.");
        var gateway = previous is null ? new ControllerGateway(request.Id, request.Group, certificates, request.Revoked) : previous with { Certificates = certificates, Revoked = request.Revoked };
        return await SaveAsync(state with { Gateways = state.Gateways.Where(g => g.Id != request.Id).Append(gateway).ToArray() }, actor, "Enroll:" + request.Id, cancellationToken);
    }
    public async Task<ControllerState> PublishAsync(ControllerPublish request, string actor, CancellationToken cancellationToken = default)
    {
        ManagedConfigurationRules.Validate(request.Configuration);
        if (!ManagedConfigurationRules.Id(request.Group)) throw new ArgumentException("Invalid deployment group.");
        var state = await ExpectedAsync(request.ExpectedRevision, cancellationToken);
        var group = state.Groups.SingleOrDefault(g => g.Id == request.Group) ?? new(request.Group, 0, []);
        if (group.Revision == 0 && state.Groups.Length >= 100) throw new ArgumentException("Group capacity reached.");
        var revision = new ManagedRevision(group.Id, checked(group.Revision + 1), request.Configuration);
        var revisions = group.Revisions.Append(revision).ToArray();
        // Keep every assigned or active revision. Operators can remove obsolete unassigned history through retention.
        var pinned = state.Gateways.Where(g => g.Group == group.Id && !g.Revoked).SelectMany(g => new[] { g.Desired, g.Downloaded, g.Active }).ToHashSet();
        while (revisions.Length > 20)
        {
            var remove = revisions.FirstOrDefault(r => r.Revision != revision.Revision && !pinned.Contains(r.Revision));
            if (remove == null) throw new ArgumentException("Roll out existing revisions before publishing more history.");
            revisions = revisions.Where(r => r.Revision != remove.Revision).ToArray();
        }
        var updated = state with { Groups = state.Groups.Where(g => g.Id != group.Id).Append(group with { Revision = revision.Revision, Revisions = revisions }).ToArray() };
        return await SaveAsync(Target(updated, group.Id, revision.Revision, request.Targets), actor, "Publish:" + group.Id, cancellationToken);
    }
    public async Task<ControllerState> RolloutAsync(ControllerRollout request, string actor, CancellationToken cancellationToken = default)
    {
        var state = await ExpectedAsync(request.ExpectedRevision, cancellationToken);
        if (!state.Groups.Any(g => g.Id == request.Group && g.Revision == request.Revision))
            throw new ArgumentException("Rollout requires the latest revision. Publish old content as a new revision to roll back.");
        return await SaveAsync(Target(state, request.Group, request.Revision, request.Targets), actor, "Rollout:" + request.Group, cancellationToken);
    }
    public async Task<GatewayPoll> PollAsync(string id, X509Certificate2 certificate, GatewayReport report, CancellationToken cancellationToken = default)
    {
        if (report.Protocol != 1 || report.Desired < 0 || report.Downloaded < 0 || report.Active < 0 || report.Active > report.Downloaded ||
            report.Downloaded > report.Desired || report.Outcome is not ("waiting" or "active" or "rejected" or "storage-failed")) throw new ArgumentException("Invalid gateway report.");
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var state = await ReadAsync(cancellationToken);
            var gateway = Authenticate(state, id, certificate);
            if (report.Observation != gateway.Observation) throw new ControllerConflictException();
            if (report.Desired > gateway.Desired || report.Downloaded > gateway.Desired) throw new ArgumentException("Unassigned revision.");
            var group = state.Groups.SingleOrDefault(g => g.Id == gateway.Group);
            if (report.Active != 0 && group?.Revisions.Any(r => r.Revision == report.Active) != true) throw new ArgumentException("Unknown active revision.");
            var updated = gateway with { Downloaded = report.Downloaded, Active = report.Active, Seen = clock.GetUtcNow(), Outcome = report.Outcome, Observation = checked(gateway.Observation + 1) };
            try
            {
                if (!await repository.ReportAsync(new(id, updated.Observation, report.Desired, report.Downloaded, report.Active, updated.Seen!.Value, report.Outcome),
                    state.Revision, gateway.Observation, cancellationToken)) throw new ControllerConflictException();
                return new(1, gateway.Desired, gateway.Desired == 0 || gateway.Desired == report.Active ? null : group!.Revisions.Single(r => r.Revision == gateway.Desired), updated.Observation);
            }
            catch (ControllerConflictException) when (attempt < 3) { }
        }
        throw new ControllerConflictException();
    }
    public ControllerGateway Authenticate(ControllerState state, string id, X509Certificate2 certificate)
    {
        var now = clock.GetUtcNow();
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        var gateway = state.Gateways.SingleOrDefault(g => g.Id == id && !g.Revoked && g.Certificates.Contains(fingerprint));
        if (gateway == null || certificate.NotBefore.ToUniversalTime() > now || certificate.NotAfter.ToUniversalTime() <= now)
            throw new GatewayNotEnrolledException();
        // TLS verifies the infrastructure chain. Enrollment pins the exact leaf, independently of its subject name.
        var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SelectMany(e => e.EnhancedKeyUsages.Cast<Oid>()).ToArray();
        if (!usages.Any(o => o.Value == "1.3.6.1.5.5.7.3.2")) throw new GatewayNotEnrolledException();
        return gateway;
    }
    private static ControllerState Target(ControllerState state, string group, long revision, string[] targets)
    {
        if (targets is null || targets.Length > 1000 || targets.Distinct().Count() != targets.Length ||
            targets.Any(id => !state.Gateways.Any(g => g.Id == id && g.Group == group && !g.Revoked))) throw new ArgumentException("Invalid rollout targets.");
        return state with { Gateways = state.Gateways.Select(g => targets.Contains(g.Id) ? g with { Desired = revision } : g).ToArray() };
    }
    private async Task<ControllerState> ExpectedAsync(long expected, CancellationToken cancellationToken)
    {
        var state = await ReadAsync(cancellationToken);
        if (state.Revision != expected) throw new ControllerConflictException();
        return state;
    }
    private async Task<ControllerState> SaveAsync(ControllerState state, string actor, string operation, CancellationToken cancellationToken)
    {
        var next = state with { Revision = checked(state.Revision + 1) };
        if (!await repository.WriteAsync(new(next.Revision, JsonSerializer.Serialize(next with { Gateways = next.Gateways.Select(g => g with { Downloaded = 0, Active = 0, Seen = null, Outcome = "waiting", Observation = 0 }).ToArray() }, ManagedConfigurationRules.Json)), state.Revision, actor, operation, cancellationToken))
            throw new ControllerConflictException();
        return next;
    }
}
