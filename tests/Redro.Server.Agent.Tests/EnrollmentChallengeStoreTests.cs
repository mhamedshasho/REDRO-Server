using Redro.Server.ControlPlane.Services;

namespace Redro.Server.Agent.Tests;

public sealed class EnrollmentChallengeStoreTests
{
    [Fact]
    public void Challenge_CanOnlyBeConsumedOnce()
    {
        var store = new EnrollmentChallengeStore();
        var now = DateTimeOffset.UtcNow;
        var created = store.Create(
            Guid.NewGuid().ToString("N"),
            "-----BEGIN PUBLIC KEY-----\nZmFrZQ==\n-----END PUBLIC KEY-----",
            now);

        Assert.True(store.TryConsume(created.ChallengeId, now, out var first));
        Assert.Equal(created.ChallengeBase64, Convert.ToBase64String(first.Challenge));
        Assert.False(store.TryConsume(created.ChallengeId, now, out _));
    }

    [Fact]
    public void Challenge_ExpiresAfterFiveMinutes()
    {
        var store = new EnrollmentChallengeStore();
        var now = DateTimeOffset.UtcNow;
        var created = store.Create(
            Guid.NewGuid().ToString("N"),
            "unused-in-this-store-test",
            now);

        Assert.False(store.TryConsume(created.ChallengeId, now.AddMinutes(6), out _));
    }
}
