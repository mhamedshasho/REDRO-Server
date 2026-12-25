using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Redro.Server.ControlPlane.Services;

var builder = WebApplication.CreateBuilder(args);

var databasePath = builder.Configuration["REDRO_CONTROL_PLANE_DB"]
    ?? Path.Combine(builder.Environment.ContentRootPath, "data", "redro-control-plane.db");
var enrollmentToken = builder.Configuration["REDRO_ENROLLMENT_TOKEN"];

builder.Services.AddSingleton(new NodeRepository(databasePath));
builder.Services.AddSingleton<EnrollmentChallengeStore>();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("enrollment", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    options.AddPolicy("heartbeat", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));

    options.AddPolicy("admin", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

var app = builder.Build();
app.UseRateLimiter();
var repository = app.Services.GetRequiredService<NodeRepository>();
await repository.InitializeAsync();

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "REDRO Server Control Plane",
    status = "healthy",
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/api/v1/nodes", async (
    HttpContext context,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (!HasValidAdminToken(context, builder.Configuration["REDRO_ADMIN_TOKEN"]))
    {
        return Results.Unauthorized();
    }

    var now = DateTimeOffset.UtcNow;
    var nodes = await nodeRepository.ListAsync(cancellationToken);
    var response = nodes.Select(node => new NodeOverviewResponse(
        node.NodeId,
        node.EnrolledAtUtc,
        node.LastSeenUtc,
        node.LastSeenUtc is null
            ? "never_connected"
            : now - node.LastSeenUtc <= TimeSpan.FromSeconds(90)
                ? "online"
                : "offline"));

    return Results.Ok(new
    {
        generatedAtUtc = now,
        total = nodes.Count,
        nodes = response
    });
}).RequireRateLimiting("admin");

app.MapPost("/api/v1/enrollment/challenge", async (
    EnrollmentChallengeRequest request,
    HttpContext context,
    EnrollmentChallengeStore challengeStore,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (!HasValidBootstrapToken(context, enrollmentToken))
    {
        return Results.Unauthorized();
    }

    if (!Guid.TryParseExact(request.NodeId, "N", out _) ||
        string.IsNullOrWhiteSpace(request.PublicKeyPem) ||
        request.PublicKeyPem.Length > 4096)
    {
        return Results.BadRequest(new { error = "invalid_node_identity" });
    }

    if (!IsValidP256PublicKey(request.PublicKeyPem))
    {
        return Results.BadRequest(new { error = "invalid_public_key" });
    }

    try
    {
        var challenge = challengeStore.Create(request.NodeId, request.PublicKeyPem, DateTimeOffset.UtcNow);
        return Results.Ok(new EnrollmentChallengeResponse(
            challenge.ChallengeId,
            challenge.ChallengeBase64,
            challenge.ExpiresAtUtc));
    }
    catch (InvalidOperationException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireRateLimiting("enrollment");

app.MapPost("/api/v1/enrollment/complete", async (
    EnrollmentCompleteRequest request,
    HttpContext context,
    EnrollmentChallengeStore challengeStore,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (string.IsNullOrWhiteSpace(request.ChallengeId) ||
        request.ChallengeId.Length > 64 ||
        string.IsNullOrWhiteSpace(request.SignatureBase64) ||
        request.SignatureBase64.Length > 1024)
    {
        return Results.BadRequest(new { error = "invalid_enrollment_proof" });
    }

    if (!challengeStore.TryConsume(request.ChallengeId, DateTimeOffset.UtcNow, out var pending))
    {
        return Results.Unauthorized();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.SignatureBase64);
    }
    catch (FormatException)
    {
        CryptographicOperations.ZeroMemory(pending.Challenge);
        return Results.BadRequest(new { error = "invalid_signature_encoding" });
    }

    try
    {
        using var publicKey = ECDsa.Create();
        publicKey.ImportFromPem(pending.PublicKeyPem);

        if (!publicKey.VerifyData(pending.Challenge, signature, HashAlgorithmName.SHA256))
        {
            return Results.Unauthorized();
        }

        var enrolled = await nodeRepository.EnsureEnrolledAsync(
            pending.NodeId,
            pending.PublicKeyPem,
            DateTimeOffset.UtcNow,
            cancellationToken);
        if (!enrolled)
        {
            return Results.Conflict(new { error = "node_identity_mismatch" });
        }

        return Results.Created($"/api/v1/nodes/{pending.NodeId}", new
        {
            nodeId = pending.NodeId,
            status = "enrolled"
        });
    }
    catch (CryptographicException)
    {
        return Results.BadRequest(new { error = "invalid_public_key" });
    }
    finally
    {
        CryptographicOperations.ZeroMemory(signature);
        CryptographicOperations.ZeroMemory(pending.Challenge);
    }
}).RequireRateLimiting("enrollment");

app.MapPost("/api/v1/nodes/{nodeId}/heartbeat", async (
    string nodeId,
    HeartbeatRequest request,
    HttpContext context,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status426UpgradeRequired);
    }

    if (!Guid.TryParseExact(nodeId, "N", out _) ||
        request.TimestampUnixSeconds <= 0 ||
        string.IsNullOrWhiteSpace(request.Nonce) ||
        request.Nonce.Length is < 32 or > 96 ||
        string.IsNullOrWhiteSpace(request.SignatureBase64) ||
        request.SignatureBase64.Length > 1024)
    {
        return Results.BadRequest(new { error = "invalid_heartbeat" });
    }

    var now = DateTimeOffset.UtcNow;
    DateTimeOffset sentAt;
    try
    {
        sentAt = DateTimeOffset.FromUnixTimeSeconds(request.TimestampUnixSeconds);
    }
    catch (ArgumentOutOfRangeException)
    {
        return Results.BadRequest(new { error = "invalid_timestamp" });
    }

    if (Math.Abs((now - sentAt).TotalMinutes) > 2)
    {
        return Results.Unauthorized();
    }

    var publicKeyPem = await nodeRepository.GetPublicKeyAsync(nodeId, cancellationToken);
    if (publicKeyPem is null)
    {
        return Results.Unauthorized();
    }

    byte[] signature;
    try
    {
        signature = Convert.FromBase64String(request.SignatureBase64);
    }
    catch (FormatException)
    {
        return Results.BadRequest(new { error = "invalid_signature_encoding" });
    }

    try
    {
        var signedPayload = Encoding.UTF8.GetBytes(
            $"{nodeId}|{request.TimestampUnixSeconds}|{request.Nonce}");
        using var publicKey = ECDsa.Create();
        publicKey.ImportFromPem(publicKeyPem);
        if (!publicKey.VerifyData(signedPayload, signature, HashAlgorithmName.SHA256))
        {
            return Results.Unauthorized();
        }

        var nonceAccepted = await nodeRepository.TryConsumeHeartbeatNonceAsync(
            nodeId,
            request.Nonce,
            now.AddMinutes(3),
            now,
            cancellationToken);
        if (!nonceAccepted)
        {
            return Results.Unauthorized();
        }

        await nodeRepository.UpdateHeartbeatAsync(nodeId, now, cancellationToken);
        return Results.Ok(new { nodeId, status = "online", receivedAtUtc = now });
    }
    catch (CryptographicException)
    {
        return Results.Unauthorized();
    }
    finally
    {
        CryptographicOperations.ZeroMemory(signature);
    }
}).RequireRateLimiting("heartbeat");

app.Run();

static bool HasValidBootstrapToken(HttpContext context, string? configuredToken)
{
    if (string.IsNullOrWhiteSpace(configuredToken) || configuredToken.Length < 32)
    {
        return false;
    }

    var suppliedToken = context.Request.Headers["X-REDRO-Enrollment-Token"].ToString();
    if (string.IsNullOrEmpty(suppliedToken) || suppliedToken.Length > 512)
    {
        return false;
    }

    var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredToken));
    var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken));
    return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
}

 
static bool HasValidAdminToken(HttpContext context, string? configuredToken)
{
    if (string.IsNullOrWhiteSpace(configuredToken) || configuredToken.Length < 32)
    {
        return false;
    }

    var suppliedToken = context.Request.Headers["X-REDRO-Admin-Token"].ToString();
    if (string.IsNullOrEmpty(suppliedToken) || suppliedToken.Length > 512)
    {
        return false;
    }

    var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredToken));
    var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken));
    return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
}

static bool IsValidP256PublicKey(string pem)
{
    // ImportFromPem also accepts private-key PEMs. Only accept the public
    // SubjectPublicKeyInfo format so a caller cannot accidentally persist a
    // private key in the node registry.
    var normalized = pem.Trim();
    if (!normalized.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
        !normalized.EndsWith("-----END PUBLIC KEY-----", StringComparison.Ordinal) ||
        normalized.Contains("PRIVATE KEY", StringComparison.Ordinal))
    {
        return false;
    }

    try
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(normalized);
        return key.KeySize == 256;
    }
    catch (CryptographicException)
    {
        return false;
    }
}

public sealed record EnrollmentChallengeRequest(string NodeId, string PublicKeyPem);
public sealed record EnrollmentChallengeResponse(string ChallengeId, string ChallengeBase64, DateTimeOffset ExpiresAtUtc);
public sealed record EnrollmentCompleteRequest(string ChallengeId, string SignatureBase64);
public sealed record HeartbeatRequest(long TimestampUnixSeconds, string Nonce, string SignatureBase64);
public sealed record NodeOverviewResponse(
    string NodeId,
    DateTimeOffset EnrolledAtUtc,
    DateTimeOffset? LastSeenUtc,
    string Status);

public partial class Program { }
