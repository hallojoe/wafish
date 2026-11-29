using Microsoft.AspNetCore.Mvc;
namespace Wafish.Models;

/// <summary>
/// Converts configuration mutation outcomes into HTTP responses.
/// </summary>
public static class ConfigurationUpdateHttp
{
    /// <summary>
    /// Handles status code.
    /// </summary>
    /// <param name="status">The status used for configuration update HTTP.</param>
    public static int StatusCode(ConfigurationUpdateStatus status) => status switch
    {
        ConfigurationUpdateStatus.Applied => 200,
        ConfigurationUpdateStatus.ValidationRejected => 400,
        ConfigurationUpdateStatus.VersionConflict => 409,
        ConfigurationUpdateStatus.StorageFailed => 503,
        _ => 500
    };

    /// <summary>
    /// Converts the supplied data to HTTP result.
    /// </summary>
    /// <param name="result">The result extended by this method.</param>
    /// <param name="data">The optional data for this operation.</param>
    public static ObjectResult ToHttpResult(this RouteOperationResult result, object? data = null)
    {
        var code = StatusCode(result.Status);
        return new ObjectResult(new ConfigurationMutationResponse
        {
            Status = code,
            Outcome = result.Status.ToString(),
            Success = result.Success,
            Message = result.Message,
            PersistedVersion = result.PersistedVersion,
            ActiveVersion = result.ActiveVersion,
            Data = new() { ["data"] = System.Text.Json.JsonSerializer.SerializeToElement(data) }
        })
        { StatusCode = code, ContentTypes = { result.Success ? "application/json" : "application/problem+json" } };
    }
}
