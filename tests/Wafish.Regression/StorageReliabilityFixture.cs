using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wafish.Storage;
using Wafish.Storage.Sqlite;

/// <summary>
/// Coordinates storage reliability fixture operations for the test host.
/// </summary>
internal sealed class StorageReliabilityFixture : StorageConformanceChecks.IFixture
{
    public string Path { get; }
    public ServiceProvider Provider { get; }
    public IServiceProvider Services => Provider;
    private readonly bool _ownsPath;

    /// <summary>
    /// Creates an instance of <see cref="StorageReliabilityFixture"/> with the supplied inputs.
    /// </summary>
    /// <param name="path">The optional path for this operation.</param>
    /// <param name="password">The optional password for this operation.</param>
    public StorageReliabilityFixture(string? path = null, string? password = null)
    {
        _ownsPath = path == null;
        Path = path ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wafish-storage-" + Guid.NewGuid().ToString("N") + ".db");
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddWafishStorage();
        services.Configure<StorageOptions>(options => options.Sqlite.ConnectionString = new SqliteConnectionStringBuilder
        { DataSource = Path, Password = password ?? "", Pooling = false }.ToString());
        Provider = services.BuildServiceProvider();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        if (_ownsPath)
        {
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                File.Delete(Path + suffix);
            }
        }
    }
}
