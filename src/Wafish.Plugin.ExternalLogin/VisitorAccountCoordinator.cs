using Wafish.Storage;
namespace Wafish.Plugin.ExternalLogin;

/// <summary>
/// A persistent Redis fence blocks sessions until the idempotent account mutation is acknowledged.
/// </summary>
/// <param name="repository">The repository used to access visitor account link data.</param>
/// <param name="sessions">The store that maintains Redis visitor session data.</param>
internal sealed class VisitorAccountCoordinator(IVisitorAccountLinkRepository repository, RedisVisitorSessionStore sessions)
{
    /// <summary>
    /// Reads visitor account coordinator for the current operation.
    /// </summary>
    /// <param name="site">The site used for visitor account coordinator.</param>
    /// <param name="account">The account used for visitor account coordinator.</param>
    /// <param name="token">A token that cancels the read.</param>
    internal Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken token) => repository.ReadAsync(site, account, token);

    /// <summary>
    /// Handles change visitor account coordinator.
    /// </summary>
    /// <param name="siteId">The site ID used for visitor account coordinator.</param>
    /// <param name="mutation">The mutation used for visitor account coordinator.</param>
    /// <param name="token">A token that cancels the operation.</param>
    internal async Task<VisitorAccountMutationResult?> ChangeAsync(string siteId, VisitorAccountMutation mutation, CancellationToken token)
    {
        if (!await sessions.BeginAccountChangeAsync(mutation))
        {
            return null;
        }

        return await FinishAsync(siteId, mutation, token);
    }

    /// <summary>
    /// Handles recover visitor account coordinator.
    /// </summary>
    /// <param name="siteId">The site ID used for visitor account coordinator.</param>
    /// <param name="site">The site used for visitor account coordinator.</param>
    /// <param name="account">The account used for visitor account coordinator.</param>
    /// <param name="token">A token that cancels the operation.</param>
    internal async Task RecoverAsync(string siteId, string site, string account, CancellationToken token)
    {
        if (await sessions.PendingAccountChangeAsync(site, account) is { } pending)
        {
            await FinishAsync(siteId, pending, token);
        }
    }

    /// <summary>
    /// Handles finish visitor account coordinator.
    /// </summary>
    /// <param name="siteId">The site ID used for visitor account coordinator.</param>
    /// <param name="mutation">The mutation used for visitor account coordinator.</param>
    /// <param name="token">A token that cancels the operation.</param>
    private async Task<VisitorAccountMutationResult> FinishAsync(string siteId, VisitorAccountMutation mutation, CancellationToken token)
    {
        // Never clear a fence after an uncertain failure. A later login repeats this exact operation safely.
        var result = await repository.ApplyAsync(mutation, token);
        await sessions.FinishAccountChangeAsync(siteId, mutation, result.Snapshot?.Account.Revision ?? checked(mutation.ExpectedRevision + 1));
        return result;
    }
}
