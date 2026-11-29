using System.Globalization;
using Wafish.Storage;
namespace Wafish.Storage.Sqlite;

/// <summary>
/// Reads and writes persisted visitor account data.
/// </summary>
/// <param name="connections">The connections included in this SQLite visitor account.</param>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
public sealed class SqliteVisitorAccountRepository(SqliteConnectionFactory connections, TimeProvider clock) : IVisitorAccountRepository
{
    /// <inheritdoc/>
    public async Task<VisitorAccount> ResolveAsync(VisitorIdentity identity, CancellationToken cancellationToken = default)
    {
        VisitorIdentityRules.Validate(identity);
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@site", identity.Site);
        command.Parameters.AddWithValue("@provider", identity.Provider);
        command.Parameters.AddWithValue("@issuer", identity.Issuer);
        command.Parameters.AddWithValue("@subject", identity.Subject);
        command.CommandText = "SELECT a.id,a.revision FROM visitor_accounts a JOIN visitor_identities i ON i.account=a.id AND i.site=a.site WHERE i.site=@site AND i.provider=@provider AND i.issuer=@issuer AND i.subject=@subject";
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            if (await reader.ReadAsync(cancellationToken))
            {
                return new(reader.GetString(0), identity.Site, reader.GetInt64(1));
            }

        var id = Guid.NewGuid().ToString("N");
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@created", clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        command.CommandText = "INSERT INTO visitor_accounts VALUES(@id,@site,1,@created); INSERT INTO visitor_identities VALUES(@site,@provider,@issuer,@subject,@id)";
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(id, identity.Site, 1);
    }
}
