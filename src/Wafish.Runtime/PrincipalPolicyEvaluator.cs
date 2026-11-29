using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugins;

namespace Wafish.Runtime;

/// <summary>
/// Transforms the principal after the policy evaluator selects its authentication schemes.
/// </summary>
/// <param name="inner">The inner included in this principal policy evaluator.</param>
/// <param name="transformer">The transformer included in this principal policy evaluator.</param>
/// <param name="ownsInner">The owns inner included in this principal policy evaluator.</param>
internal sealed class PrincipalPolicyEvaluator(IPolicyEvaluator inner, IGatewayPrincipalTransformer transformer, bool ownsInner) : IPolicyEvaluator, IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Groups the values that describe failure.
    /// </summary>
    /// <param name="Status">The status included in this failure.</param>
    private sealed record Failure(int Status);
    private int _disposed;

    /// <inheritdoc/>
    public async Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context)
    {
        var result = await inner.AuthenticateAsync(policy, context);
        var error = transformer.Transform(context);
        context.Features.Set(error == null ? null : new Failure(error.Value));
        if (error != null)
        {
            return AuthenticateResult.Fail("Principal transformation failed.");
        }

        if (result.Succeeded)
        {
            return AuthenticateResult.Success(new AuthenticationTicket(context.User, result.Properties!, result.Ticket!.AuthenticationScheme));
        }

        return result;
    }

    /// <inheritdoc/>
    public Task<PolicyAuthorizationResult> AuthorizeAsync(AuthorizationPolicy policy, AuthenticateResult authenticationResult,
        HttpContext context, object? resource)
    {
        if (context.Features.Get<Failure>() is { } failure)
        {
            return Task.FromResult(failure.Status == 401 ? PolicyAuthorizationResult.Challenge() : PolicyAuthorizationResult.Forbid());
        }

        return inner.AuthorizeAsync(policy, authenticationResult, context, resource);
    }

    /// <summary>
    /// Registers principal policy evaluator so callers can use it.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    internal static void Register(IServiceCollection services)
    {
        var registration = services.Last(s => s.ServiceType == typeof(IPolicyEvaluator));
        services.Remove(registration);
        services.Add(new ServiceDescriptor(typeof(IPolicyEvaluator), provider =>
        {
            var inner = registration.ImplementationInstance as IPolicyEvaluator ??
                (IPolicyEvaluator?)registration.ImplementationFactory?.Invoke(provider) ??
                (IPolicyEvaluator)ActivatorUtilities.CreateInstance(provider, registration.ImplementationType!);
            return new PrincipalPolicyEvaluator(inner, provider.GetRequiredService<IGatewayPrincipalTransformer>(), registration.ImplementationInstance == null);
        }, registration.Lifetime));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (ownsInner && Interlocked.Exchange(ref _disposed, 1) == 0 && inner is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (!ownsInner || Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (inner is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
        else if (inner is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
