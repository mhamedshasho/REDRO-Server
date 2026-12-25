using System.Text.Json;
using Redro.Server.Agent.Services;

namespace Redro.Server.Agent.Services;

public sealed class AgentWorker(
    SystemHealthCollector healthCollector,
    NodeIdentityService identityService,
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

        using var timer = new PeriodicTimer(ReportInterval);

        do
        {
            try
            {
                var snapshot = healthCollector.Collect();
                logger.LogInformation(
                    "Local health snapshot: {HealthSnapshot}",
                    JsonSerializer.Serialize(snapshot, JsonOptions));
            }
            catch (Exception exception)
            {
                // A failed telemetry cycle must not terminate the Windows service.
                logger.LogError(exception, "Health collection failed; the agent will retry");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));

        logger.LogInformation("REDRO Server Agent is stopping");
    }
}
