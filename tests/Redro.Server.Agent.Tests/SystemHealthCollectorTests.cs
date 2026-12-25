using Microsoft.Extensions.Logging.Abstractions;
using Redro.Server.Agent.Services;

namespace Redro.Server.Agent.Tests;

public sealed class SystemHealthCollectorTests
{
    [Fact]
    public void Collect_ReturnsHostIdentityAndTimestamp()
    {
        var collector = new SystemHealthCollector(NullLogger<SystemHealthCollector>.Instance);

        var snapshot = collector.Collect();

        Assert.Equal(Environment.MachineName, snapshot.MachineName);
        Assert.True(snapshot.CapturedAtUtc <= DateTimeOffset.UtcNow);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.OperatingSystem));
        Assert.False(string.IsNullOrWhiteSpace(snapshot.AgentVersion));
        Assert.True(snapshot.Uptime >= TimeSpan.Zero);
    }

    [Fact]
    public void Collect_ReturnsNonNullResourceCollections()
    {
        var collector = new SystemHealthCollector(NullLogger<SystemHealthCollector>.Instance);

        var snapshot = collector.Collect();

        Assert.NotNull(snapshot.Disks);
        Assert.NotNull(snapshot.Networks);
        Assert.All(snapshot.Disks, disk =>
        {
            Assert.True(disk.TotalBytes >= 0);
            Assert.True(disk.AvailableBytes >= 0);
            Assert.True(disk.AvailableBytes <= disk.TotalBytes);
        });
        Assert.All(snapshot.Networks, network =>
        {
            Assert.True(network.SpeedBitsPerSecond >= -1);
            Assert.True(network.BytesReceived >= 0);
            Assert.True(network.BytesSent >= 0);
        });
    }

    [Fact]
    public void Collect_ReportsCpuAndMemoryAsUnavailableOutsideWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var collector = new SystemHealthCollector(NullLogger<SystemHealthCollector>.Instance);
        var snapshot = collector.Collect();

        Assert.Null(snapshot.CpuUsagePercent);
        Assert.Null(snapshot.MemoryUsagePercent);
        Assert.Null(snapshot.TotalMemoryBytes);
        Assert.Null(snapshot.AvailableMemoryBytes);
    }

    [Fact]
    public void Collect_ReportsValidMemoryValuesWhenAvailable()
    {
        var collector = new SystemHealthCollector(NullLogger<SystemHealthCollector>.Instance);
        var snapshot = collector.Collect();

        if (snapshot.TotalMemoryBytes is null || snapshot.AvailableMemoryBytes is null)
        {
            return;
        }

        Assert.True(snapshot.TotalMemoryBytes > 0);
        Assert.InRange(snapshot.AvailableMemoryBytes.Value, 0L, snapshot.TotalMemoryBytes.Value);
        Assert.InRange(snapshot.MemoryUsagePercent!.Value, 0u, 100u);
    }
}
