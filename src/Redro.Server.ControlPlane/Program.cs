using System.Security.Cryptography;
using System.Text;
using Redro.Server.ControlPlane.Services;

var builder = WebApplication.CreateBuilder(args);

var databasePath = builder.Configuration["REDRO_CONTROL_PLANE_DB"]
    ?? Path.Combine(builder.Environment.ContentRootPath, "data", "redro-control-plane.db");
var enrollmentToken = builder.Configuration["REDRO_ENROLLMENT_TOKEN"];

builder.Services.AddSingleton(new NodeRepository(databasePath));
builder.Services.AddSingleton<EnrollmentChallengeStore>();

var app = builder.Build();
var repository = app.Services.GetRequiredService<NodeRepository>();
await repository.InitializeAsync();

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "REDRO Server Control Plane",
    status = "healthy",
    utc = DateTimeOffset.UtcNow
}));

app.MapPost("/api/v1/enrollment/challenge", async (
    EnrollmentChallengeRequest request,
    HttpContext context,
    EnrollmentChallengeStore challengeStore,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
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

    if (await nodeRepository.ExistsAsync(request.NodeId, cancellationToken))
    {
        return Results.Conflict(new { error = "node_already_enrolled" });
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
});

app.MapPost("/api/v1/enrollment/complete", async (
    EnrollmentCompleteRequest request,
    EnrollmentChallengeStore challengeStore,
    NodeRepository nodeRepository,
    CancellationToken cancellationToken) =>
{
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

        try
        {
            await nodeRepository.AddAsync(
                pending.NodeId,
                pending.PublicKeyPem,
                DateTimeOffset.UtcNow,
                cancellationToken);
        }
        catch (Microsoft.Data.Sqlite.SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            return Results.Conflict(new { error = "node_already_enrolled" });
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
});

app.MapGet("/api/v1/nodes", async (NodeRepository nodeRepository, CancellationToken cancellationToken) =>
{
    // This endpoint is intentionally loopback-only until the dashboard authentication
    // and administrator RBAC layer is implemented.
    return Results.Problem(
        title: "Administrator authentication is not configured",
        statusCode: StatusCodes.Status501NotImplemented);
});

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

static bool IsValidP256PublicKey(string pem)
{
    try
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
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

public partial class Program;
