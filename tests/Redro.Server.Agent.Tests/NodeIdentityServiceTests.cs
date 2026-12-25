using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Redro.Server.Agent.Services;

namespace Redro.Server.Agent.Tests;

public sealed class NodeIdentityServiceTests
{
    [Fact]
    public void Identity_IsPersistentAcrossServiceInstances_AndPrivateKeyCanSign()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), "REDRO-Identity-Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            NodeIdentity first;
            byte[] signature;
            var challenge = RandomNumberGenerator.GetBytes(32);

            using (var service = new NodeIdentityService(
                NullLogger<NodeIdentityService>.Instance,
                directory))
            {
                first = service.GetIdentity();
                signature = service.SignChallenge(challenge);
            }

            using var reloaded = new NodeIdentityService(
                NullLogger<NodeIdentityService>.Instance,
                directory);
            var second = reloaded.GetIdentity();

            Assert.Equal(first.NodeId, second.NodeId);
            Assert.Equal(first.PublicKeyPem, second.PublicKeyPem);

            using var publicKey = ECDsa.Create();
            publicKey.ImportFromPem(second.PublicKeyPem);
            Assert.True(publicKey.VerifyData(challenge, signature, HashAlgorithmName.SHA256));

            var identityFile = File.ReadAllText(Path.Combine(directory, "identity.json"));
            Assert.DoesNotContain("PRIVATE KEY", identityFile, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("protectedPrivateKey", identityFile, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Identity_DoesNotSilentlyReplaceCorruptedExistingFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Path.Combine(Path.GetTempPath(), "REDRO-Identity-Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var identityPath = Path.Combine(directory, "identity.json");
        File.WriteAllText(identityPath, "{ invalid identity data");

        try
        {
            using var service = new NodeIdentityService(
                NullLogger<NodeIdentityService>.Instance,
                directory);

            Assert.ThrowsAny<Exception>(() => service.GetIdentity());
            Assert.Equal("{ invalid identity data", File.ReadAllText(identityPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
