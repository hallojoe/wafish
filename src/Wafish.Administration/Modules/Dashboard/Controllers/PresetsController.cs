using Wafish.Storage;
using Wafish.Storage.Entities;
using Microsoft.AspNetCore.Mvc;

namespace Wafish.Dashboard.Modules.Dashboard.Controllers;

/// <summary>
/// Strategy preset API: save, list, apply, and delete reusable plugin configuration presets.
/// </summary>
[Route("api/presets")]
[ApiController]
public class PresetsController : ControllerBase
{
    private readonly IPluginConfigurationRepository _repository;

    /// <summary>
    /// Creates an instance of <see cref="PresetsController"/> with the supplied inputs.
    /// </summary>
    /// <param name="repository">The repository used for presets.</param>
    public PresetsController(IPluginConfigurationRepository repository)
    {
        _repository = repository;
    }

    /// <summary>
    /// Get all presets, optionally filtered by pluginId.
    /// </summary>
    /// <param name="pluginId">The unique ID of the gateway plugin.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [HttpGet]
    public async Task<IActionResult> GetPresets([FromQuery] string? pluginId, CancellationToken ct)
    {
        var presets = string.IsNullOrWhiteSpace(pluginId)
            ? await _repository.GetPresetsAsync(ct)
            : await _repository.GetPresetsByPluginAsync(pluginId, ct);

        return Ok(new
        {
            code = 200,
            data = presets.Select(p => new
            {
                id = p.Id,
                name = p.Name,
                description = p.Description,
                pluginId = p.PluginId,
                configJson = p.ConfigJson,
                schemaVersion = p.SchemaVersion,
                createdAt = p.CreatedAt,
                updatedAt = p.UpdatedAt
            })
        });
    }

    /// <summary>
    /// Get a single preset by id.
    /// </summary>
    /// <param name="id">The ID used for presets.</param>
    /// <param name="ct">A token that cancels the read.</param>
    [HttpGet("{id}")]
    public async Task<IActionResult> GetPreset(string id, CancellationToken ct)
    {
        var preset = await _repository.GetPresetAsync(id, ct);
        if (preset == null)
        {
            return NotFound(new { code = 404, message = "Preset not found" });
        }

        return Ok(new
        {
            code = 200,
            data = new
            {
                id = preset.Id,
                name = preset.Name,
                description = preset.Description,
                pluginId = preset.PluginId,
                configJson = preset.ConfigJson,
                schemaVersion = preset.SchemaVersion,
                createdAt = preset.CreatedAt,
                updatedAt = preset.UpdatedAt
            }
        });
    }

    /// <summary>
    /// Save a new preset or update an existing one.
    /// </summary>
    /// <param name="request">The request to persist.</param>
    /// <param name="ct">A token that cancels the write.</param>
    [HttpPost]
    public async Task<IActionResult> SavePreset([FromBody] SavePresetRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request?.Name))
        {
            return BadRequest(new { code = 400, message = "Name is required" });
        }

        if (string.IsNullOrWhiteSpace(request?.PluginId))
        {
            return BadRequest(new { code = 400, message = "PluginId is required" });
        }

        var preset = new PluginConfigPresetEntity
        {
            Id = string.IsNullOrWhiteSpace(request.Id) ? Guid.NewGuid().ToString("N") : request.Id!,
            Name = request.Name!,
            Description = request.Description,
            PluginId = request.PluginId!,
            ConfigJson = request.ConfigJson ?? "{}",
            SchemaVersion = request.SchemaVersion > 0 ? request.SchemaVersion : 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        await _repository.UpsertPresetAsync(preset, ct);
        return Ok(new { code = 200, data = new { id = preset.Id }, message = "Preset saved" });
    }

    /// <summary>
    /// Delete a preset by id.
    /// </summary>
    /// <param name="id">The ID used for presets.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    [HttpDelete("{id}")]
    public async Task<IActionResult> DeletePreset(string id, CancellationToken ct)
    {
        var deleted = await _repository.DeletePresetAsync(id, ct);
        if (!deleted)
        {
            return NotFound(new { code = 404, message = "Preset not found" });
        }

        return Ok(new { code = 200, message = "Preset deleted" });
    }

    /// <summary>
    /// Apply a preset to an existing binding.
    /// </summary>
    /// <param name="id">The ID used for presets.</param>
    /// <param name="request">The request used for presets.</param>
    /// <param name="ct">A token that cancels the operation.</param>
    [HttpPost("{id}/apply")]
    public async Task<IActionResult> ApplyPreset(string id, [FromBody] ApplyPresetRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request?.BindingId))
        {
            return BadRequest(new { code = 400, message = "BindingId is required" });
        }

        var preset = await _repository.GetPresetAsync(id, ct);
        if (preset == null)
        {
            return NotFound(new { code = 404, message = "Preset not found" });
        }

        var binding = await _repository.GetBindingAsync(request.BindingId!, ct);
        if (binding == null)
        {
            return NotFound(new { code = 404, message = "Binding not found" });
        }

        if (!string.Equals(binding.PluginId, preset.PluginId, StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new { code = 409, message = $"Preset is for plugin '{preset.PluginId}' but binding uses '{binding.PluginId}'" });
        }

        binding.ConfigJson = preset.ConfigJson;
        binding.SchemaVersion = preset.SchemaVersion;
        binding.ConfigVersion += 1;
        binding.UpdatedAt = DateTime.UtcNow;
        await _repository.UpsertBindingAsync(binding, ct);

        return Ok(new { code = 200, message = "Preset applied", data = new { bindingId = binding.Id, configVersion = binding.ConfigVersion } });
    }
}

/// <summary>
/// Carries the input for the save preset request.
/// </summary>
public class SavePresetRequest
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? PluginId { get; set; }
    public string? ConfigJson { get; set; }
    [System.Text.Json.Serialization.JsonRequired]
    public int SchemaVersion { get; set; }
}

/// <summary>
/// Carries the input for the apply preset request.
/// </summary>
public class ApplyPresetRequest
{
    public string? BindingId { get; set; }
}
