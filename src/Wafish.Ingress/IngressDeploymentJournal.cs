using System.Text.Json;

namespace Wafish.Ingress;

/// <summary>Persists deployment evidence without storing native configuration or credentials.</summary>
public sealed record IngressDeploymentRecord(
    string Provider,
    string Scope,
    string Fingerprint,
    IngressDeploymentStatus Status);

/// <summary>Stores the last attempted deployment for a single dedicated provider.</summary>
public interface IIngressDeploymentJournal
{
    IngressDeploymentRecord? Load();
    void Save(IngressDeploymentRecord record);
}

/// <summary>Atomic file journal. The caller must enforce exclusive ownership of its private state directory.</summary>
public sealed class FileIngressDeploymentJournal : IIngressDeploymentJournal
{
    private readonly string _path;

    public FileIngressDeploymentJournal(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public IngressDeploymentRecord? Load()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            return JsonSerializer.Deserialize<IngressDeploymentRecord>(stream)
                ?? throw new InvalidDataException("Ingress journal is empty.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public void Save(IngressDeploymentRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var directory = Path.GetDirectoryName(_path)!;
        var temporary = Path.Combine(directory, $".ingress-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, record);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
