using Wafish.Runtime.Management;

namespace Wafish.Administration.Management;

/// <summary>
/// Keeps short-lived inspection requests and their results in controller memory.
/// </summary>
internal sealed class ControllerInspections : IDisposable
{
    private sealed record Entry(Guid Id, string Gateway, string Owner, DateTimeOffset Expires, GatewayInspection? Result);
    private readonly TimeProvider clock;
    private readonly ITimer _cleanup;

    /// <summary>
    /// Starts periodic removal of expired inspection data.
    /// </summary>
    /// <param name="clock">The controller clock.</param>
    public ControllerInspections(TimeProvider clock)
    {
        this.clock = clock;
        _cleanup = clock.CreateTimer(_ => Prune(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <inheritdoc/>
    public void Dispose() => _cleanup.Dispose();

    /// <summary>
    /// Releases expired snapshots even when operators stop polling.
    /// </summary>
    private void Prune()
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            foreach (var entry in _requests.Values.Where(r => r.Expires <= now).ToArray())
            {
                _requests.Remove(entry.Id);
            }
            foreach (var pair in _supported.Where(p => p.Value <= now.AddMinutes(-15)).ToArray())
            {
                _supported.Remove(pair.Key);
            }
        }
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _requests = [];
    private readonly Dictionary<string, DateTimeOffset> _supported = [];

    /// <summary>
    /// Negotiates inspection support during an authenticated configuration poll.
    /// </summary>
    /// <param name="gateway">The authenticated gateway identifier.</param>
    /// <param name="supports">Whether this gateway advertised inspection version one.</param>
    internal Guid? Poll(string gateway, bool supports)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (!supports)
            {
                _supported.Remove(gateway);
                return null;
            }
            _supported[gateway] = now;
            return _requests.Values.FirstOrDefault(r => r.Gateway == gateway && r.Result == null && r.Expires > now)?.Id;
        }
    }

    /// <summary>
    /// Starts a request or returns the operator's existing pending request.
    /// </summary>
    /// <param name="gateway">The enrolled gateway status.</param>
    /// <param name="owner">The authenticated operator identity.</param>
    internal object Start(ControllerGateway gateway, string owner)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (gateway.Seen == null || gateway.Seen <= now.AddMinutes(-15))
            {
                return new { status = "offline" };
            }
            if (!_supported.TryGetValue(gateway.Id, out var seen) || seen <= now.AddMinutes(-15))
            {
                return new { status = "unsupported" };
            }
            foreach (var request in _requests.Values.Where(r => r.Expires <= now).ToArray())
            {
                _requests.Remove(request.Id);
            }
            var pending = _requests.Values.FirstOrDefault(r => r.Owner == owner && r.Gateway == gateway.Id && r.Result == null);
            if (pending != null)
            {
                return new { status = "pending", pending.Id, pending.Expires };
            }
            if (_requests.Count >= 64)
            {
                return new { status = "busy" };
            }
            var entry = new Entry(Guid.NewGuid(), gateway.Id, owner, now.AddMinutes(10), null);
            _requests.Add(entry.Id, entry);
            return new { status = "pending", entry.Id, entry.Expires };
        }
    }

    /// <summary>
    /// Accepts one result for an authenticated gateway with a live request.
    /// </summary>
    /// <param name="gateway">The authenticated gateway identifier.</param>
    /// <param name="id">The request identifier.</param>
    /// <param name="result">The bounded operational snapshot.</param>
    internal bool Complete(string gateway, Guid id, GatewayInspection result)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (!_requests.TryGetValue(id, out var entry) || entry.Gateway != gateway || entry.Expires <= now)
            {
                return false;
            }
            if (entry.Result == null)
            {
                _requests[id] = entry with { Result = result, Expires = now.AddMinutes(5) };
            }
            return true;
        }
    }

    /// <summary>
    /// Returns a live result only to its requester.
    /// </summary>
    /// <param name="gateway">The selected gateway.</param>
    /// <param name="owner">The authenticated operator identity.</param>
    /// <param name="id">The inspection request identifier.</param>
    internal object Read(string gateway, string owner, Guid id)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(id, out var entry) || entry.Gateway != gateway || entry.Owner != owner || entry.Expires <= clock.GetUtcNow())
            {
                return new { status = "expired" };
            }
            return new { status = entry.Result == null ? "pending" : "complete", entry.Expires, entry.Result };
        }
    }
}
