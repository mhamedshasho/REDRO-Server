using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redro.Server.RuntimeManager;

public sealed record OfflinePackageManifest(
    int SchemaVersion,
    string Product,
    string TargetPlatform,
    IReadOnlyList<OfflinePackage> Packages);

public sealed record OfflinePackage(
    string Id,
    string Version,
    string FileName,
    long SizeBytes,
    string Sha256);

public sealed record PackageVerificationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    int VerifiedPackages);

public sealed class OfflinePackageVerifier
{
    private const int CurrentSchemaVersion = 1;
    private const int MaximumPackageCount = 256;
    private const long MaximumPackageSizeBytes = 20L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<PackageVerificationResult> VerifySignedAsync(
        string bundleDirectory,
        string manifestPath,
        string signaturePath,
        string trustedPublicKeyPem,
        CancellationToken cancellationToken = default)
    {
        ManifestSignatureVerificationResult signature = await new ManifestSignatureVerifier()
            .VerifyAsync(bundleDirectory, manifestPath, signaturePath, trustedPublicKeyPem, cancellationToken);

        if (!signature.IsValid)
        {
            return Invalid(signature.Error ?? "The detached manifest signature is invalid.");
        }

        return await VerifyAsync(bundleDirectory, manifestPath, cancellationToken);
    }

    public async Task<PackageVerificationResult> VerifyAsync(
        string bundleDirectory,
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        string root;

        try
        {
            root = Path.GetFullPath(bundleDirectory);
            string manifestFullPath = Path.GetFullPath(manifestPath);
            if (!IsWithinDirectory(root, manifestFullPath))
            {
                return Invalid("Manifest path must be inside the selected bundle directory.");
            }

            if (!File.Exists(manifestFullPath))
            {
                return Invalid("Offline package manifest was not found.");
            }

            await using FileStream manifestStream = File.OpenRead(manifestFullPath);
            OfflinePackageManifest? manifest = await JsonSerializer.DeserializeAsync<OfflinePackageManifest>(
                manifestStream, JsonOptions, cancellationToken);

            if (manifest is null)
            {
                return Invalid("Offline package manifest is empty or invalid.");
            }

            if (manifest.SchemaVersion != CurrentSchemaVersion)
                errors.Add("Unsupported manifest schema version.");
            if (!string.Equals(manifest.Product, "REDRO-Server", StringComparison.Ordinal))
                errors.Add("Manifest product identifier is not REDRO-Server.");
            if (!string.Equals(manifest.TargetPlatform, "windows-x64-wsl2", StringComparison.Ordinal))
                errors.Add("Manifest target platform must be windows-x64-wsl2.");
            if (manifest.Packages is null || manifest.Packages.Count == 0 || manifest.Packages.Count > MaximumPackageCount)
                errors.Add($"Manifest must contain between 1 and {MaximumPackageCount} packages.");

            if (errors.Count > 0)
                return new PackageVerificationResult(false, errors, 0);

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int verified = 0;

            foreach (OfflinePackage package in manifest.Packages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(package.Id) || !seenIds.Add(package.Id))
                {
                    errors.Add("Package identifiers must be non-empty and unique.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(package.Version))
                {
                    errors.Add($"Package '{package.Id}' has no version.");
                    continue;
                }

                if (!IsSafeFileName(package.FileName) || !seenFiles.Add(package.FileName))
                {
                    errors.Add($"Package '{package.Id}' has an unsafe or duplicate file name.");
                    continue;
                }

                if (package.SizeBytes <= 0 || package.SizeBytes > MaximumPackageSizeBytes)
                {
                    errors.Add($"Package '{package.Id}' has an invalid size declaration.");
                    continue;
                }

                if (!IsSha256(package.Sha256))
                {
                    errors.Add($"Package '{package.Id}' has an invalid SHA-256 digest.");
                    continue;
                }

                string packagePath = Path.GetFullPath(Path.Combine(root, package.FileName));
                if (!IsWithinDirectory(root, packagePath))
                {
                    errors.Add($"Package '{package.Id}' resolves outside the bundle directory.");
                    continue;
                }

                var fileInfo = new FileInfo(packagePath);
                if (!fileInfo.Exists)
                {
                    errors.Add($"Package file '{package.FileName}' is missing.");
                    continue;
                }

                if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    errors.Add($"Package file '{package.FileName}' must not be a reparse point or symbolic link.");
                    continue;
                }

                if (fileInfo.Length != package.SizeBytes)
                {
                    errors.Add($"Package file '{package.FileName}' size does not match the manifest.");
                    continue;
                }

                await using FileStream packageStream = new(
                    packagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                byte[] actualHash = await SHA256.HashDataAsync(packageStream, cancellationToken);
                byte[] expectedHash = Convert.FromHexString(package.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                {
                    errors.Add($"Package file '{package.FileName}' failed SHA-256 verification.");
                    continue;
                }

                verified++;
            }

            return new PackageVerificationResult(errors.Count == 0, errors, verified);
        }
        catch (JsonException)
        {
            return Invalid("Offline package manifest JSON is malformed or contains unsupported fields.");
        }
        catch (IOException)
        {
            return Invalid("An offline bundle file could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            return Invalid("Access to the offline bundle was denied.");
        }
    }

    private static bool IsSafeFileName(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && string.Equals(value, Path.GetFileName(value), StringComparison.Ordinal)
        && value is not "." and not ".."
        && !value.Contains(Path.DirectorySeparatorChar)
        && !value.Contains(Path.AltDirectorySeparatorChar)
        && !value.Contains(':');

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static bool IsWithinDirectory(string root, string candidate)
    {
        string prefix = Path.EndsInDirectorySeparator(root)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    private static PackageVerificationResult Invalid(string error) =>
        new(false, [error], 0);
}
