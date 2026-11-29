using Wafish.Storage.Entities;

namespace Wafish.Storage;

/// <summary>
/// Stores plugin schemas and route/cluster configuration bindings.
/// </summary>
public interface IPluginConfigurationRepository
{
    /// <summary>
    /// Rejects attempts to get bindings snapshot because this type does not support that operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<PluginBindingsSnapshot> GetBindingsSnapshotAsync(CancellationToken ct = default)
        => throw new NotSupportedException("This provider does not support atomic binding snapshots.");

    /// <summary>
    /// Rejects attempts to commit bindings because this type does not support that operation.
    /// </summary>
    /// <param name="expectedRevision">The revision the caller expects before applying the update.</param>
    /// <param name="upserts">The upserts used for plugin configuration.</param>
    /// <param name="deletes">The deletes used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<long> CommitBindingsAsync(long expectedRevision, IReadOnlyList<PluginBindingEntity> upserts,
        IReadOnlyList<string> deletes, CancellationToken ct = default)
        => throw new NotSupportedException("This provider does not support atomic binding batches.");

    /// <summary>
    /// Returns bindings for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginBindingEntity>> GetBindingsAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns bindings for the current operation.
    /// </summary>
    /// <param name="scope">The scope used for plugin configuration.</param>
    /// <param name="scopeId">The scope ID used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginBindingEntity>> GetBindingsAsync(PluginBindingScope scope, string scopeId, CancellationToken ct = default);

    /// <summary>
    /// Returns binding for the current operation.
    /// </summary>
    /// <param name="id">The ID used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<PluginBindingEntity?> GetBindingAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Inserts or updates binding using the supplied values.
    /// </summary>
    /// <param name="binding">The stored plugin configuration and its target.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task UpsertBindingAsync(PluginBindingEntity binding, CancellationToken ct = default);

    /// <summary>
    /// Removes binding from the current data.
    /// </summary>
    /// <param name="id">The ID used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<bool> DeleteBindingAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Returns schemas for the current operation.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginSchemaEntity>> GetSchemasAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns schema for the current operation.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="schemaVersion">The schema version used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<PluginSchemaEntity?> GetSchemaAsync(string pluginId, int schemaVersion, CancellationToken ct = default);

    /// <summary>
    /// Inserts or updates schema using the supplied values.
    /// </summary>
    /// <param name="schema">The schema to persist.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task UpsertSchemaAsync(PluginSchemaEntity schema, CancellationToken ct = default);

    // --- Strategy Presets ---

    /// <summary>
    /// Get all saved configuration presets.
    /// </summary>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginConfigPresetEntity>> GetPresetsAsync(CancellationToken ct = default);

    /// <summary>
    /// Get presets for a specific plugin.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<IReadOnlyList<PluginConfigPresetEntity>> GetPresetsByPluginAsync(string pluginId, CancellationToken ct = default);

    /// <summary>
    /// Get a single preset by id.
    /// </summary>
    /// <param name="id">The ID used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the read.</param>
    Task<PluginConfigPresetEntity?> GetPresetAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Create or update a preset.
    /// </summary>
    /// <param name="preset">The preset to persist.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task UpsertPresetAsync(PluginConfigPresetEntity preset, CancellationToken ct = default);

    /// <summary>
    /// Delete a preset by id.
    /// </summary>
    /// <param name="id">The ID used for plugin configuration.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    Task<bool> DeletePresetAsync(string id, CancellationToken ct = default);
}

/// <summary>
/// A consistent binding set and its monotonic storage revision.
/// </summary>
/// <param name="Revision">The revision included in this plugin bindings snapshot.</param>
/// <param name="Bindings">The bindings included in this plugin bindings snapshot.</param>
public sealed record PluginBindingsSnapshot(long Revision, IReadOnlyList<PluginBindingEntity> Bindings);

/// <summary>
/// Signals a binding revision conflict failure to the caller.
/// </summary>
/// <param name="expected">The expected included in this binding revision conflict exception.</param>
/// <param name="actual">The actual included in this binding revision conflict exception.</param>
public sealed class BindingRevisionConflictException(long expected, long actual)
    : InvalidOperationException($"Binding revision conflict: expected {expected}, actual {actual}.")
{
    public long ExpectedRevision { get; } = expected;
    public long ActualRevision { get; } = actual;
}
