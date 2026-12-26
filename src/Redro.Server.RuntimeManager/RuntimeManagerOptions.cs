namespace Redro.Server.RuntimeManager;

public sealed class RuntimeManagerOptions
{
    public const string SectionName = "RuntimeManager";

    public string DistributionName { get; set; } = "REDRO-Server";
    public int ProbeIntervalSeconds { get; set; } = 30;
    public int CommandTimeoutSeconds { get; set; } = 20;
}
