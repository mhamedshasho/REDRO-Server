using System.Net.NetworkInformation;
using System.Security.Principal;
using Redro.Server.Agent.Models;

namespace Redro.Server.Agent.Services;

public sealed class SystemHealthCollector(ILogger<SystemHealthCollector> logger)
{
    private static readonly DateTimeOffset ProcessStartedAt =
        DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public HealthSnapshot Collect()
    {
        var disks = CollectDisks();
        var networks = CollectNetworks();

        return new HealthSnapshot(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            MachineName: Environment.MachineName,
            OperatingSystem: Environment.OSVersion.Platform.ToString(),
            OperatingSystemVersion: Environment.OSVersion.VersionString,
            AgentVersion: typeof(SystemHealthCollector).Assembly.GetName().Version?.ToString() ?? "unknown",
            Uptime: DateTimeOffset.UtcNow - ProcessStartedAt,
            IsElevated: IsProcessElevated(),
            Disks: disks,
            Networks: networks);
    }

    private IReadOnlyList<DiskHealth> CollectDisks()
    {
        var result = new List<DiskHealth>();

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                result.Add(new DiskHealth(
                    drive.Name,
                    drive.DriveFormat,
                    drive.TotalSize,
                    drive.AvailableFreeSpace));
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Could not read disk information for {DriveName}", drive.Name);
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogWarning(exception, "Access denied while reading disk information for {DriveName}", drive.Name);
            }
        }

        return result;
    }

    private IReadOnlyList<NetworkHealth> CollectNetworks()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(network => network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(network => new NetworkHealth(
                    network.Name,
                    network.NetworkInterfaceType.ToString(),
                    network.OperationalStatus == OperationalStatus.Up,
                    network.Speed))
                .ToArray();
        }
        catch (NetworkInformationException exception)
        {
            logger.LogWarning(exception, "Could not collect network interface information");
            return [];
        }
    }

    private static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
