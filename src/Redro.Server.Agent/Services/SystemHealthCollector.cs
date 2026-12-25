using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Redro.Server.Agent.Models;

namespace Redro.Server.Agent.Services;

public sealed class SystemHealthCollector(ILogger<SystemHealthCollector> logger)
{
    private static readonly DateTimeOffset SystemBootTime =
        DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    private readonly object cpuLock = new();
    private CpuTimes? previousCpuTimes;

    public HealthSnapshot Collect()
    {
        var cpuUsage = CollectCpuUsage();
        var memory = CollectMemory();
        var disks = CollectDisks();
        var networks = CollectNetworks();

        return new HealthSnapshot(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            MachineName: Environment.MachineName,
            OperatingSystem: Environment.OSVersion.Platform.ToString(),
            OperatingSystemVersion: Environment.OSVersion.VersionString,
            AgentVersion: typeof(SystemHealthCollector).Assembly.GetName().Version?.ToString() ?? "unknown",
            Uptime: DateTimeOffset.UtcNow - SystemBootTime,
            IsElevated: IsProcessElevated(),
            CpuUsagePercent: cpuUsage,
            MemoryUsagePercent: memory?.UsagePercent,
            TotalMemoryBytes: memory?.TotalBytes,
            AvailableMemoryBytes: memory?.AvailableBytes,
            Disks: disks,
            Networks: networks);
    }

    private double? CollectCpuUsage()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
            {
                logger.LogWarning("Windows did not provide CPU time counters");
                return null;
            }

            var current = new CpuTimes(
                idle.ToUInt64(),
                kernel.ToUInt64(),
                user.ToUInt64());

            lock (cpuLock)
            {
                var previous = previousCpuTimes;
                previousCpuTimes = current;

                // The first sample establishes a baseline; a percentage needs two samples.
                if (previous is null)
                {
                    return null;
                }

                if (current.Idle < previous.Value.Idle ||
                    current.Kernel < previous.Value.Kernel ||
                    current.User < previous.Value.User)
                {
                    return null;
                }

                var idleDelta = current.Idle - previous.Value.Idle;
                var kernelDelta = current.Kernel - previous.Value.Kernel;
                var userDelta = current.User - previous.Value.User;
                var totalDelta = kernelDelta + userDelta;

                if (totalDelta == 0 || idleDelta > totalDelta)
                {
                    return null;
                }

                return Math.Clamp((double)(totalDelta - idleDelta) / totalDelta * 100d, 0d, 100d);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            logger.LogWarning(exception, "Windows CPU counters are unavailable");
            return null;
        }
    }

    private MemoryHealth? CollectMemory()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var status = new NativeMethods.MemoryStatusEx
            {
                Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>()
            };

            if (!NativeMethods.GlobalMemoryStatusEx(ref status))
            {
                logger.LogWarning("Windows did not provide physical memory status");
                return null;
            }

            return new MemoryHealth(
                (long)Math.Min(status.TotalPhysical, (ulong)long.MaxValue),
                (long)Math.Min(status.AvailablePhysical, (ulong)long.MaxValue),
                status.MemoryLoad);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            logger.LogWarning(exception, "Windows memory counters are unavailable");
            return null;
        }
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
                .Select(network =>
                {
                    long received = 0;
                    long sent = 0;

                    try
                    {
                        var statistics = network.GetIPStatistics();
                        received = Math.Max(0, statistics.BytesReceived);
                        sent = Math.Max(0, statistics.BytesSent);
                    }
                    catch (NetworkInformationException exception)
                    {
                        logger.LogDebug(exception, "Traffic counters unavailable for {NetworkName}", network.Name);
                    }
                    catch (PlatformNotSupportedException exception)
                    {
                        logger.LogDebug(exception, "Traffic counters are unsupported for {NetworkName}", network.Name);
                    }

                    return new NetworkHealth(
                        network.Name,
                        network.NetworkInterfaceType.ToString(),
                        network.OperationalStatus == OperationalStatus.Up,
                        network.Speed,
                        received,
                        sent);
                })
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

    private readonly record struct CpuTimes(ulong Idle, ulong Kernel, ulong User);

    private sealed record MemoryHealth(long TotalBytes, long AvailableBytes, uint UsagePercent);

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct FileTime
        {
            public uint Low;
            public uint High;

            public readonly ulong ToUInt64() => ((ulong)High << 32) | Low;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        internal struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public ulong TotalPageFile;
            public ulong AvailablePageFile;
            public ulong TotalVirtual;
            public ulong AvailableVirtual;
            public ulong AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetSystemTimes(
            out FileTime idleTime,
            out FileTime kernelTime,
            out FileTime userTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    }
}
