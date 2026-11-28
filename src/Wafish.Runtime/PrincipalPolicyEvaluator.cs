using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Plugins;

namespace Wafish.Runtime;

/// <summary>Transforms the principal after the policy evaluator selects its authentication schemes.</summary>
internal sealed class PrincipalPolicyEvaluator(IPolicyEvaluator inner, IGatewayPrincipalTransformer transformer, bool ownsInner) : IPolicyEvaluator, IDisposable, IAsyncDisposable
{
    private sealed record Failure(int Status);
    private int _disposed;
    public async Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context)
    {
        var result = await inner.AuthenticateAsync(policy, context);
        var error = transformer.Transform(context);
        context.Features.Set(error == null ? null : new Failure(error.Value));
        if (error != null) return AuthenticateResult.Fail("Principal transformation failed.");
        if (result.Succeeded)
            return AuthenticateResult.Success(new AuthenticationTicket(context.User, result.Properties!, result.Ticket!.AuthenticationScheme));
        return result;
    }

    public Task<PolicyAuthorizationResult> AuthorizeAsync(AuthorizationPolicy policy, AuthenticateResult authenticationResult,
        HttpContext context, object? resource)
    {
        if (context.Features.Get<Failure>() is { } failure)
            return Task.FromResult(failure.Status == 401 ? PolicyAuthorizationResult.Challenge() : PolicyAuthorizationResult.Forbid());
        return inner.AuthorizeAsync(policy, authenticationResult, context, resource);
    }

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

    public void Dispose()
    {
        if (ownsInner && Interlocked.Exchange(ref _disposed, 1) == 0 && inner is IDisposable disposable) disposable.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (!ownsInner || Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (inner is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
        else if (inner is IDisposable disposable) disposable.Dispose();
    }
}
