using Microsoft.Data.Sqlite;
using Redro.Server.ControlPlane.Services;

namespace Redro.Server.Agent.Tests;

public sealed class HeartbeatNonceRepositoryTests
{
    [Fact]
    public async Task Nonce_RemainsConsumedAfterRepositoryRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "REDRO-Heartbeat-Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "nodes.db");

        try
        {
            var now = DateTimeOffset.UtcNow;
            var nodeId = Guid.NewGuid().ToString("N");
            const string nonce = "9F4D6C1A7B2E8F0D9A3C5E7B1D4F6A8C";
            var firstRepository = new NodeRepository(databasePath);
            await firstRepository.InitializeAsync();
            Assert.True(await firstRepository.EnsureEnrolledAsync(
                nodeId, "public-key", now));

            Assert.True(await firstRepository.TryConsumeHeartbeatNonceAsync(
                nodeId, nonce, now.AddMinutes(3), now));

            var restartedRepository = new NodeRepository(databasePath);
            await restartedRepository.InitializeAsync();

            Assert.False(await restartedRepository.TryConsumeHeartbeatNonceAsync(
                nodeId, nonce, now.AddMinutes(3), now));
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
    public async Task ExpiredNonce_CanBeConsumedAgain()
    {
        var directory = Path.Combine(Path.GetTempPath(), "REDRO-Heartbeat-Tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "nodes.db");

        try
        {
            var now = DateTimeOffset.UtcNow;
            var nodeId = Guid.NewGuid().ToString("N");
            const string nonce = "A84F6C1D9B2E7A0F3C5D8E1B4A6F9C2D";
            var repository = new NodeRepository(databasePath);
            await repository.InitializeAsync();
            await repository.EnsureEnrolledAsync(nodeId, "public-key", now);

            Assert.True(await repository.TryConsumeHeartbeatNonceAsync(
                nodeId, nonce, now.AddMinutes(3), now));
            Assert.True(await repository.TryConsumeHeartbeatNonceAsync(
                nodeId, nonce, now.AddMinutes(7), now.AddMinutes(4)));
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
