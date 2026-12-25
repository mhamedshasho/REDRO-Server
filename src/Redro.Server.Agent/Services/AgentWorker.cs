using System.Text.Json;

namespace Redro.Server.Agent.Services;

public sealed class AgentWorker(
    SystemHealthCollector healthCollector,
    NodeIdentityService identityService,
    ControlPlaneClient controlPlaneClient,
    ILogger<AgentWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var identity = identityService.GetIdentity();
        logger.LogInformation(
            "REDRO Server Agent started on {MachineName} with node identity {NodeId}",
            Environment.MachineName,
            identity.NodeId);

        var enrolled = false;
        var consecutiveFailures = 0;
        var nextControlPlaneAttemptUtc = DateTimeOffset.MinValue;

        using var timer = new PeriodicTimer(ReportInterval);

        do
        {
            try
            {
                var snapshot = healthCollector.Collect();
                logger.LogInformation(
                    "Local health snapshot: {HealthSnapshot}",
                    JsonSerializer.Serialize(snapshot, JsonOptions));

                // Local monitoring remains on its fixed cadence even while the
                // control plane is unreachable and network retries are backed off.
                if (controlPlaneClient.IsConfigured &&
                    DateTimeOffset.UtcNow >= nextControlPlaneAttemptUtc)
                {
                    var connected = await controlPlaneClient.SendHeartbeatAsync(snapshot, stoppingToken);

                    if (!connected && !enrolled)
                    {
                        // Only an unregistered node needs the bootstrap enrollment flow.
                        connected = await controlPlaneClient.EnrollAsync(stoppingToken);
                        if (connected)
                        {
                            connected = await controlPlaneClient.SendHeartbeatAsync(snapshot, stoppingToken);
                        }
                    }

                    if (connected)
                    {
                        enrolled = true;
                        consecutiveFailures = 0;
                        nextControlPlaneAttemptUtc = DateTimeOffset.MinValue;
                    }
                    else
                    {
                        consecutiveFailures = Math.Min(consecutiveFailures + 1, 16);
                        var exponent = Math.Min(consecutiveFailures - 1, 4);
                        var baseDelaySeconds = Math.Min(
                            ReportInterval.TotalSeconds * Math.Pow(2, exponent),
                            MaximumRetryDelay.TotalSeconds);

                        // Apply bounded jitter so many nodes do not reconnect simultaneously.
                        var jitterFactor = 0.8 + (Random.Shared.NextDouble() * 0.4);
                        var retryDelay = TimeSpan.FromSeconds(baseDelaySeconds * jitterFactor);
                        nextControlPlaneAttemptUtc = DateTimeOffset.UtcNow + retryDelay;

                        logger.LogWarning(
                            "Control plane unavailable; next connection attempt is scheduled in {RetryDelaySeconds:F0} seconds",
                            retryDelay.TotalSeconds);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // A failed telemetry or network cycle must not terminate the Windows service.
                logger.LogError(exception, "Agent cycle failed; the service will retry");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));

        logger.LogInformation("REDRO Server Agent is stopping");
    }
}
