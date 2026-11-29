using System.Data.Common;

namespace Wafish.Storage;

/// <summary>
/// Abstraction for database connection factories used by storage-agnostic services
/// that need raw SQL access (e.g. WAF event persistence, custom queries).
/// Implementations provide the concrete connection type (SQLite, PostgreSQL, etc.).
/// </summary>
public interface IDbConnectionFactory
{
    /// <summary>
    /// Creates a new database connection.
    /// </summary>
    DbConnection CreateConnection();

    /// <summary>
    /// Creates a new database connection (async).
    /// </summary>
    /// <param name="ct">A token that cancels the operation.</param>
    ValueTask<DbConnection> CreateConnectionAsync(CancellationToken ct = default);
}
