namespace Wafish.Services;

/// <summary>Host-local support for policies that must run before endpoint responses.</summary>
public sealed class RoutePolicyPipelineSupport
{
    private int _disabled;
    private int _principalDisabled;
    public bool Enabled => Volatile.Read(ref _disabled) == 0;
    public void Disable() => Interlocked.Exchange(ref _disabled, 1);
    public void DisablePrincipalTransformation() => Interlocked.Exchange(ref _principalDisabled, 1);
    public void RequirePrincipalTransformation()
    {
        RequireEnabled();
        if (Volatile.Read(ref _principalDisabled) != 0)
            throw new ArgumentException("Principal transformation requires built-in authentication and authorization integration.");
    }
    public void RequireEnabled()
    {
        if (!Enabled) throw new ArgumentException("Route endpoint policies require the built-in Wafish proxy pipeline.");
    }
}
