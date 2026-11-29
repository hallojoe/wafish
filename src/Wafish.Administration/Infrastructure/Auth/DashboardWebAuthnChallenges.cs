using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;

namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Keeps pending WebAuthn challenges available until they are consumed or expire.
/// </summary>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
internal sealed class DashboardWebAuthnChallenges(TimeProvider clock)
{
    internal const int Capacity = 1024;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly object _gate = new();
    private readonly Dictionary<string, Challenge> _items = new(StringComparer.Ordinal);

    /// <summary>
    /// Holds the data needed to complete an operation in the dashboard web authn challenges.
    /// </summary>
    /// <param name="Operation">The operation included in this challenge.</param>
    /// <param name="Account">The account included in this challenge.</param>
    /// <param name="Owner">The owner included in this challenge.</param>
    /// <param name="SessionGeneration">The session generation included in this challenge.</param>
    /// <param name="CredentialGeneration">The credential generation included in this challenge.</param>
    /// <param name="Options">The options included in this challenge.</param>
    /// <param name="Name">The name included in this challenge.</param>
    /// <param name="Started">The started included in this challenge.</param>
    internal sealed record Challenge(string Operation, string Account, string? Owner, long SessionGeneration,
        long CredentialGeneration, object Options, string? Name, long Started);

    /// <summary>
    /// Adds dashboard web authn challenges to the current configuration or collection.
    /// </summary>
    /// <param name="operation">The operation used for dashboard web authn challenges.</param>
    /// <param name="account">The account used for dashboard web authn challenges.</param>
    /// <param name="owner">The owner used for dashboard web authn challenges.</param>
    /// <param name="sessionGeneration">The session generation used for dashboard web authn challenges.</param>
    /// <param name="credentialGeneration">The credential generation used for dashboard web authn challenges.</param>
    /// <param name="options">The options used for dashboard web authn challenges.</param>
    /// <param name="name">The optional name for this operation.</param>
    internal string Add(string operation, string account, string? owner, long sessionGeneration,
        long credentialGeneration, object options, string? name = null)
    {
        lock (_gate)
        {
            foreach (var expired in _items.Where(item => clock.GetElapsedTime(item.Value.Started) >= Lifetime).Select(item => item.Key).ToArray())
            {
                _items.Remove(expired);
            }

            if (_items.Count >= Capacity)
            {
                throw new InvalidOperationException("WebAuthn challenge capacity reached. Retry later.");
            }

            var id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            _items.Add(id, new(operation, account, owner, sessionGeneration, credentialGeneration, options, name, clock.GetTimestamp()));
            return id;
        }
    }

    /// <summary>
    /// Handles take dashboard web authn challenges.
    /// </summary>
    /// <param name="id">The ID used for dashboard web authn challenges.</param>
    /// <param name="operation">The operation used for dashboard web authn challenges.</param>
    /// <param name="account">The account used for dashboard web authn challenges.</param>
    /// <param name="owner">The owner used for dashboard web authn challenges.</param>
    internal Challenge? Take(string? id, string operation, string account, string? owner)
    {
        lock (_gate)
        {
            if (id is not { Length: 43 } || !_items.Remove(id, out var challenge))
            {
                return null;
            }

            return clock.GetElapsedTime(challenge.Started) < Lifetime && challenge.Operation == operation
                                                                      && challenge.Account == account && challenge.Owner == owner ? challenge : null;
        }
    }
}
