using System.Text.Json;

namespace Redro.Server.Agent.Services;

public sealed class AgentWorker(
    SystemHealthCollector healthCollector,
    NodeIdentityService identityService,
    ControlPlaneClient controlPlaneClient,
    ILogger<AgentWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var identity = identityService.GetIdentity();
        logger.LogInformation(
            "REDRO Server Agent started on {MachineName} with node identity {NodeId}",
            Environment.MachineName,
            identity.NodeId);

        var enrolled = false;
        using var timer = new PeriodicTimer(ReportInterval);

        do
        {
            try
            {
                var snapshot = healthCollector.Collect();
                logger.LogInformation(
                    "Local health snapshot: {HealthSnapshot}",
                    JsonSerializer.Serialize(snapshot, JsonOptions));

                if (controlPlaneClient.IsConfigured)
                {
                    if (!enrolled)
                    {
                        // Existing nodes authenticate with their private key first.
                        // The bootstrap token is needed only for initial enrollment.
                        enrolled = await controlPlaneClient.SendHeartbeatAsync(stoppingToken);
                        if (!enrolled)
                        {
                            enrolled = await controlPlaneClient.EnrollAsync(stoppingToken);
                            if (enrolled)
                            {
                                enrolled = await controlPlaneClient.SendHeartbeatAsync(stoppingToken);
                            }
                        }
                    }
                    else
                    {
                        enrolled = await controlPlaneClient.SendHeartbeatAsync(stoppingToken);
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
