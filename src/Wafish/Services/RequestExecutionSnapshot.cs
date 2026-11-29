namespace Wafish.Services;

/// <summary>
/// Immutable configuration shared by one internal execution flow.
/// </summary>
public static class RequestExecutionSnapshot
{
    private static readonly AsyncLocal<GatewaySnapshot?> Ambient = new();
    public static GatewaySnapshot? Current => Ambient.Value;

    /// <summary>
    /// Pins the supplied configuration snapshot until the returned scope ends.
    /// </summary>
    /// <param name="snapshot">The active snapshot selected when the request started.</param>
    public static IDisposable Enter(GatewaySnapshot snapshot)
    {
        var previous = Ambient.Value;
        Ambient.Value = snapshot;
        return new Scope(previous);
    }

    /// <summary>
    /// Restores the previous request snapshot when the current scope ends.
    /// </summary>
    /// <param name="previous">The compiled routes, clusters, and policies to use for this operation.</param>
    private sealed class Scope(GatewaySnapshot? previous) : IDisposable
    {
        private bool _disposed;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Ambient.Value = previous;
        }
    }
}
