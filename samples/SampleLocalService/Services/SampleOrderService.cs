using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SampleLocalService.Services;

/// <summary>
/// Defines the order operations that the sample backend exposes.
/// </summary>
public interface ISampleOrderService
{
    /// <summary>
    /// Creates sample order from the supplied inputs.
    /// </summary>
    /// <param name="key">The key used for sample order.</param>
    /// <param name="request">The request used for sample order.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    SampleOrderResult Create(string key, CreateSampleOrderRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Returns sample order for the current operation.
    /// </summary>
    /// <param name="id">The ID used for sample order.</param>
    /// <param name="cancellationToken">A token that cancels the read.</param>
    SampleOrderResponse? Get(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// Atomically retains bounded synthetic orders within one backend process.
/// </summary>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
/// <param name="identity">The identity included in this sample order.</param>
public sealed class SampleOrderService(TimeProvider clock, SampleInstanceIdentity identity) : ISampleOrderService
{
    public const int Capacity = 1024;
    public static readonly TimeSpan Retention = TimeSpan.FromMinutes(5);
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Holds one item managed by the sample order service.
    /// </summary>
    /// <param name="Request">The request included in this entry.</param>
    /// <param name="Order">The order included in this entry.</param>
    /// <param name="Created">The created included in this entry.</param>
    private sealed record Entry(CreateSampleOrderRequest Request, SampleOrderResponse Order, long Created);

    /// <summary>
    /// Tests for the valid key condition.
    /// </summary>
    /// <param name="key">The key used for sample order.</param>
    public static bool IsValidKey(string? key) => key is { Length: >= 16 and <= 64 } &&
        key.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    /// <inheritdoc/>
    public SampleOrderResult Create(string key, CreateSampleOrderRequest request, CancellationToken cancellationToken)
    {
        if (!IsValidKey(key) || request.Product is not ("sample-widget" or "sample-gadget") || request.Quantity is < 1 or > 100)
        {
            throw new ArgumentException("Use a bounded synthetic order and idempotency key.");
        }

        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = clock.GetTimestamp();
            Prune(now);
            if (_entries.TryGetValue(key, out var existing))
            {
                return existing.Request == request ? new(SampleOrderOutcome.Replayed, existing.Order) : new(SampleOrderOutcome.Conflict, null);
            }

            if (_entries.Count == Capacity)
            {
                var remaining = _entries.Values.Min(entry => (Retention - clock.GetElapsedTime(entry.Created, now)).TotalSeconds);
                return new(SampleOrderOutcome.Capacity, null, Math.Max(1, (int)Math.Ceiling(remaining)));
            }

            var created = clock.GetUtcNow();
            var order = new SampleOrderResponse(Guid.NewGuid(), request.Product, request.Quantity, identity.Value, created, created + Retention);
            _entries.Add(key, new(request, order, now));
            return new(SampleOrderOutcome.Created, order);
        }
    }

    /// <inheritdoc/>
    public SampleOrderResponse? Get(Guid id, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Prune(clock.GetTimestamp());
            return _entries.Values.FirstOrDefault(entry => entry.Order.Id == id)?.Order;
        }
    }

    /// <summary>
    /// Handles prune sample order.
    /// </summary>
    /// <param name="now">The now used for sample order.</param>
    private void Prune(long now)
    {
        foreach (var key in _entries.Where(pair => clock.GetElapsedTime(pair.Value.Created, now) >= Retention).Select(pair => pair.Key).ToArray())
        {
            _entries.Remove(key);
        }
    }
}

/// <summary>
/// Lists the supported values for sample order outcome.
/// </summary>
public enum SampleOrderOutcome { Created, Replayed, Conflict, Capacity }
/// <summary>
/// Reports the outcome of a sample order operation.
/// </summary>
/// <param name="Outcome">The outcome included in this sample order result.</param>
/// <param name="Order">The order included in this sample order result.</param>
/// <param name="RetryAfterSeconds">The retry after in seconds.</param>
public sealed record SampleOrderResult(SampleOrderOutcome Outcome, SampleOrderResponse? Order, int RetryAfterSeconds = 0);

/// <summary>
/// A synthetic product and quantity. No customer, payment, or delivery data is accepted.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateSampleOrderRequest
{
    [Required, AllowedValues("sample-widget", "sample-gadget")] public string? Product { get; init; }
    [Range(1, 100)] public int Quantity { get; init; }
}

/// <summary>
/// A process-local synthetic order retained for five minutes.
/// </summary>
/// <param name="Id">The ID included in this sample order response.</param>
/// <param name="Product">The product included in this sample order response.</param>
/// <param name="Quantity">The quantity included in this sample order response.</param>
/// <param name="Instance">The instance included in this sample order response.</param>
/// <param name="CreatedAt">The created at included in this sample order response.</param>
/// <param name="ExpiresAt">The expires at included in this sample order response.</param>
public sealed record SampleOrderResponse(Guid Id, string Product, int Quantity, string Instance, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>
/// Provides extension methods to configure sample order in the host.
/// </summary>
public static class SampleOrderExtensions
{
    /// <summary>
    /// Adds sample orders to the current configuration or collection.
    /// </summary>
    /// <param name="services">The host service collection that receives the registrations.</param>
    public static IServiceCollection AddSampleOrders(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ISampleOrderService, SampleOrderService>();
        services.AddProblemDetails();
        services.AddExceptionHandler<Middleware.SampleRequestExceptionHandler>();
        services.AddOpenApi();
        return services;
    }
}
