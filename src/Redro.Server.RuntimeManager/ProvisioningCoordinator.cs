namespace Redro.Server.RuntimeManager;

public sealed record ProvisioningPreflight(
    bool IsWindowsX64,
    bool IsAdministrator,
    bool VirtualizationAvailable,
    bool WslCommandAvailable,
    bool ServiceIdentityReady,
    string? BlockingReason);

public sealed record ProvisioningPlan(
    bool CanProceed,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<ProvisioningStage> PlannedStages);

public sealed class ProvisioningCoordinator
{
    private static readonly ProvisioningStage[] Stages =
    [
        ProvisioningStage.PreflightComplete,
        ProvisioningStage.BundleVerified,
        ProvisioningStage.WslPrerequisitesReady,
        ProvisioningStage.DistributionImported,
        ProvisioningStage.DockerInstalled,
        ProvisioningStage.WorkloadsLoaded,
        ProvisioningStage.HealthChecksPassed,
        ProvisioningStage.Completed
    ];

    public ProvisioningPlan CreatePlan(ProvisioningPreflight preflight, ProvisioningStage currentStage)
    {
        var blockers = new List<string>();

        if (!preflight.IsWindowsX64)
            blockers.Add("REDRO Server runtime provisioning requires Windows x64.");
        if (!preflight.IsAdministrator)
            blockers.Add("Elevated installation permissions are required for host provisioning.");
        if (!preflight.VirtualizationAvailable)
            blockers.Add("Hardware virtualization is unavailable or disabled.");
        if (!preflight.WslCommandAvailable)
            blockers.Add("Windows Subsystem for Linux is unavailable.");
        if (!preflight.ServiceIdentityReady)
            blockers.Add("The dedicated REDRO runtime service identity is not provisioned.");
        if (!string.IsNullOrWhiteSpace(preflight.BlockingReason))
            blockers.Add(preflight.BlockingReason);

        int completedIndex = Array.IndexOf(Stages, currentStage);
        IReadOnlyList<ProvisioningStage> remaining = completedIndex < 0
            ? Stages
            : Stages.Skip(completedIndex + 1).ToArray();

        return new ProvisioningPlan(blockers.Count == 0, blockers, remaining);
    }
}
