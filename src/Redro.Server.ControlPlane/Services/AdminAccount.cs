namespace Redro.Server.ControlPlane.Services;

public sealed record AdminAccount(
    string UserId,
    string Username,
    string NormalizedUsername,
    string PasswordHash,
    string Role,
    bool IsEnabled,
    DateTimeOffset CreatedAtUtc);
