using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wafish.Storage;
namespace Wafish.Storage.Sqlite;

/// <summary>
/// Reads and writes persisted visitor account link data.
/// </summary>
/// <param name="connections">The connections included in this SQLite visitor account link.</param>
public sealed class SqliteVisitorAccountLinkRepository(SqliteConnectionFactory connections) : IVisitorAccountLinkRepository
{
    /// <summary>
    /// Handles account SQLite visitor account link.
    /// </summary>
    /// <param name="site">The site used for SQLite visitor account link.</param>
    /// <param name="account">The account used for SQLite visitor account link.</param>
    private static void Account(string site, string account)
    {
        if (!VisitorIdentityRules.Origin(site) || !VisitorIdentityRules.AccountId(account))
        {
            throw new ArgumentException("Invalid website account.");
        }
    }

    /// <inheritdoc/>
    public async Task<VisitorAccountSnapshot?> ReadAsync(string site, string account, CancellationToken cancellationToken = default)
    {
        Account(site, account);
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: true);
        return await ReadAsync(connection, transaction, site, account, cancellationToken);
    }

    /// <summary>
    /// Reads SQLite visitor account link for the current operation.
    /// </summary>
    /// <param name="connection">The open database connection used for this operation.</param>
    /// <param name="transaction">The transaction that owns the database changes.</param>
    /// <param name="site">The site used for SQLite visitor account link.</param>
    /// <param name="account">The account used for SQLite visitor account link.</param>
    /// <param name="token">A token that cancels the read.</param>
    private static async Task<VisitorAccountSnapshot?> ReadAsync(SqliteConnection connection, SqliteTransaction transaction, string site, string account, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@site", site);
        command.Parameters.AddWithValue("@account", account);
        command.CommandText = "SELECT revision FROM visitor_accounts WHERE site=@site AND id=@account";
        var revision = await command.ExecuteScalarAsync(token);
        if (revision == null)
        {
            return null;
        }

        command.CommandText = "SELECT provider,issuer,subject FROM visitor_identities WHERE site=@site AND account=@account ORDER BY provider,issuer,subject LIMIT 17";
        var identities = new List<VisitorIdentity>();
        await using var reader = await command.ExecuteReaderAsync(token);

        while (await reader.ReadAsync(token))
            identities.Add(new(site, reader.GetString(0), reader.GetString(1), reader.GetString(2)));

        return new(new(account, site, Convert.ToInt64(revision)), identities.ToArray());
    }

    /// <inheritdoc/>
    public async Task<VisitorAccountMutationResult> ApplyAsync(VisitorAccountMutation mutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        Account(mutation.Site, mutation.Account);
        VisitorIdentityRules.Validate(mutation.Identity);
        if (!VisitorIdentityRules.AccountId(mutation.OperationId) || mutation.ExpectedRevision < 1 || mutation.ExpectedRevision >= 9007199254740991 ||
            mutation.Identity.Site != mutation.Site || !Enum.IsDefined(mutation.Kind))
        {
            throw new ArgumentException("Invalid account mutation.");
        }

        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(mutation)));
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@operation", mutation.OperationId);
        command.CommandText = "SELECT fingerprint,result FROM visitor_account_operations WHERE operation=@operation";
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            if (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetString(0) != fingerprint)
                {
                    throw new ArgumentException("Account operation identifier cannot be reused.");
                }

                return JsonSerializer.Deserialize<VisitorAccountMutationResult>(reader.GetString(1))!;
            }
        var current = await ReadAsync(connection, transaction, mutation.Site, mutation.Account, cancellationToken);
        var outcome = current == null ? VisitorAccountMutationOutcome.NotFound : current.Account.Revision != mutation.ExpectedRevision ? VisitorAccountMutationOutcome.Conflict : VisitorAccountMutationOutcome.Applied;
        command.Parameters.AddWithValue("@site", mutation.Site);
        command.Parameters.AddWithValue("@account", mutation.Account);
        command.Parameters.AddWithValue("@provider", mutation.Identity.Provider);
        command.Parameters.AddWithValue("@issuer", mutation.Identity.Issuer);
        command.Parameters.AddWithValue("@subject", mutation.Identity.Subject);
        if (outcome == VisitorAccountMutationOutcome.Applied)
        {
            command.CommandText = "SELECT account FROM visitor_identities WHERE site=@site AND provider=@provider AND issuer=@issuer AND subject=@subject";
            var owner = await command.ExecuteScalarAsync(cancellationToken) as string;
            if (mutation.Kind == VisitorAccountMutationKind.Link)
            {
                outcome = owner == mutation.Account ? VisitorAccountMutationOutcome.AlreadyLinked : owner != null ? VisitorAccountMutationOutcome.Conflict :
                    current!.Identities.Length >= 16 ? VisitorAccountMutationOutcome.Capacity : outcome;
            }
            else
            {
                outcome = owner != mutation.Account ? VisitorAccountMutationOutcome.NotFound : current!.Identities.Length <= 1 ? VisitorAccountMutationOutcome.LastIdentity : outcome;
            }

            if (outcome == VisitorAccountMutationOutcome.Applied)
            {
                command.CommandText = mutation.Kind == VisitorAccountMutationKind.Link
                    ? "INSERT INTO visitor_identities VALUES(@site,@provider,@issuer,@subject,@account)"
                    : "DELETE FROM visitor_identities WHERE site=@site AND provider=@provider AND issuer=@issuer AND subject=@subject AND account=@account";
                await command.ExecuteNonQueryAsync(cancellationToken);
                command.CommandText = "UPDATE visitor_accounts SET revision=revision+1 WHERE site=@site AND id=@account";
                await command.ExecuteNonQueryAsync(cancellationToken);
                current = await ReadAsync(connection, transaction, mutation.Site, mutation.Account, cancellationToken);
            }
        }

        var result = new VisitorAccountMutationResult(outcome, current);
        command.Parameters.AddWithValue("@fingerprint", fingerprint);
        command.Parameters.AddWithValue("@result", JsonSerializer.Serialize(result));
        command.CommandText = "INSERT INTO visitor_account_operations VALUES(@operation,@site,@account,@fingerprint,@result); DELETE FROM visitor_account_operations WHERE rowid IN (SELECT rowid FROM visitor_account_operations WHERE site=@site AND account=@account ORDER BY rowid DESC LIMIT -1 OFFSET 32)";
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
