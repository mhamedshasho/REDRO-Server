using Microsoft.Data.Sqlite;
using Redro.Server.ControlPlane.Services;

namespace Redro.Server.Agent.Tests;

public sealed class NodeRepositoryTests
{
    [Fact]
    public async Task Repository_PersistsRegisteredNodeAndPublicKey()
    {
        var directory = Path.Combine(Path.GetTempPath(), "REDRO-ControlPlane-Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "nodes.db");

        try
        {
            var repository = new NodeRepository(databasePath);
            await repository.InitializeAsync();

            var nodeId = Guid.NewGuid().ToString("N");
            const string publicKey = "-----BEGIN PUBLIC KEY-----\npublic-key-test\n-----END PUBLIC KEY-----";
            var enrolledAt = DateTimeOffset.UtcNow;

            Assert.False(await repository.ExistsAsync(nodeId));
            await repository.AddAsync(nodeId, publicKey, enrolledAt);

            Assert.True(await repository.ExistsAsync(nodeId));
            var nodes = await repository.ListAsync();
            var node = Assert.Single(nodes);
            Assert.Equal(nodeId, node.NodeId);
            Assert.Equal(publicKey, node.PublicKeyPem);
            Assert.Equal("enrolled", node.Status);
            Assert.Equal(enrolledAt.ToUniversalTime(), node.EnrolledAtUtc.ToUniversalTime());
            Assert.Null(node.LastSeenUtc);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
    [Fact]
    public async Task Telemetry_IsPersistedAndCanBeReadBack()
    {
        var directory = Path.Combine(Path.GetTempPath(), "REDRO-ControlPlane-Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "nodes.db");

        try
        {
            var repository = new NodeRepository(databasePath);
            await repository.InitializeAsync();
            var nodeId = Guid.NewGuid().ToString("N");
            await repository.AddAsync(
                nodeId,
                "public-key",
                DateTimeOffset.UtcNow);

            var capturedAt = DateTimeOffset.UtcNow;
            var snapshot = new NodeTelemetrySnapshot(
                capturedAt,
                "REDRO-TEST",
                "Microsoft Windows 11",
                "10.0",
                "1.0.0",
                3600,
                false,
                12.5,
                45.25,
                16_000_000_000,
                8_000_000_000,
                new[] { new NodeDiskTelemetry("C:", "NTFS", 500_000, 200_000) },
                new[] { new NodeNetworkTelemetry("Ethernet", "Ethernet", true, 1_000_000, 1000, 2000) });
            var receivedAt = DateTimeOffset.UtcNow;

            Assert.True(await repository.SaveTelemetryAsync(nodeId, snapshot, receivedAt));

            var stored = await repository.GetTelemetryAsync(nodeId);
            Assert.NotNull(stored);
            Assert.Equal(nodeId, stored.NodeId);
            Assert.Equal(receivedAt.ToUniversalTime(), stored.ReceivedAtUtc.ToUniversalTime());
            Assert.Equal("REDRO-TEST", stored.Snapshot.MachineName);
            Assert.Equal(12.5, stored.Snapshot.CpuUsagePercent);
            Assert.Equal(45.25, stored.Snapshot.MemoryUsagePercent);
            Assert.Single(stored.Snapshot.Disks);
            Assert.Single(stored.Snapshot.Networks);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ListDashboard_IncludesTelemetryWithoutExposingPublicKey()
    {
        var directory = Path.Combine(Path.GetTempPath(), "REDRO-ControlPlane-Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "nodes.db");

        try
        {
            var repository = new NodeRepository(databasePath);
            await repository.InitializeAsync();
            var nodeId = Guid.NewGuid().ToString("N");
            var neverConnectedNodeId = Guid.NewGuid().ToString("N");
            await repository.AddAsync(nodeId, "private-registry-key", DateTimeOffset.UtcNow);
            await repository.AddAsync(neverConnectedNodeId, "another-private-key", DateTimeOffset.UtcNow);

            var snapshot = new NodeTelemetrySnapshot(
                DateTimeOffset.UtcNow,
                "DASHBOARD-NODE",
                "Windows 11",
                "10.0",
                "1.0.0",
                120,
                false,
                25,
                50,
                8_000,
                4_000,
                Array.Empty<NodeDiskTelemetry>(),
                Array.Empty<NodeNetworkTelemetry>());
            await repository.SaveTelemetryAsync(nodeId, snapshot, DateTimeOffset.UtcNow);

            var records = await repository.ListDashboardAsync();
            Assert.Equal(2, records.Count);

            var record = Assert.Single(records.Where(item => item.NodeId == nodeId));
            Assert.NotNull(record.Telemetry);
            Assert.Equal("DASHBOARD-NODE", record.Telemetry.Snapshot.MachineName);

            var neverConnected = Assert.Single(records.Where(item => item.NodeId == neverConnectedNodeId));
            Assert.Null(neverConnected.Telemetry);
            Assert.Null(neverConnected.LastSeenUtc);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task EnsureEnrolled_AllowsSameKeyButRejectsKeyReplacement()
    {
        var directory = Path.Combine(Path.GetTempPath(), "REDRO-ControlPlane-Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "nodes.db");

        try
        {
            var repository = new NodeRepository(databasePath);
            await repository.InitializeAsync();

            var nodeId = Guid.NewGuid().ToString("N");
            const string originalKey = "public-key-original";
            const string replacementKey = "public-key-replacement";
            var enrolledAt = DateTimeOffset.UtcNow;

            Assert.True(await repository.EnsureEnrolledAsync(nodeId, originalKey, enrolledAt));
            Assert.True(await repository.EnsureEnrolledAsync(nodeId, originalKey, enrolledAt.AddMinutes(1)));
            Assert.False(await repository.EnsureEnrolledAsync(nodeId, replacementKey, enrolledAt.AddMinutes(2)));

            Assert.Equal(originalKey, await repository.GetPublicKeyAsync(nodeId));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
