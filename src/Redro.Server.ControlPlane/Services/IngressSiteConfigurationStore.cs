using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redro.Server.ControlPlane.Services;

public sealed class IngressSiteConfigurationStore(IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private string? ConfigurationPath
    {
        get
        {
            var configured = configuration["REDRO_INGRESS_CONFIG_PATH"];
            return string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured)
                ? null
                : Path.GetFullPath(configured);
        }
    }

    public async Task<IReadOnlyList<IngressSiteRecord>?> ReadAsync(CancellationToken cancellationToken = default)
    {
        var path = ConfigurationPath;
        if (path is null || !File.Exists(path)) return null;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
        var document = await JsonSerializer.DeserializeAsync<IngressSiteDocument>(stream, JsonOptions, cancellationToken);
        return document?.RedroManagedIngress?.Sites ?? [];
    }

    public async Task<bool> WriteAsync(IReadOnlyList<IngressSiteRecord> sites, CancellationToken cancellationToken = default)
    {
        var path = ConfigurationPath;
        if (path is null) return false;
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) return false;
        Directory.CreateDirectory(directory);
        var temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await JsonSerializer.SerializeAsync(stream, new IngressSiteDocument
                {
                    RedroManagedIngress = new IngressSiteSection { Managed = true, Sites = sites }
                }, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            File.Move(temporaryPath, path, true);
            return true;
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}

public sealed class IngressSiteDocument { public IngressSiteSection? RedroManagedIngress { get; set; } }
public sealed class IngressSiteSection { public bool Managed { get; set; } public IReadOnlyList<IngressSiteRecord> Sites { get; set; } = []; }
public sealed class IngressSiteRecord
{
    public string Slug { get; set; } = string.Empty;
    public string UpstreamBaseUrl { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string AccessMode { get; set; } = "PublicReadOnly";
    public string AccessTokenEnvironmentVariable { get; set; } = string.Empty;
}
public sealed record IngressSiteUpdateRequest(IReadOnlyList<IngressSiteRecord>? Sites);
