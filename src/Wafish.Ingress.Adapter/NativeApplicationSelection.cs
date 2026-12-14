using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wafish.Ingress.Adapter;

/// <summary>Operator-managed selection of host-approved native applications. Disabled applications retain their reservations.</summary>
public sealed record NativeApplicationSelectionState(long Revision, IReadOnlyList<string> EnabledIds);

public sealed record NativeApplicationCatalogView(long Revision, IReadOnlyList<IngressRoute> Applications, IReadOnlyList<string> EnabledIds);

public sealed class NativeApplicationSelectionConflictException() : InvalidOperationException("The native application selection has changed.");

/// <summary>Persists only application identifiers; destinations and ownership remain trusted host configuration.</summary>
/// <remarks>Use one instance and one writer in a private local state directory. Writes are serialized by the synchronizer.</remarks>
public sealed class NativeApplicationSelection
{
    private sealed record StoredSelection(string Scope, string CatalogFingerprint, long Revision, string[] EnabledIds);
    private readonly string _path;
    private readonly string _scope;
    private readonly string _fingerprint;
    private readonly HashSet<string> _allowed;
    private NativeApplicationSelectionState _state;

    public NativeApplicationSelection(string path, string scope, NativeIngressOwnership ownership)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(ownership);
        _path = Path.GetFullPath(path);
        _scope = scope;
        _allowed = ownership.Applications.Select(route => route.Id).ToHashSet(StringComparer.Ordinal);
        // Bind selection to the reserved identities and hosts, not ephemeral development destination ports.
        _fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            ownership.Applications.OrderBy(route => route.Id, StringComparer.Ordinal).Select(route => new { route.Id, route.Host })))));
        _state = new(0, Array.AsReadOnly(Array.Empty<string>()));
        try
        {
            using var stream = File.OpenRead(_path);
            var saved = JsonSerializer.Deserialize<StoredSelection>(stream);
            if (saved is null || saved.Scope != scope || saved.CatalogFingerprint != _fingerprint ||
                saved.Revision <= 0 || saved.EnabledIds is null)
            {
                throw new InvalidDataException("Native application selection is invalid or belongs to a different catalog.");
            }
            _state = new(saved.Revision, Array.AsReadOnly(ValidateIds(saved.EnabledIds)));
        }
        catch (FileNotFoundException)
        {
            // New catalogs are disabled until explicitly selected by the operator.
        }
    }

    public NativeApplicationSelectionState Current => Volatile.Read(ref _state);

    internal NativeApplicationSelectionState Save(long expectedRevision, IReadOnlyCollection<string> enabledIds)
    {
        var current = Current;
        if (expectedRevision != current.Revision)
        {
            throw new NativeApplicationSelectionConflictException();
        }
        var ids = ValidateIds(enabledIds);
        if (current.EnabledIds.SequenceEqual(ids, StringComparer.Ordinal))
        {
            return current;
        }

        var revision = checked(current.Revision + 1);
        var temporary = Path.Combine(Path.GetDirectoryName(_path)!, $".native-selection-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, new StoredSelection(_scope, _fingerprint, revision, ids));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }

        var next = new NativeApplicationSelectionState(revision, Array.AsReadOnly(ids));
        Volatile.Write(ref _state, next);
        return next;
    }

    private string[] ValidateIds(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Any(id => !_allowed.Contains(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
        {
            throw new ArgumentException("Only distinct host-approved application identifiers may be selected.");
        }
        return ids.Order(StringComparer.Ordinal).ToArray();
    }
}
