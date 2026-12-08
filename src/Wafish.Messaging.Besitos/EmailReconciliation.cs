using Besitos.Email;
using Npgsql;

namespace Wafish.Messaging.Besitos;

/// <summary>
/// Serializes SMTP operations and operator decisions for one delivery across worker processes.
/// </summary>
/// <param name="connectionString">The PostgreSQL queue and journal connection string.</param>
internal sealed class DeliveryLock(string connectionString)
{
    /// <summary>
    /// Holds a transaction-scoped lock until the returned connection is disposed.
    /// </summary>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    internal async Task<NpgsqlConnection> AcquireAsync(Guid id, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct);
            // Closing the connection rolls back this lock-only transaction and releases the advisory lock.
            await connection.BeginTransactionAsync(ct);
            using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", connection);
            command.Parameters.Add(new NpgsqlParameter { Value = BitConverter.ToInt64(id.ToByteArray()) });
            await command.ExecuteNonQueryAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

/// <summary>
/// Applies a recorded operator decision before permitting a new queue submission.
/// </summary>
/// <param name="store">The website messaging store.</param>
/// <param name="deliveries">The Wafish delivery ledger.</param>
/// <param name="journal">The protected recipient journal.</param>
/// <param name="locks">The shared delivery lock provider.</param>
internal sealed class EmailReconciliation(MessagingStore store, MessagingDeliveryStore deliveries,
    RelationalEmailDeliveryJournal journal, DeliveryLock locks) : IMessagingReconciliation
{
    /// <inheritdoc/>
    public async Task<string?> AttemptAsync(string website, Guid id, CancellationToken ct)
    {
        var key = await KeyAsync(website, id, ct);
        return (await journal.ReadAsync(key, ct)).SingleOrDefault()?.AttemptId;
    }

    /// <inheritdoc/>
    public async Task ResolveAsync(string website, Guid id, string attempt, bool accepted, string evidence, string actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(evidence) || evidence.Length > 500 || string.IsNullOrWhiteSpace(actor) || attempt.Length != 32)
        {
            throw new ArgumentException("Supply an attempt ID, operator and evidence.");
        }
        await using var lease = await locks.AcquireAsync(id, ct);
        var key = await KeyAsync(website, id, ct);
        var record = (await journal.ReadAsync(key, ct)).SingleOrDefault();
        if (record == null || record.AttemptId != attempt)
        {
            throw new MessagingConflictException();
        }
        var expected = accepted ? EmailDeliveryState.Accepted : EmailDeliveryState.Ready;
        await deliveries.RecordDecisionAsync(id, attempt, accepted, actor, evidence, ct);
        if (record.State != expected && !await journal.ResolveAsync(key, ProtectedMailKitBatchSender.RecipientKey(key, id.ToString("N")),
            attempt, accepted ? EmailResolution.ConfirmedAccepted : EmailResolution.ConfirmedNotAccepted, ct))
        {
            throw new MessagingConflictException();
        }
        await deliveries.FinishDecisionAsync(id, attempt, accepted, ct);
    }

    /// <summary>
    /// Checks website ownership before deriving the protected journal key.
    /// </summary>
    /// <param name="website">The configured website key.</param>
    /// <param name="id">The durable operation identifier.</param>
    /// <param name="ct">The operation cancellation token.</param>
    private async Task<global::Besitos.OperationKey> KeyAsync(string website, Guid id, CancellationToken ct)
    {
        if (!store.Websites.TryGetValue(website, out var site) || (await deliveries.ReadAsync(id, ct))?.Site != site.Origin)
        {
            throw new KeyNotFoundException();
        }
        return ProtectedMailKitBatchSender.BatchKey(new(site.Origin), id);
    }
}
