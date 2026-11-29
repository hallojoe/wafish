using Wafish.Infrastructure.State;
using Wafish.Models;
using Wafish.Services;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Plugins.CircuitBreaker.Controllers;

/// <summary>
/// Exposes destination circuit state and permits operators to change circuit behavior.
/// </summary>
/// <param name="stateStore">The store that maintains i circuit state data.</param>
/// <param name="planProvider">The provider of the policy plan pinned to the current request.</param>
[ApiController]
[Route("api/circuit-breaker")]
public sealed class CircuitBreakerController(
    ICircuitStateStore stateStore,
    GatewayPluginExecutionPlanProvider planProvider) : ControllerBase
{
    /// <summary>
    /// Returns states for the current operation.
    /// </summary>
    [HttpGet("status")]
    public IActionResult GetStates()
    {
        var states = stateStore.GetAllStateInfos();
        return Ok(states);
    }

    /// <summary>
    /// Resets all so the next operation starts with fresh state.
    /// </summary>
    [HttpPost("reset")]
    public IActionResult ResetAll()
    {
        stateStore.ResetAll();
        return Ok(new { message = "All circuits reset to Closed", count = stateStore.Count });
    }

    /// <summary>
    /// Returns config for the current operation.
    /// </summary>
    [HttpGet("config")]
    public IActionResult GetConfig()
    {
        return Ok(planProvider.Current.CircuitBreakerByCluster);
    }
}
