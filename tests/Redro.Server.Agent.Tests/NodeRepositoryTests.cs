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
