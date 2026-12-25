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
        });
    }
}
