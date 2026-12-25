using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Redro.Server.ControlPlane.Services;

public sealed record PendingEnrollment(string NodeId, string PublicKeyPem, byte[] Challenge, DateTimeOffset ExpiresAtUtc);

public sealed class EnrollmentChallengeStore
{
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    private const int MaximumPendingChallenges = 5_000;
    private readonly ConcurrentDictionary<string, PendingEnrollment> challenges = new(StringComparer.Ordinal);

    public (string ChallengeId, string ChallengeBase64, DateTimeOffset ExpiresAtUtc) Create(
        string nodeId,
        string publicKeyPem,
        DateTimeOffset now)
    {
        foreach (var item in challenges)
        {
            if (item.Value.ExpiresAtUtc <= now)
            {
                challenges.TryRemove(item.Key, out _);
            }
        }

        if (challenges.Count >= MaximumPendingChallenges)
        {
            throw new InvalidOperationException("The enrollment challenge capacity has been reached.");
        }

        var challenge = RandomNumberGenerator.GetBytes(32);
        var challengeId = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var expiresAt = now.Add(ChallengeLifetime);

        if (!challenges.TryAdd(challengeId, new PendingEnrollment(nodeId, publicKeyPem, challenge, expiresAt)))
        {
            CryptographicOperations.ZeroMemory(challenge);
            throw new InvalidOperationException("Could not allocate a unique enrollment challenge.");
        }

        return (challengeId, Convert.ToBase64String(challenge), expiresAt);
    }

    public bool TryConsume(string challengeId, DateTimeOffset now, out PendingEnrollment enrollment)
    {
        if (challenges.TryRemove(challengeId, out var value) && value.ExpiresAtUtc > now)
        {
            enrollment = value;
            return true;
        }

        if (value is not null)
        {
            CryptographicOperations.ZeroMemory(value.Challenge);
        }

        enrollment = null!;
        return false;
    }
}
