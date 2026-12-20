using Microsoft.Extensions.Options;
using Wafish.Dashboard.Infrastructure;
using Wafish.Dashboard.Infrastructure.Deployment;
using Wafish.Ingress;
using Wafish.Ingress.Adapter;
using Wafish.Ingress.Administration;
using Wafish.Services;

namespace SampleGateway;

/// <summary>Opt-in reconciliation for the restricted development-only native ingress fixture.</summary>
internal sealed class NativeIngressReconciliationWorker(
    GatewayIngressSynchronizer synchronizer,
    IOptions<DeploymentOptions> deployment,
    IOptions<DashboardOptions> dashboard,
    IHostApplicationLifetime lifetime,
    IConfigChangeAuditLog audit,
    ILogger<NativeIngressReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken);

        IngressReconciliationOutcome? previousOutcome = null;
        var delay = TimeSpan.FromSeconds(5);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var options = deployment.Value;
                if (dashboard.Value.Auth.AuthMode == DashboardAuthMode.None ||
                    !options.ResolvedEndpoints.Any(endpoint => endpoint.IpAddress == "127.0.0.1" &&
                        IngressAdministrationEndpoints.HasDedicatedLoopbackProxy(options, synchronizer.ProxyOrigin, endpoint.Port)))
                {
                    throw new InvalidOperationException("Dedicated authenticated split topology required.");
                }

                var result = await synchronizer.ReconcileAsync(stoppingToken);
                if (result.Outcome == IngressReconciliationOutcome.Applied)
                {
                    audit.RecordSuccess("IngressReconcile", synchronizer.Provider, "native-ingress-worker", after: result.Status);
                }
                else if (result.Outcome != previousOutcome &&
                         result.Outcome is IngressReconciliationOutcome.DriftDetected or IngressReconciliationOutcome.Unverified
                             or IngressReconciliationOutcome.ManualSynchronizationRequired)
                {
                    audit.RecordFailure("IngressReconcile", synchronizer.Provider, result.Outcome.ToString(), "native-ingress-worker");
                }

                previousOutcome = result.Outcome;
                delay = result.Outcome is IngressReconciliationOutcome.Applied or IngressReconciliationOutcome.Observed
                    ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(30);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // Do not log native payloads, endpoints or credentials from provider errors.
                logger.LogWarning("Native ingress reconciliation was not confirmed ({ErrorType}).", exception.GetType().Name);
                if (previousOutcome != IngressReconciliationOutcome.Unverified)
                {
                    audit.RecordFailure("IngressReconcile", synchronizer.Provider, "Reconciliation not confirmed.", "native-ingress-worker");
                }
                previousOutcome = IngressReconciliationOutcome.Unverified;
                delay = TimeSpan.FromSeconds(30);
            }

            await Task.Delay(delay, stoppingToken);
        }
    }
}
