using System.Globalization;
using System.Text;
using System.Text.Json;
using Wafish.Storage;
namespace Wafish.Storage.Sqlite;

/// <summary>
/// Reads and writes persisted visitor provider data.
/// </summary>
/// <param name="connections">The connections included in this SQLite visitor provider.</param>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
public sealed class SqliteVisitorProviderRepository(SqliteConnectionFactory connections, TimeProvider clock) : IVisitorProviderRepository
{
    /// <inheritdoc/>
    public async Task<VisitorProviderDocument> ReadAsync(string scope, CancellationToken cancellationToken = default)
    {
        Scope(scope);
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT revision,document FROM visitor_providers WHERE scope=@scope";
        command.Parameters.AddWithValue("@scope", scope);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? new(reader.GetInt64(0), reader.GetString(1)) : new(0, "{}");
    }

    /// <inheritdoc/>
    public async Task<bool> SaveAsync(string scope, VisitorProviderDocument document, long expectedRevision, string actor, CancellationToken cancellationToken = default)
    {
        Scope(scope);
        if (expectedRevision < 0 || expectedRevision == long.MaxValue || document.Revision != expectedRevision + 1 ||
            actor is not { Length: > 0 and <= 256 } || actor.Any(char.IsControl) || Encoding.UTF8.GetByteCount(document.Json) > 768 * 1024)
        {
            throw new ArgumentException("Invalid visitor provider document.");
        }

        using var json = JsonDocument.Parse(document.Json, new JsonDocumentOptions { MaxDepth = 32 });
        if (json.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Invalid visitor provider document.");
        }

        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@scope", scope);
        command.CommandText = "SELECT revision FROM visitor_providers WHERE scope=@scope";
        var previous = await command.ExecuteScalarAsync(cancellationToken);
        if ((previous is null ? 0 : Convert.ToInt64(previous)) != expectedRevision)
        {
            return false;
        }

        if (previous == null)
        {
            command.CommandText = "SELECT COUNT(*) FROM visitor_providers";
            if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) >= 100)
            {
                throw new ArgumentException("Provider scope capacity reached.");
            }
        }
        command.CommandText = "INSERT INTO visitor_providers VALUES(@scope,@revision,@json) ON CONFLICT(scope) DO UPDATE SET revision=@revision, document=@json";
        command.Parameters.AddWithValue("@revision", document.Revision);
        command.Parameters.AddWithValue("@json", document.Json);
        await command.ExecuteNonQueryAsync(cancellationToken);
        command.CommandText = "INSERT INTO visitor_provider_audit(scope,revision,actor,timestamp) VALUES(@scope,@revision,@actor,@time); DELETE FROM visitor_provider_audit WHERE id <= (SELECT MAX(id)-2000 FROM visitor_provider_audit)";
        command.Parameters.AddWithValue("@actor", actor);
        command.Parameters.AddWithValue("@time", clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Handles scope SQLite visitor provider.
    /// </summary>
    /// <param name="scope">The scope used for SQLite visitor provider.</param>
    private static void Scope(string scope)
    {
        if (scope is not { Length: > 0 and <= 64 } || !scope.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            throw new ArgumentException("Invalid provider scope.");
        }
    }
}
