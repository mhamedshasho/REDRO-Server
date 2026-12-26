using System.Security.Cryptography;
using System.Text.Json;
using Redro.Server.RuntimeManager;
using Xunit;

namespace Redro.Server.RuntimeManager.Tests;

public sealed class ProvisioningTests
{
    [Fact]
    public void TransitionGraph_RejectsSkippingRequiredStages()
    {
        Assert.False(ProvisioningTransitions.CanTransition(
            ProvisioningStage.NotStarted, ProvisioningStage.DockerInstalled));
        Assert.True(ProvisioningTransitions.CanTransition(
            ProvisioningStage.NotStarted, ProvisioningStage.PreflightComplete));
        Assert.False(ProvisioningTransitions.CanTransition(
            ProvisioningStage.Completed, ProvisioningStage.NotStarted));
    }

    [Fact]
    public void Plan_BlocksWhenServiceIdentityIsMissing()
    {
        var coordinator = new ProvisioningCoordinator();
        var preflight = new ProvisioningPreflight(true, true, true, true, false, null);

        ProvisioningPlan plan = coordinator.CreatePlan(preflight, ProvisioningStage.NotStarted);

        Assert.False(plan.CanProceed);
        Assert.Contains(plan.Blockers, blocker => blocker.Contains("service identity", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Journal_RoundTrips()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"redro-tests-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "state.json");
        try
        {
            var store = new ProvisioningJournalStore();
            var journal = new ProvisioningJournal(
                1, Guid.NewGuid().ToString("D"), ProvisioningStage.BundleVerified,
                DateTimeOffset.UtcNow, null);

            await store.WriteAsync(path, journal);
            ProvisioningJournal? loaded = await store.ReadAsync(path);

            Assert.Equal(journal.InstallationId, loaded?.InstallationId);
            Assert.Equal(ProvisioningStage.BundleVerified, loaded?.Stage);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PackageVerifier_AcceptsMatchingHashAndRejectsSameSizeTampering()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"redro-bundle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string packagePath = Path.Combine(directory, "runtime.pkg");
        string manifestPath = Path.Combine(directory, "manifest.json");
        byte[] packageBytes = "verified package payload"u8.ToArray();

        try
        {
            await File.WriteAllBytesAsync(packagePath, packageBytes);
            var manifest = new OfflinePackageManifest(
                1, "REDRO-Server", "windows-x64-wsl2",
                [new OfflinePackage("ubuntu-rootfs", "24.04", "runtime.pkg",
                    packageBytes.Length, Convert.ToHexString(SHA256.HashData(packageBytes)).ToLowerInvariant())]);

            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest));
            var verifier = new OfflinePackageVerifier();

            PackageVerificationResult valid = await verifier.VerifyAsync(directory, manifestPath);
            Assert.True(valid.IsValid);
            Assert.Equal(1, valid.VerifiedPackages);

            await File.WriteAllBytesAsync(packagePath, Enumerable.Repeat((byte)'X', packageBytes.Length).ToArray());
            PackageVerificationResult invalid = await verifier.VerifyAsync(directory, manifestPath);
            Assert.False(invalid.IsValid);
            Assert.Contains(invalid.Errors, error => error.Contains("SHA-256", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SignedPackageVerifier_RequiresValidDetachedSignature()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"redro-signed-bundle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string packagePath = Path.Combine(directory, "runtime.pkg");
        string manifestPath = Path.Combine(directory, "manifest.json");
        string signaturePath = Path.Combine(directory, "manifest.sig");
        byte[] packageBytes = "signed package payload"u8.ToArray();

        try
        {
            await File.WriteAllBytesAsync(packagePath, packageBytes);
            var manifest = new OfflinePackageManifest(
                1, "REDRO-Server", "windows-x64-wsl2",
                [new OfflinePackage("ubuntu-rootfs", "24.04", "runtime.pkg",
                    packageBytes.Length, Convert.ToHexString(SHA256.HashData(packageBytes)).ToLowerInvariant())]);
            byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
            await File.WriteAllBytesAsync(manifestPath, manifestBytes);

            using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string publicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem();
            byte[] signature = signingKey.SignData(manifestBytes, HashAlgorithmName.SHA256);
            await File.WriteAllBytesAsync(signaturePath, signature);

            var verifier = new OfflinePackageVerifier();
            PackageVerificationResult valid = await verifier.VerifySignedAsync(
                directory, manifestPath, signaturePath, publicKeyPem);
            Assert.True(valid.IsValid);
            Assert.Equal(1, valid.VerifiedPackages);

            manifestBytes[0] ^= 0x01;
            await File.WriteAllBytesAsync(manifestPath, manifestBytes);
            PackageVerificationResult tampered = await verifier.VerifySignedAsync(
                directory, manifestPath, signaturePath, publicKeyPem);
            Assert.False(tampered.IsValid);
            Assert.Contains(tampered.Errors, error => error.Contains("signature", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
