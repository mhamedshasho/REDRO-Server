using Redro.Server.ControlPlane.Services;

namespace Redro.Server.Agent.Tests;

public sealed class HeartbeatReplayGuardTests
{
    [Fact]
    public void Nonce_IsAcceptedOncePerNode()
    {
        var guard = new HeartbeatReplayGuard();
        var now = DateTimeOffset.UtcNow;
        var nonce = Convert.ToHexString(Guid.NewGuid().ToByteArray());
        var nodeId = Guid.NewGuid().ToString("N");

        Assert.True(guard.TryAccept(nodeId, nonce, now));
        Assert.False(guard.TryAccept(nodeId, nonce, now));
    }

    [Fact]
    public void ExpiredNonce_CanBeAcceptedAgain()
    {
        var guard = new HeartbeatReplayGuard();
        var now = DateTimeOffset.UtcNow;
        var nonce = Convert.ToHexString(Guid.NewGuid().ToByteArray());
        var nodeId = Guid.NewGuid().ToString("N");

        Assert.True(guard.TryAccept(nodeId, nonce, now));
        Assert.True(guard.TryAccept(nodeId, nonce, now.AddMinutes(4)));
    }
}
