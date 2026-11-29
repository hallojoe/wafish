using System.Text.Json;
using Wafish.Storage;

namespace Wafish.Plugin.Media;

/// <summary>
/// Keeps editable source definitions separate from the last successful local activation.
/// </summary>
internal sealed record MediaSourceState(MediaSource[] Draft, MediaSource[] Active, long ActiveRevision)
{
    public static MediaSourceState From(MediaSourceDocument document) => document.Revision == 0
        ? new([], [], 0)
        : JsonSerializer.Deserialize<MediaSourceState>(document.Json, MediaCompiler.Json) ?? throw new InvalidDataException("Invalid media source document.");
}
