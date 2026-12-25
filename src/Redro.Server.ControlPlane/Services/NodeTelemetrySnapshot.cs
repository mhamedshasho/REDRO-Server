namespace Redro.Server.ControlPlane.Services;

public sealed record NodeTelemetrySnapshot(
    DateTimeOffset CapturedAtUtc,
    string MachineName,
    string OperatingSystem,
    string OperatingSystemVersion,
    string AgentVersion,
    long UptimeSeconds,
    bool IsElevated,
    double? CpuUsagePercent,
    double? MemoryUsagePercent,
    long? TotalMemoryBytes,
    long? AvailableMemoryBytes,
    IReadOnlyList<NodeDiskTelemetry> Disks,
    IReadOnlyList<NodeNetworkTelemetry> Networks);

public sealed record NodeDiskTelemetry(
    string Name,
    string Format,
    long TotalBytes,
    long AvailableBytes);

public sealed record NodeNetworkTelemetry(
    string Name,
    string NetworkInterfaceType,
    bool IsOperational,
    long SpeedBitsPerSecond,
    long BytesReceived,
    long BytesSent);

public sealed record StoredNodeTelemetry(
    string NodeId,
    DateTimeOffset ReceivedAtUtc,
    NodeTelemetrySnapshot Snapshot);
