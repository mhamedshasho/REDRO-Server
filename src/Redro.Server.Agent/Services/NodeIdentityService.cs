using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redro.Server.Agent.Services;

public sealed record NodeIdentity(string NodeId, string PublicKeyPem);

/// <summary>
/// Creates a persistent node identity and protects its private signing key with
/// Windows DPAPI machine scope. The identity file must also have restrictive NTFS ACLs.
/// </summary>
public sealed class NodeIdentityService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object sync = new();
    private readonly string identityPath;
    private ECDsa? signingKey;
    private NodeIdentity? identity;
    private bool disposed;

    public NodeIdentityService(ILogger<NodeIdentityService> logger, string? storageDirectory = null)
    {
        Logger = logger;
        var directory = storageDirectory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "REDRO", "Server Agent");
        identityPath = Path.Combine(directory, "identity.json");
    }

    private ILogger<NodeIdentityService> Logger { get; }

    public NodeIdentity GetIdentity()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (identity is not null)
            {
                return identity;
            }

            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Persistent REDRO node identity currently requires Windows DPAPI.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(identityPath)!);

            if (File.Exists(identityPath))
            {
                LoadExistingIdentity();
            }
            else
            {
                CreateIdentity();
            }

            return identity!;
        }
    }

    public byte[] SignChallenge(byte[] challenge)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        lock (sync)
        {
            _ = GetIdentity();
            return signingKey!.SignData(challenge, HashAlgorithmName.SHA256);
        }
    }

    [SupportedOSPlatform("windows")]
    private void CreateIdentity()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = key.ExportPkcs8PrivateKey();
        try
        {
            var protectedKey = ProtectedData.Protect(privateKey, optionalEntropy: null, DataProtectionScope.LocalMachine);
            var stored = new IdentityFile(
                SchemaVersion: 1,
                NodeId: Guid.NewGuid().ToString("N"),
                ProtectedPrivateKey: Convert.ToBase64String(protectedKey));

            WriteIdentityAtomically(stored);

            signingKey = ECDsa.Create();
            signingKey.ImportPkcs8PrivateKey(privateKey, out _);
            identity = new NodeIdentity(stored.NodeId, signingKey.ExportSubjectPublicKeyInfoPem());
            Logger.LogInformation("Created persistent REDRO node identity {NodeId}", identity.NodeId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    [SupportedOSPlatform("windows")]
    private void LoadExistingIdentity()
    {
        var json = File.ReadAllText(identityPath);
        var stored = JsonSerializer.Deserialize<IdentityFile>(json, JsonOptions)
            ?? throw new InvalidDataException("The REDRO node identity file is empty or invalid.");

        if (stored.SchemaVersion != 1 ||
            !Guid.TryParseExact(stored.NodeId, "N", out _) ||
            string.IsNullOrWhiteSpace(stored.ProtectedPrivateKey))
        {
            throw new InvalidDataException("The REDRO node identity file has an unsupported or invalid format.");
        }

        byte[] protectedKey;
        try
        {
            protectedKey = Convert.FromBase64String(stored.ProtectedPrivateKey);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("The REDRO node identity contains invalid protected key data.", exception);
        }

        byte[] privateKey;
        try
        {
            privateKey = ProtectedData.Unprotect(protectedKey, optionalEntropy: null, DataProtectionScope.LocalMachine);
        }
        catch (CryptographicException exception)
        {
            throw new InvalidDataException(
                "Windows could not decrypt the REDRO node identity. The machine may have been restored or the identity file altered. Do not delete it automatically.",
                exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedKey);
        }

        try
        {
            signingKey = ECDsa.Create();
            signingKey.ImportPkcs8PrivateKey(privateKey, out var bytesRead);
            if (bytesRead != privateKey.Length)
            {
                signingKey.Dispose();
                signingKey = null;
                throw new InvalidDataException("The REDRO node private key contains unexpected trailing data.");
            }

            identity = new NodeIdentity(stored.NodeId, signingKey.ExportSubjectPublicKeyInfoPem());
            Logger.LogInformation("Loaded persistent REDRO node identity {NodeId}", identity.NodeId);
        }
        catch
        {
            signingKey?.Dispose();
            signingKey = null;
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    private void WriteIdentityAtomically(IdentityFile stored)
    {
        var directory = Path.GetDirectoryName(identityPath)!;
        var temporaryPath = Path.Combine(directory, $"identity.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(stored, JsonOptions);
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                options: FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, identityPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            signingKey?.Dispose();
            signingKey = null;
            disposed = true;
        }
    }

    private sealed record IdentityFile(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("nodeId")] string NodeId,
        [property: JsonPropertyName("protectedPrivateKey")] string ProtectedPrivateKey);
}
