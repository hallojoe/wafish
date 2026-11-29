using System.Text.Json.Serialization;
namespace Wafish.Models;

/// <summary>
/// Lists the supported values for configuration update status.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConfigurationUpdateStatus>))]
public enum ConfigurationUpdateStatus { Applied, ValidationRejected, VersionConflict, StorageFailed, ActivationFailed }

/// <summary>
/// Reports the outcome of the route operation operation.
/// </summary>
/// <param name="Success">The success included in this route operation result.</param>
/// <param name="Message">The diagnostic or user-facing text to report.</param>
public readonly record struct RouteOperationResult(bool Success, string Message)
{
    public ConfigurationUpdateStatus Status { get; init; } = Success
        ? ConfigurationUpdateStatus.Applied : ConfigurationUpdateStatus.ValidationRejected;
    public long? PersistedVersion { get; init; }
    public long? ActiveVersion { get; init; }
}

/// <summary>
/// Signals a configuration update failure to the caller.
/// </summary>
/// <param name="result">The result included in this configuration update exception.</param>
public sealed class ConfigurationUpdateException(RouteOperationResult result) : Exception(result.Message)
{
    public RouteOperationResult Result { get; } = result;
}
