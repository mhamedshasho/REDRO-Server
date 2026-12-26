using System.Text.Json;
using System.Text.Json.Serialization;

namespace Redro.Server.RuntimeManager;

public enum ProvisioningStage
{
    NotStarted,
    PreflightComplete,
    BundleVerified,
    WslPrerequisitesReady,
    DistributionImported,
    DockerInstalled,
    WorkloadsLoaded,
    HealthChecksPassed,
    Completed,
    Failed
}

public sealed record ProvisioningJournal(
    int SchemaVersion,
    string InstallationId,
    ProvisioningStage Stage,
    DateTimeOffset UpdatedAtUtc,
    string? LastFailureCode);

public sealed class ProvisioningJournalStore
{
    private const int CurrentSchemaVersion = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<ProvisioningJournal?> ReadAsync(
        string journalPath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(journalPath))
            return null;

        await using FileStream stream = new(journalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        ProvisioningJournal? journal = await JsonSerializer.DeserializeAsync<ProvisioningJournal>(
            stream, Options, cancellationToken);

        if (journal is null || journal.SchemaVersion != CurrentSchemaVersion
            || !Guid.TryParse(journal.InstallationId, out _)
            || !Enum.IsDefined(journal.Stage))
        {
            throw new InvalidDataException("Provisioning journal is invalid or uses an unsupported schema.");
        }

        return journal;
    }

    public async Task WriteAsync(
        string journalPath,
        ProvisioningJournal journal,
        CancellationToken cancellationToken = default)
    {
        if (journal.SchemaVersion != CurrentSchemaVersion
            || !Guid.TryParse(journal.InstallationId, out _)
            || !Enum.IsDefined(journal.Stage))
        {
            throw new ArgumentException("Provisioning journal fields are invalid.", nameof(journal));
        }

        string fullPath = Path.GetFullPath(journalPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
            throw new ArgumentException("Journal path must have a parent directory.", nameof(journalPath));

        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (FileStream stream = new(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, journal, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}

public static class ProvisioningTransitions
{
    private static readonly IReadOnlyDictionary<ProvisioningStage, ProvisioningStage[]> Allowed =
        new Dictionary<ProvisioningStage, ProvisioningStage[]>
        {
            [ProvisioningStage.NotStarted] = [ProvisioningStage.PreflightComplete, ProvisioningStage.Failed],
            [ProvisioningStage.PreflightComplete] = [ProvisioningStage.BundleVerified, ProvisioningStage.Failed],
            [ProvisioningStage.BundleVerified] = [ProvisioningStage.WslPrerequisitesReady, ProvisioningStage.Failed],
            [ProvisioningStage.WslPrerequisitesReady] = [ProvisioningStage.DistributionImported, ProvisioningStage.Failed],
            [ProvisioningStage.DistributionImported] = [ProvisioningStage.DockerInstalled, ProvisioningStage.Failed],
            [ProvisioningStage.DockerInstalled] = [ProvisioningStage.WorkloadsLoaded, ProvisioningStage.Failed],
            [ProvisioningStage.WorkloadsLoaded] = [ProvisioningStage.HealthChecksPassed, ProvisioningStage.Failed],
            [ProvisioningStage.HealthChecksPassed] = [ProvisioningStage.Completed, ProvisioningStage.Failed],
            [ProvisioningStage.Completed] = [],
            [ProvisioningStage.Failed] = [ProvisioningStage.PreflightComplete]
        };

    public static bool CanTransition(ProvisioningStage current, ProvisioningStage next) =>
        Allowed.TryGetValue(current, out ProvisioningStage[]? allowed)
        && allowed.Contains(next);
}
