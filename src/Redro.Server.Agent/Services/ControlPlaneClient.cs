using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Redro.Server.Agent.Services;

public sealed class ControlPlaneClient(
    IHttpClientFactory httpClientFactory,
    NodeIdentityService identityService,
    IConfiguration configuration,
    ILogger<ControlPlaneClient> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string? baseUrl = configuration["REDRO_CONTROL_PLANE_URL"]?.TrimEnd('/');
    private readonly string? enrollmentToken = configuration["REDRO_ENROLLMENT_TOKEN"];

    public bool IsConfigured =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps;

    private bool CanEnroll =>
        IsConfigured &&
        !string.IsNullOrWhiteSpace(enrollmentToken) &&
        enrollmentToken.Length >= 32;

    public async Task<bool> EnrollAsync(CancellationToken cancellationToken)
    {
        if (!CanEnroll)
        {
            logger.LogWarning("Enrollment is not configured. Set a valid REDRO_CONTROL_PLANE_URL and REDRO_ENROLLMENT_TOKEN.");
            return false;
        }

        var identity = identityService.GetIdentity();
        var client = httpClientFactory.CreateClient(nameof(ControlPlaneClient));
        using var challengeRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/enrollment/challenge")
        {
            Content = JsonContent.Create(new
            {
                nodeId = identity.NodeId,
                publicKeyPem = identity.PublicKeyPem
            }, options: JsonOptions)
        };
        challengeRequest.Headers.Add("X-REDRO-Enrollment-Token", enrollmentToken);

        using var challengeResponse = await client.SendAsync(challengeRequest, cancellationToken);
        if (!challengeResponse.IsSuccessStatusCode)
        {
            logger.LogWarning("Device enrollment challenge failed with HTTP {StatusCode}", (int)challengeResponse.StatusCode);
            return false;
        }

        var challenge = await challengeResponse.Content.ReadFromJsonAsync<EnrollmentChallengeResponse>(
            JsonOptions, cancellationToken);
        if (challenge is null ||
            string.IsNullOrWhiteSpace(challenge.ChallengeId) ||
            challenge.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            logger.LogWarning("Control plane returned an invalid or expired enrollment challenge");
            return false;
        }

        byte[] challengeBytes;
        try
        {
            challengeBytes = Convert.FromBase64String(challenge.ChallengeBase64);
        }
        catch (FormatException)
        {
            logger.LogWarning("Control plane returned malformed challenge data");
            return false;
        }

        if (challengeBytes.Length != 32)
        {
            CryptographicOperations.ZeroMemory(challengeBytes);
            logger.LogWarning("Control plane challenge did not contain 256 bits");
            return false;
        }

        var signature = identityService.SignChallenge(challengeBytes);
        CryptographicOperations.ZeroMemory(challengeBytes);

        using var completeRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/v1/enrollment/complete")
        {
            Content = JsonContent.Create(new
            {
                challengeId = challenge.ChallengeId,
                signatureBase64 = Convert.ToBase64String(signature)
            }, options: JsonOptions)
        };
        CryptographicOperations.ZeroMemory(signature);

        using var completeResponse = await client.SendAsync(completeRequest, cancellationToken);
        if (!completeResponse.IsSuccessStatusCode)
        {
            logger.LogWarning("Device enrollment proof failed with HTTP {StatusCode}", (int)completeResponse.StatusCode);
            return false;
        }

        logger.LogInformation("Node {NodeId} enrolled with the REDRO control plane", identity.NodeId);
        return true;
    }

    public async Task<bool> SendHeartbeatAsync(Redro.Server.Agent.Models.HealthSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return false;
        }

        var identity = identityService.GetIdentity();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var telemetry = new TelemetrySnapshot(
            snapshot.CapturedAtUtc,
            snapshot.MachineName,
            snapshot.OperatingSystem,
            snapshot.OperatingSystemVersion,
            snapshot.AgentVersion,
            (long)Math.Max(0, snapshot.Uptime.TotalSeconds),
            snapshot.IsElevated,
            snapshot.CpuUsagePercent,
            snapshot.MemoryUsagePercent,
            snapshot.TotalMemoryBytes,
            snapshot.AvailableMemoryBytes,
            snapshot.Disks.Select(disk => new DiskTelemetry(
                disk.Name, disk.Format, disk.TotalBytes, disk.AvailableBytes)).ToArray(),
            snapshot.Networks.Select(network => new NetworkTelemetry(
                network.Name,
                network.NetworkInterfaceType,
                network.IsOperational,
                network.SpeedBitsPerSecond,
                network.BytesReceived,
                network.BytesSent)).ToArray());

        var telemetryJson = JsonSerializer.SerializeToUtf8Bytes(telemetry, JsonOptions);
        var telemetryHash = Convert.ToHexString(SHA256.HashData(telemetryJson));
        CryptographicOperations.ZeroMemory(telemetryJson);
        var payload = Encoding.UTF8.GetBytes($"{identity.NodeId}|{timestamp}|{nonce}|{telemetryHash}");
        var signature = identityService.SignChallenge(payload);
        CryptographicOperations.ZeroMemory(payload);

        try
        {
            var client = httpClientFactory.CreateClient(nameof(ControlPlaneClient));
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{baseUrl}/api/v1/nodes/{identity.NodeId}/heartbeat")
            {
                Content = JsonContent.Create(new
                {
                    timestampUnixSeconds = timestamp,
                    nonce,
                    telemetry,
                    signatureBase64 = Convert.ToBase64String(signature)
                }, options: JsonOptions)
            };

            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Node heartbeat failed with HTTP {StatusCode}", (int)response.StatusCode);
                return false;
            }

            logger.LogDebug("Node heartbeat accepted by the control plane");
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signature);
        }
    }

    private sealed record EnrollmentChallengeResponse(
        string ChallengeId,
        string ChallengeBase64,
        DateTimeOffset ExpiresAtUtc);

    private sealed record TelemetrySnapshot(
        DateTimeOffset CapturedAtUtc,
        string MachineName,
        string OperatingSystem,
        string OperatingSystemVersion,
        string AgentVersion,
        long UptimeSeconds,
        bool IsElevated,
        double? CpuUsagePercent,
        double? MemoryUsagePercent,
        long? TotalMemoryBytes,
        long? AvailableMemoryBytes,
        IReadOnlyList<DiskTelemetry> Disks,
        IReadOnlyList<NetworkTelemetry> Networks);

    private sealed record DiskTelemetry(string Name, string Format, long TotalBytes, long AvailableBytes);

    private sealed record NetworkTelemetry(
        string Name,
        string NetworkInterfaceType,
        bool IsOperational,
        long SpeedBitsPerSecond,
        long BytesReceived,
        long BytesSent);
}
