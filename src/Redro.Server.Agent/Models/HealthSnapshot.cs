namespace Redro.Server.Agent.Models;

public sealed record HealthSnapshot(
    DateTimeOffset CapturedAtUtc,
    string MachineName,
    string OperatingSystem,
    string OperatingSystemVersion,
    string AgentVersion,
    TimeSpan Uptime,
    bool IsElevated,
    double? CpuUsagePercent,
    double? MemoryUsagePercent,
    long? TotalMemoryBytes,
    long? AvailableMemoryBytes,
    IReadOnlyList<DiskHealth> Disks,
    IReadOnlyList<NetworkHealth> Networks);

public sealed record DiskHealth(
    string Name,
    string Format,
    long TotalBytes,
    long AvailableBytes);

public sealed record NetworkHealth(
    string Name,
    string NetworkInterfaceType,
    bool IsOperational,
    long SpeedBitsPerSecond,
    long BytesReceived,
    long BytesSent);
