using System.Globalization;
using System.Text;
using System.Text.Json;
using Wafish.Storage;

namespace Wafish.Storage.Sqlite;

/// <summary>
/// Reads and writes persisted controller data.
/// </summary>
/// <param name="connections">The connections included in this SQLite controller.</param>
/// <param name="clock">The clock used to measure time and schedule delays.</param>
public sealed class SqliteControllerRepository(SqliteConnectionFactory connections, TimeProvider clock) : IControllerRepository
{
    /// <inheritdoc/>
    public async Task<ControllerDocument> ReadAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT revision, document FROM controller_state WHERE id=1";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt64(0), reader.GetString(1));
    }

    /// <inheritdoc/>
    public async Task<bool> WriteAsync(ControllerDocument document, long expectedRevision, string actor, string operation, CancellationToken cancellationToken = default)
    {
        if (expectedRevision < 0 || expectedRevision == long.MaxValue || document.Revision != expectedRevision + 1 ||
            Encoding.UTF8.GetByteCount(document.Json) > 32 * 1024 * 1024 || !Text(actor) || !Text(operation))
        {
            throw new ArgumentException("Invalid controller write.");
        }

        using var json = JsonDocument.Parse(document.Json, new JsonDocumentOptions { MaxDepth = 64 });
        if (json.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Invalid controller document.");
        }

        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE controller_state SET revision=@next, document=@json WHERE id=1 AND revision=@expected";
        command.Parameters.AddWithValue("@next", document.Revision);
        command.Parameters.AddWithValue("@expected", expectedRevision);
        command.Parameters.AddWithValue("@json", document.Json);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            return false;
        }

        command.CommandText = "INSERT INTO controller_audit VALUES(@next,@actor,@operation,@time); DELETE FROM controller_audit WHERE revision <= @next-2000";
        command.Parameters.AddWithValue("@actor", actor);
        command.Parameters.AddWithValue("@operation", operation);
        command.Parameters.AddWithValue("@time", clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ControllerAudit>> AuditAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT revision,actor,operation,timestamp FROM controller_audit ORDER BY revision DESC LIMIT 2000";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ControllerAudit>();

        while (await reader.ReadAsync(cancellationToken))
            result.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                        DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture)));

        return result;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ControllerObservation>> ObservationsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT report FROM controller_observations ORDER BY gateway LIMIT 1000";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ControllerObservation>();

        while (await reader.ReadAsync(cancellationToken))
            result.Add(JsonSerializer.Deserialize<ControllerObservation>(reader.GetString(0))!);

        return result;
    }

    /// <inheritdoc/>
    public async Task<bool> ReportAsync(ControllerObservation report, long expectedConfigurationRevision, long expectedObservation, CancellationToken cancellationToken = default)
    {
        if (!Text(report.Gateway) || !Text(report.Outcome) || expectedObservation < 0 || expectedObservation == long.MaxValue || report.Revision != expectedObservation + 1 ||
            report.Active < 0 || report.Downloaded < report.Active || report.Desired < report.Downloaded)
        {
            throw new ArgumentException("Invalid gateway observation.");
        }

        await using var connection = await connections.CreateConnectionAsync(cancellationToken);
        await connection.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT revision FROM controller_state WHERE id=1";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) != expectedConfigurationRevision)
        {
            return false;
        }

        command.Parameters.AddWithValue("@gateway", report.Gateway);
        command.CommandText = "SELECT revision FROM controller_observations WHERE gateway=@gateway";
        var previous = await command.ExecuteScalarAsync(cancellationToken);
        if ((previous is null ? 0 : Convert.ToInt64(previous)) != expectedObservation)
        {
            return false;
        }

        if (previous is null)
        {
            command.CommandText = "SELECT COUNT(*) FROM controller_observations";
            if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) >= 1000)
            {
                throw new ArgumentException("Gateway report capacity reached.");
            }
        }
        command.CommandText = "INSERT INTO controller_observations VALUES(@gateway,@revision,@report) ON CONFLICT(gateway) DO UPDATE SET revision=@revision, report=@report";
        command.Parameters.AddWithValue("@revision", report.Revision);
        command.Parameters.AddWithValue("@report", JsonSerializer.Serialize(report));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Checks the conditions for text SQLite controller.
    /// </summary>
    /// <param name="value">The value used for SQLite controller.</param>
    private static bool Text(string value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);
}
