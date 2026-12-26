using Microsoft.Extensions.Options;

namespace Redro.Server.RuntimeManager;

public sealed class RuntimeManagerWorker(
    WslRuntimeManager runtimeManager,
    IOptions<RuntimeManagerOptions> options,
    ILogger<RuntimeManagerWorker> logger) : BackgroundService
{
    private readonly TimeSpan _probeInterval =
        TimeSpan.FromSeconds(Math.Clamp(options.Value.ProbeIntervalSeconds, 10, 300));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "REDRO Runtime Manager started. WSL lifecycle checks will run every {IntervalSeconds} seconds.",
            _probeInterval.TotalSeconds);

        // The Windows Service starts at boot. The first probe is immediate;
        // subsequent probes provide health visibility without stopping WSL
        // or customer workloads when this manager is restarted.
        while (!stoppingToken.IsCancellationRequested)
        {
            RuntimeProbeResult result = await runtimeManager.ProbeAsync(stoppingToken);

            if (result.State == RuntimeState.Ready)
            {
                logger.LogInformation("Managed runtime state: {State}. {Detail}", result.State, result.Detail);
            }
            else
            {
                logger.LogWarning("Managed runtime state: {State}. {Detail}", result.State, result.Detail);
            }

            try
            {
                await Task.Delay(_probeInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation("REDRO Runtime Manager is stopping. Customer workloads are not stopped by this service.");
    }
}
