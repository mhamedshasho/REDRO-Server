using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Redro.Server.ControlPlane.Services;

public sealed class HeartbeatReplayGuard
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> usedNonces = new(StringComparer.Ordinal);

    public bool TryAccept(string nodeId, string nonce, DateTimeOffset now)
    {
        foreach (var item in usedNonces)
        {
            if (item.Value <= now)
            {
                usedNonces.TryRemove(item.Key, out _);
            }
        }

        if (usedNonces.Count >= 100_000 || string.IsNullOrWhiteSpace(nonce) || nonce.Length > 96)
        {
            return false;
        }

        var key = $"{nodeId}:{nonce}";
        return usedNonces.TryAdd(key, now.AddMinutes(3));
    }
}
