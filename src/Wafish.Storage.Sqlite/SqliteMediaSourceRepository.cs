using Wafish.Storage;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Commits a media source revision and its audit event in one SQLite transaction.
/// </summary>
internal sealed class SqliteMediaSourceRepository(SqliteConnectionFactory factory) : IMediaSourceRepository
{
    /// <inheritdoc/>
    public async Task<MediaSourceDocument> ReadAsync(string scope, CancellationToken token)
    {
        await using var connection = await factory.CreateConnectionAsync(token);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT revision,document FROM media_sources WHERE scope=@scope";
        command.Parameters.AddWithValue("@scope", scope);
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? new(reader.GetInt64(0), reader.GetString(1)) : new(0, "{}");
    }

    /// <inheritdoc/>
    public async Task<bool> WriteAsync(string scope, long expectedRevision, string json, string actor, string operation, CancellationToken token)
    {
        await using var connection = await factory.CreateConnectionAsync(token);
        await connection.OpenAsync(token);
        using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = expectedRevision == 0
            ? "INSERT OR IGNORE INTO media_sources VALUES(@scope,@next,@json)"
            : "UPDATE media_sources SET revision=@next,document=@json WHERE scope=@scope AND revision=@previous";
        command.Parameters.AddWithValue("@scope", scope);
        command.Parameters.AddWithValue("@previous", expectedRevision);
        command.Parameters.AddWithValue("@next", checked(expectedRevision + 1));
        command.Parameters.AddWithValue("@json", json);
        if (await command.ExecuteNonQueryAsync(token) != 1)
        {
            return false;
        }
        command.CommandText = """
            INSERT INTO media_source_audit(scope,revision,actor,operation) VALUES(@scope,@next,@actor,@operation);
            DELETE FROM media_source_audit WHERE id <= (SELECT MAX(id)-2000 FROM media_source_audit);
            """;
        command.Parameters.AddWithValue("@actor", actor);
        command.Parameters.AddWithValue("@operation", operation);
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }
}
