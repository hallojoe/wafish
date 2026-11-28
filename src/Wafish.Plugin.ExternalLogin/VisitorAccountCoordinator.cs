using Wafish.Storage;
namespace Wafish.Plugin.ExternalLogin;

/// <summary>A persistent Redis fence blocks sessions until the idempotent account mutation is acknowledged.</summary>
internal sealed class VisitorAccountCoordinator(IVisitorAccountLinkRepository repository, RedisVisitorSessionStore sessions)
{
    internal Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken token) => repository.ReadAsync(site, account, token);
    internal async Task<VisitorAccountMutationResult?> ChangeAsync(string siteId, VisitorAccountMutation mutation, CancellationToken token)
    {
        if (!await sessions.BeginAccountChangeAsync(mutation)) return null;
        return await FinishAsync(siteId, mutation, token);
    }
    internal async Task RecoverAsync(string siteId, string site, string account, CancellationToken token)
    {
        if (await sessions.PendingAccountChangeAsync(site, account) is { } pending) await FinishAsync(siteId, pending, token);
    }
    private async Task<VisitorAccountMutationResult> FinishAsync(string siteId, VisitorAccountMutation mutation, CancellationToken token)
    {
        // Never clear a fence after an uncertain failure. A later login repeats this exact operation safely.
        var result = await repository.ApplyAsync(mutation, token);
        await sessions.FinishAccountChangeAsync(siteId, mutation, result.Snapshot?.Account.Revision ?? checked(mutation.ExpectedRevision + 1));
        return result;
    }
}
