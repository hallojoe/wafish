using Microsoft.Extensions.DependencyInjection;

namespace Wafish.Dashboard.Infrastructure.Plugin;

/// <summary>
/// A domain generation without service providers or plugin-owned exception objects.
/// </summary>
/// <param name="Generation">The generation included in this plugin domain diagnostic.</param>
/// <param name="ActiveRequests">The active requests included in this plugin domain diagnostic.</param>
/// <param name="Retiring">The retiring included in this plugin domain diagnostic.</param>
/// <param name="RetirementSeconds">The retirement in seconds.</param>
/// <param name="State">The state included in this plugin domain diagnostic.</param>
public sealed record PluginDomainDiagnostic(long Generation, int ActiveRequests, bool Retiring, double RetirementSeconds, string State);

/// <summary>
/// Defines the operations that callers use for plugin drain diagnostics.
/// </summary>
public interface IPluginDrainDiagnostics
{
    /// <summary>
    /// Returns drain snapshot for the current operation.
    /// </summary>
    IReadOnlyList<PluginDomainDiagnostic> GetDrainSnapshot();
}

public sealed partial class PluginRuntimeDomainManager : IPluginDrainDiagnostics
{
    private long _generation;
    private readonly Dictionary<PluginRuntimeDomain, long> _draining = [];
    private readonly Queue<PluginDomainDiagnostic> _drainFailures = [];
    private readonly TimeProvider _drainClock;
    private TimeProvider DrainClock => _drainClock;

    /// <inheritdoc/>
    public IReadOnlyList<PluginDomainDiagnostic> GetDrainSnapshot()
    {
        lock (_lifecycleGate)
        {
            var result = new List<PluginDomainDiagnostic>();
            if (!_stopping)
            {
                result.Add(new(Current.Generation, Current.ActiveRequests, false, 0, "Active"));
            }

            foreach (var (domain, since) in _draining)
            {
                result.Add(new(domain.Generation, domain.ActiveRequests, true, DrainClock.GetElapsedTime(since).TotalSeconds,
                    domain.ActiveRequests > 0 ? "Draining" : "Disposing"));
            }

            result.AddRange(_drainFailures);
            return result;
        }
    }

    /// <summary>
    /// Handles complete drain.
    /// </summary>
    /// <param name="domain">The domain used for plugin runtime domain manager.</param>
    /// <param name="failed">The failed used for plugin runtime domain manager.</param>
    private void CompleteDrain(PluginRuntimeDomain domain, bool failed)
    {
        lock (_lifecycleGate)
        {
            if (!_draining.Remove(domain, out var since))
            {
                return;
            }

            if (!failed)
            {
                return;
            }

            if (_drainFailures.Count == 100)
            {
                _drainFailures.Dequeue();
            }

            _drainFailures.Enqueue(new(domain.Generation, domain.ActiveRequests, true, DrainClock.GetElapsedTime(since).TotalSeconds, "Failed"));
        }
    }
}
