using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Wafish.Dashboard.Infrastructure.Auth;

/// <summary>
/// Creates and verifies bounded WebAuthn ceremonies for the configured administration account.
/// </summary>
public interface IDashboardWebAuthnService
{
    /// <summary>
    /// Lists public credential descriptions.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    Task<DashboardWebAuthnCredentialsResponse> GetCredentialsAsync(CancellationToken cancellationToken);
    /// <summary>
    /// Begins enrollment after fresh password and configured TOTP verification.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="request">The request used for dashboard web authn.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<DashboardWebAuthnCeremonyResponse> BeginEnrollmentAsync(HttpContext context, DashboardWebAuthnEnrollmentRequest request, CancellationToken cancellationToken);
    /// <summary>
    /// Verifies and stores an enrolled authenticator.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="request">The request used for dashboard web authn.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<DashboardWebAuthnCredentialResponse> CompleteEnrollmentAsync(HttpContext context, DashboardWebAuthnCompletionRequest request, CancellationToken cancellationToken);
    /// <summary>
    /// Begins a browser-bound sign-in ceremony.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="request">The request used for dashboard web authn.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<DashboardWebAuthnCeremonyResponse> BeginLoginAsync(HttpContext context, DashboardWebAuthnLoginRequest request, CancellationToken cancellationToken);
    /// <summary>
    /// Verifies an assertion, persists its counter, and creates a host-local JWT session.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="request">The request used for dashboard web authn.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<DashboardWebAuthnLoginResponse> CompleteLoginAsync(HttpContext context, DashboardWebAuthnCompletionRequest request, CancellationToken cancellationToken);
    /// <summary>
    /// Removes a credential after fresh password and configured TOTP verification.
    /// </summary>
    /// <param name="context">The HTTP context that carries the request and response.</param>
    /// <param name="request">The request used for dashboard web authn.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    Task<bool> RemoveAsync(HttpContext context, DashboardWebAuthnRemovalRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Fresh credential proof and a display name for authenticator enrollment.
/// </summary>
/// <param name="Name">The name included in this dashboard web authn enrollment request.</param>
/// <param name="Password">The password included in this dashboard web authn enrollment request.</param>
/// <param name="TwoFactorCode">The two factor code included in this dashboard web authn enrollment request.</param>
public sealed record DashboardWebAuthnEnrollmentRequest(
    [Required, StringLength(64, MinimumLength = 1)] string Name,
    [Required, StringLength(1024)] string Password,
    [StringLength(16)] string? TwoFactorCode);
/// <summary>
/// The configured account requesting authenticator sign-in.
/// </summary>
/// <param name="Username">The username included in this dashboard web authn login request.</param>
public sealed record DashboardWebAuthnLoginRequest([Required, StringLength(256)] string Username);
/// <summary>
/// An authenticator response and its single-use challenge identifier.
/// </summary>
/// <param name="ChallengeId">The challenge ID included in this dashboard web authn completion request.</param>
/// <param name="Credential">The credential included in this dashboard web authn completion request.</param>
/// <param name="TwoFactorCode">The two factor code included in this dashboard web authn completion request.</param>
public sealed record DashboardWebAuthnCompletionRequest(
    [Required, StringLength(43, MinimumLength = 43)] string ChallengeId,
    JsonElement Credential, [StringLength(16)] string? TwoFactorCode);
/// <summary>
/// Fresh credential proof authorizing removal of an authenticator.
/// </summary>
/// <param name="CredentialId">The credential ID included in this dashboard web authn removal request.</param>
/// <param name="Password">The password included in this dashboard web authn removal request.</param>
/// <param name="TwoFactorCode">The two factor code included in this dashboard web authn removal request.</param>
public sealed record DashboardWebAuthnRemovalRequest(
    [Required, StringLength(1366)] string CredentialId,
    [Required, StringLength(1024)] string Password,
    [StringLength(16)] string? TwoFactorCode);
/// <summary>
/// Browser options and the server-enforced ceremony expiry.
/// </summary>
/// <param name="Code">The code included in this dashboard web authn ceremony response.</param>
/// <param name="ChallengeId">The challenge ID included in this dashboard web authn ceremony response.</param>
/// <param name="Options">The options included in this dashboard web authn ceremony response.</param>
/// <param name="RequiresTwoFactor">The requires two factor included in this dashboard web authn ceremony response.</param>
/// <param name="ExpiresUtc">The expires UTC included in this dashboard web authn ceremony response.</param>
public sealed record DashboardWebAuthnCeremonyResponse(int Code, string ChallengeId, JsonElement Options, bool RequiresTwoFactor, DateTimeOffset ExpiresUtc);
/// <summary>
/// A credential description without its public key or assertion data.
/// </summary>
/// <param name="Id">The ID included in this dashboard web authn credential response.</param>
/// <param name="Name">The name included in this dashboard web authn credential response.</param>
/// <param name="CreatedUtc">The created UTC included in this dashboard web authn credential response.</param>
/// <param name="LastUsedUtc">The last used UTC included in this dashboard web authn credential response.</param>
public sealed record DashboardWebAuthnCredentialResponse(string Id, string Name, DateTimeOffset CreatedUtc, DateTimeOffset? LastUsedUtc);
/// <summary>
/// Configured availability and registered authenticators.
/// </summary>
/// <param name="Code">The code included in this dashboard web authn credentials response.</param>
/// <param name="Enabled">Whether to enable dashboard web authn credentials response.</param>
/// <param name="Credentials">The credentials included in this dashboard web authn credentials response.</param>
public sealed record DashboardWebAuthnCredentialsResponse(int Code, bool Enabled, IReadOnlyList<DashboardWebAuthnCredentialResponse> Credentials);
/// <summary>
/// A verified host-local administration session.
/// </summary>
/// <param name="Code">The code included in this dashboard web authn login response.</param>
/// <param name="Token">The token included in this dashboard web authn login response.</param>
/// <param name="ExpiresUtc">The expires UTC included in this dashboard web authn login response.</param>
public sealed record DashboardWebAuthnLoginResponse(int Code, string Token, DateTimeOffset ExpiresUtc);

/// <summary>
/// Signals a dashboard web authn failure to the caller.
/// </summary>
/// <param name="status">The status included in this dashboard web authn exception.</param>
/// <param name="message">The diagnostic or user-facing text to report.</param>
internal sealed class DashboardWebAuthnException(int status, string message) : Exception(message)
{
    internal int Status { get; } = status;
}
