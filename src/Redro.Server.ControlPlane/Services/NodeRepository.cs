using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Redro.Server.ControlPlane.Services;

public sealed record NodeDashboardRecord(\n    string NodeId,\n    DateTimeOffset EnrolledAtUtc,\n    DateTimeOffset? LastSeenUtc,\n    string Status,\n    StoredNodeTelemetry? Telemetry);\n\npublic sealed record RegisteredNode(
    string NodeId,
    string PublicKeyPem,
    DateTimeOffset EnrolledAtUtc,
    DateTimeOffset? LastSeenUtc,
    string Status);

public sealed class NodeRepository(string databasePath)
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
            CREATE TABLE IF NOT EXISTS Nodes (
                NodeId TEXT NOT NULL PRIMARY KEY,
                PublicKeyPem TEXT NOT NULL,
                EnrolledAtUtc TEXT NOT NULL,
                LastSeenUtc TEXT NULL,
                Status TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS HeartbeatNonces (
                NodeId TEXT NOT NULL,
                Nonce TEXT NOT NULL,
                ExpiresAtUtc TEXT NOT NULL,
                PRIMARY KEY (NodeId, Nonce)
            );

            CREATE INDEX IF NOT EXISTS IX_HeartbeatNonces_ExpiresAtUtc
                ON HeartbeatNonces (ExpiresAtUtc);

            CREATE TABLE IF NOT EXISTS NodeTelemetry (
                NodeId TEXT NOT NULL PRIMARY KEY,
                ReceivedAtUtc TEXT NOT NULL,
                SnapshotJson TEXT NOT NULL,
                FOREIGN KEY (NodeId) REFERENCES Nodes(NodeId) ON DELETE CASCADE
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> ExistsAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM Nodes WHERE NodeId = $nodeId LIMIT 1;";
        command.Parameters.AddWithValue("$nodeId", nodeId);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task AddAsync(
        string nodeId,
        string publicKeyPem,
        DateTimeOffset enrolledAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Nodes (NodeId, PublicKeyPem, EnrolledAtUtc, LastSeenUtc, Status)
            VALUES ($nodeId, $publicKeyPem, $enrolledAtUtc, NULL, 'enrolled');
            """;
        command.Parameters.AddWithValue("$nodeId", nodeId);
        command.Parameters.AddWithValue("$publicKeyPem", publicKeyPem);
        command.Parameters.AddWithValue("$enrolledAtUtc", enrolledAtUtc.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> EnsureEnrolledAsync(
        string nodeId,
        string publicKeyPem,
        DateTimeOffset enrolledAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Nodes (NodeId, PublicKeyPem, EnrolledAtUtc, LastSeenUtc, Status)
            VALUES ($nodeId, $publicKeyPem, $enrolledAtUtc, NULL, 'enrolled')
            ON CONFLICT(NodeId) DO UPDATE SET
                Status = CASE WHEN Nodes.PublicKeyPem = excluded.PublicKeyPem THEN Nodes.Status ELSE Nodes.Status END
            WHERE Nodes.PublicKeyPem = excluded.PublicKeyPem;
            """;
        command.Parameters.AddWithValue("$nodeId", nodeId);
        command.Parameters.AddWithValue("$publicKeyPem", publicKeyPem);
        command.Parameters.AddWithValue("$enrolledAtUtc", enrolledAtUtc.ToUniversalTime().ToString("O"));
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<string?> GetPublicKeyAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT PublicKeyPem FROM Nodes WHERE NodeId = $nodeId LIMIT 1;";
        command.Parameters.AddWithValue("$nodeId", nodeId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task<bool> TryConsumeHeartbeatNonceAsync(
        string nodeId,
        string nonce,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var cleanup = connection.CreateCommand())
        {
            cleanup.Transaction = (SqliteTransaction)transaction;
            cleanup.CommandText = "DELETE FROM HeartbeatNonces WHERE ExpiresAtUtc <= $nowUtc;";
            cleanup.Parameters.AddWithValue("$nowUtc", nowUtc.ToUniversalTime().ToString("O"));
            await cleanup.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var insert = connection.CreateCommand();
        insert.Transaction = (SqliteTransaction)transaction;
        insert.CommandText = """
            INSERT OR IGNORE INTO HeartbeatNonces (NodeId, Nonce, ExpiresAtUtc)
            VALUES ($nodeId, $nonce, $expiresAtUtc);
            """;
        insert.Parameters.AddWithValue("$nodeId", nodeId);
        insert.Parameters.AddWithValue("$nonce", nonce);
        insert.Parameters.AddWithValue("$expiresAtUtc", expiresAtUtc.ToUniversalTime().ToString("O"));
        var inserted = await insert.ExecuteNonQueryAsync(cancellationToken) == 1;
        await transaction.CommitAsync(cancellationToken);
        return inserted;
    }

    public async Task<bool> UpdateHeartbeatAsync(
        string nodeId,
        DateTimeOffset seenAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Nodes
            SET LastSeenUtc = $lastSeenUtc, Status = 'online'
            WHERE NodeId = $nodeId;
            """;
        command.Parameters.AddWithValue("$nodeId", nodeId);
        command.Parameters.AddWithValue("$lastSeenUtc", seenAtUtc.ToUniversalTime().ToString("O"));
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> SaveTelemetryAsync(
        string nodeId,
        NodeTelemetrySnapshot snapshot,
        DateTimeOffset receivedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var snapshotJson = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO NodeTelemetry (NodeId, ReceivedAtUtc, SnapshotJson)
            VALUES ($nodeId, $receivedAtUtc, $snapshotJson)
            ON CONFLICT(NodeId) DO UPDATE SET
                ReceivedAtUtc = excluded.ReceivedAtUtc,
                SnapshotJson = excluded.SnapshotJson;
            """;
        command.Parameters.AddWithValue("$nodeId", nodeId);
        command.Parameters.AddWithValue("$receivedAtUtc", receivedAtUtc.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$snapshotJson", snapshotJson);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<StoredNodeTelemetry?> GetTelemetryAsync(
        string nodeId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ReceivedAtUtc, SnapshotJson
            FROM NodeTelemetry
            WHERE NodeId = $nodeId
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$nodeId", nodeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var snapshot = JsonSerializer.Deserialize<NodeTelemetrySnapshot>(
            reader.GetString(1),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (snapshot is null)
        {
            return null;
        }

        return new StoredNodeTelemetry(
            nodeId,
            DateTimeOffset.Parse(reader.GetString(0)),
            snapshot);
    }

    public async Task<IReadOnlyList<NodeDashboardRecord>> ListDashboardAsync(
        CancellationToken cancellationToken = default)
    {
        var nodes = new List<NodeDashboardRecord>();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT n.NodeId, n.EnrolledAtUtc, n.LastSeenUtc, n.Status,
                   t.ReceivedAtUtc, t.SnapshotJson
            FROM Nodes AS n
            LEFT JOIN NodeTelemetry AS t ON t.NodeId = n.NodeId
            ORDER BY n.EnrolledAtUtc DESC;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        while (await reader.ReadAsync(cancellationToken))
        {
            StoredNodeTelemetry? telemetry = null;
            if (!reader.IsDBNull(4) && !reader.IsDBNull(5))
            {
                var snapshot = JsonSerializer.Deserialize<NodeTelemetrySnapshot>(
                    reader.GetString(5),
                    jsonOptions);
                if (snapshot is not null)
                {
                    telemetry = new StoredNodeTelemetry(
                        reader.GetString(0),
                        DateTimeOffset.Parse(reader.GetString(4)),
                        snapshot);
                }
            }

            nodes.Add(new NodeDashboardRecord(
                reader.GetString(0),
                DateTimeOffset.Parse(reader.GetString(1)),
                reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2)),
                reader.GetString(3),
                telemetry));
        }

        return nodes;
    }

    public async Task<IReadOnlyList<RegisteredNode>> ListAsync(CancellationToken cancellationToken = default)
    {
        var nodes = new List<RegisteredNode>();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT NodeId, PublicKeyPem, EnrolledAtUtc, LastSeenUtc, Status
            FROM Nodes
            ORDER BY EnrolledAtUtc DESC;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            nodes.Add(new RegisteredNode(
                reader.GetString(0),
                reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2)),
                reader.IsDBNull(3) ? null : DateTimeOffset.Parse(reader.GetString(3)),
                reader.GetString(4)));
        }

        return nodes;
    }
}
