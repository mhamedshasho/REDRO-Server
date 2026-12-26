using System.Security.Cryptography;

namespace Redro.Server.RuntimeManager;

public sealed record ManifestSignatureVerificationResult(bool IsValid, string? Error);

/// <summary>
/// Verifies a detached ECDSA P-256/SHA-256 signature over the exact manifest bytes.
/// The trusted public key is supplied by deployment configuration and is never read
/// from the bundle itself.
/// </summary>
public sealed class ManifestSignatureVerifier
{
    public async Task<ManifestSignatureVerificationResult> VerifyAsync(
        string bundleDirectory,
        string manifestPath,
        string signaturePath,
        string trustedPublicKeyPem,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string root = Path.GetFullPath(bundleDirectory);
            string manifestFullPath = Path.GetFullPath(manifestPath);
            string signatureFullPath = Path.GetFullPath(signaturePath);

            if (!IsWithinDirectory(root, manifestFullPath) ||
                !IsWithinDirectory(root, signatureFullPath))
            {
                return Invalid("Manifest and signature files must be inside the selected bundle directory.");
            }

            if (!File.Exists(manifestFullPath) || !File.Exists(signatureFullPath))
            {
                return Invalid("The offline manifest or its detached signature was not found.");
            }

            if (string.IsNullOrWhiteSpace(trustedPublicKeyPem))
            {
                return Invalid("A trusted manifest verification public key is required.");
            }

            byte[] manifestBytes = await File.ReadAllBytesAsync(manifestFullPath, cancellationToken);
            byte[] signatureBytes = await File.ReadAllBytesAsync(signatureFullPath, cancellationToken);

            using ECDsa verifier = ECDsa.Create();
            verifier.ImportFromPem(trustedPublicKeyPem);
            bool valid = verifier.VerifyData(manifestBytes, signatureBytes, HashAlgorithmName.SHA256);
            return valid
                ? new ManifestSignatureVerificationResult(true, null)
                : Invalid("The detached manifest signature is invalid.");
        }
        catch (ArgumentException)
        {
            return Invalid("The trusted manifest verification key is not a valid PEM public key.");
        }
        catch (CryptographicException)
        {
            return Invalid("The detached manifest signature or trusted verification key is invalid.");
        }
        catch (IOException)
        {
            return Invalid("The manifest or detached signature could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            return Invalid("Access to the manifest or detached signature was denied.");
        }
    }

    private static bool IsWithinDirectory(string root, string candidate)
    {
        string prefix = Path.EndsInDirectorySeparator(root)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal);
    }

    private static ManifestSignatureVerificationResult Invalid(string error) =>
        new(false, error);
}
