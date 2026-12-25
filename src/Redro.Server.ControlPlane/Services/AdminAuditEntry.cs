namespace Redro.Server.ControlPlane.Services;

public sealed record AdminAuditEntry(
    long Id,
    string? ActorUserId,
    string EventType,
    string? Target,
    string? RemoteIp,
    DateTimeOffset CreatedAtUtc);
