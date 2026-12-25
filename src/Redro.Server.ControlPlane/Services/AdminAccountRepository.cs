using Microsoft.Data.Sqlite;

namespace Redro.Server.ControlPlane.Services;

public sealed class AdminAccountRepository(string databasePath)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Shared
    }.ToString();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS AdminAccounts (
                UserId TEXT NOT NULL PRIMARY KEY,
                Username TEXT NOT NULL,
                NormalizedUsername TEXT NOT NULL UNIQUE,
                PasswordHash TEXT NOT NULL,
                Role TEXT NOT NULL CHECK (Role IN ('Owner', 'Admin', 'Operator', 'Viewer')),
                IsEnabled INTEGER NOT NULL,
                CreatedAtUtc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS AdminAuditLog (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ActorUserId TEXT NULL,
                EventType TEXT NOT NULL,
                Target TEXT NULL,
                RemoteIp TEXT NULL,
                CreatedAtUtc TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS IX_AdminAuditLog_CreatedAtUtc
                ON AdminAuditLog (CreatedAtUtc DESC);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> CreateInitialOwnerAsync(
        string username,
        string passwordHash,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var count = connection.CreateCommand())
        {
            count.Transaction = (SqliteTransaction)transaction;
            count.CommandText = "SELECT COUNT(*) FROM AdminAccounts;";
            var existing = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken));
            if (existing != 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = (SqliteTransaction)transaction;
        insert.CommandText = """
            INSERT INTO AdminAccounts
                (UserId, Username, NormalizedUsername, PasswordHash, Role, IsEnabled, CreatedAtUtc)
            VALUES
                ($userId, $username, $normalizedUsername, $passwordHash, 'Owner', 1, $createdAtUtc);
            """;
        insert.Parameters.AddWithValue("$userId", Guid.NewGuid().ToString("N"));
        insert.Parameters.AddWithValue("$username", username);
        insert.Parameters.AddWithValue("$normalizedUsername", Normalize(username));
        insert.Parameters.AddWithValue("$passwordHash", passwordHash);
        insert.Parameters.AddWithValue("$createdAtUtc", createdAtUtc.ToUniversalTime().ToString("O"));
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<AdminAccount?> FindByUsernameAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT UserId, Username, NormalizedUsername, PasswordHash, Role, IsEnabled, CreatedAtUtc
            FROM AdminAccounts
            WHERE NormalizedUsername = $username
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$username", Normalize(username));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadAccount(reader) : null;
    }

    public async Task<AdminAccount?> FindByIdAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT UserId, Username, NormalizedUsername, PasswordHash, Role, IsEnabled, CreatedAtUtc
            FROM AdminAccounts
            WHERE UserId = $userId
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadAccount(reader) : null;
    }

    public async Task<bool> CreateAsync(
        string userId,
        string username,
        string passwordHash,
        string role,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AdminAccounts
                (UserId, Username, NormalizedUsername, PasswordHash, Role, IsEnabled, CreatedAtUtc)
            VALUES
                ($userId, $username, $normalizedUsername, $passwordHash, $role, 1, $createdAtUtc)
            ON CONFLICT(NormalizedUsername) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$username", username);
        command.Parameters.AddWithValue("$normalizedUsername", Normalize(username));
        command.Parameters.AddWithValue("$passwordHash", passwordHash);
        command.Parameters.AddWithValue("$role", role);
        command.Parameters.AddWithValue("$createdAtUtc", createdAtUtc.ToUniversalTime().ToString("O"));
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> UpdatePasswordHashAsync(
        string userId,
        string passwordHash,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE AdminAccounts SET PasswordHash = $passwordHash
            WHERE UserId = $userId AND IsEnabled = 1;
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$passwordHash", passwordHash);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> SetEnabledAsync(
        string userId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE AdminAccounts SET IsEnabled = $enabled
            WHERE UserId = $userId AND Role <> 'Owner';
            """;
        command.Parameters.AddWithValue("$userId", userId);
        command.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<IReadOnlyList<AdminAccount>> ListAsync(CancellationToken cancellationToken = default)
    {
        var accounts = new List<AdminAccount>();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT UserId, Username, NormalizedUsername, PasswordHash, Role, IsEnabled, CreatedAtUtc
            FROM AdminAccounts
            ORDER BY CreatedAtUtc ASC;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            accounts.Add(ReadAccount(reader));
        }

        return accounts;
    }

    public async Task WriteAuditAsync(
        string? actorUserId,
        string eventType,
        string? target,
        string? remoteIp,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AdminAuditLog (ActorUserId, EventType, Target, RemoteIp, CreatedAtUtc)
            VALUES ($actorUserId, $eventType, $target, $remoteIp, $createdAtUtc);
            """;
        command.Parameters.AddWithValue("$actorUserId", (object?)actorUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("$eventType", eventType);
        command.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
        command.Parameters.AddWithValue("$remoteIp", (object?)remoteIp ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdAtUtc", createdAtUtc.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AdminAuditEntry>> GetRecentAuditAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var entries = new List<AdminAuditEntry>();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, ActorUserId, EventType, Target, RemoteIp, CreatedAtUtc
            FROM AdminAuditLog
            ORDER BY Id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(new AdminAuditEntry(
                reader.GetInt64(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5))));
        }

        return entries;
    }

    private static AdminAccount ReadAccount(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetInt32(5) == 1,
        DateTimeOffset.Parse(reader.GetString(6)));

    private static string Normalize(string username) => username.Trim().ToUpperInvariant();
}
