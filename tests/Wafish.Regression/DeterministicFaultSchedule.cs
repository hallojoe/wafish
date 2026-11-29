using System.Collections.Concurrent;
using System.Text.Json;

/// <summary>
/// Named barriers and a recorded seed replace timing-based fault injection.
/// </summary>
/// <param name="name">The name included in this deterministic fault schedule.</param>
/// <param name="seed">The seed included in this deterministic fault schedule.</param>
internal sealed class DeterministicFaultSchedule(string name, int seed)
{
    private readonly ConcurrentDictionary<string, Gate> _gates = new(StringComparer.Ordinal);
    private readonly List<string> _steps = [];
    private readonly object _gate = new();
    public int Seed => seed;

    /// <summary>
    /// Records deterministic fault schedule for later reporting.
    /// </summary>
    /// <param name="step">The step used for deterministic fault schedule.</param>
    public void Record(string step)
    {
        lock (_gate)
            _steps.Add(step);
    }

    /// <summary>
    /// Handles hold deterministic fault schedule.
    /// </summary>
    /// <param name="step">The step used for deterministic fault schedule.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public async Task HoldAsync(string step, CancellationToken cancellationToken = default)
    {
        var gate = _gates.GetOrAdd(step, _ => new());
        Record("arrive:" + step);
        gate.Arrived.TrySetResult();

        try
        {
            await gate.Released.Task.WaitAsync(cancellationToken);
            Record("continue:" + step);
        }
        catch (OperationCanceledException)
        {
            Record("cancel:" + step);
            throw;
        }
    }

    /// <summary>
    /// Waits for the expected deterministic fault schedule state.
    /// </summary>
    /// <param name="step">The step used for deterministic fault schedule.</param>
    public Task WaitAsync(string step) => _gates.GetOrAdd(step, _ => new()).Arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));

    /// <summary>
    /// Releases deterministic fault schedule so it can be reused or cleaned up.
    /// </summary>
    /// <param name="step">The step used for deterministic fault schedule.</param>
    public void Release(string step)
    {
        Record("release:" + step);
        _gates.GetOrAdd(step, _ => new()).Released.TrySetResult();
    }

    /// <summary>
    /// Runs deterministic fault schedule for the supplied inputs.
    /// </summary>
    /// <param name="action">The action used for deterministic fault schedule.</param>
    public async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        finally
        {
            var context = RegressionCaseDiagnostics.Current;
            string[] operations;
            lock (_gate)
                operations = _steps.ToArray();

            var trace = JsonSerializer.SerializeToElement(new
            {
                name,
                seed,
                operations,
                replay = "dotnet run --project tests/Wafish.Regression -c Release -- --case " + JsonSerializer.Serialize(context?.CaseName) + " --seed " + seed
            });
            context?.Traces.Enqueue(trace);
        }
    }

    /// <summary>
    /// Arranges deterministic fault schedule in the order used by the caller.
    /// </summary>
    /// <param name="operations">The operations used for deterministic fault schedule.</param>
    public string[] Order(params string[] operations)
    {
        var result = operations.ToArray();
        var random = new Random(seed);

        for (var i = result.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (result[i], result[j]) = (result[j], result[i]);
        }

        return result;
    }
    public static IEnumerable<int> Seeds => RegressionCaseDiagnostics.Current?.Seed is { } selected ? [selected] : [17, 91, 2026];

    /// <summary>
    /// Coordinates gate operations for the test host.
    /// </summary>
    private sealed class Gate
    {
        public TaskCompletionSource Arrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
