public static class IngressRateLimitPolicy
{
    public const string SystemPartition = "__system";

    public static string GetPartitionKey(string? requestPath, IReadOnlySet<string> configuredSiteSlugs)
    {
        var segments = requestPath?
            .Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];

        if (segments.Length >= 2 &&
            string.Equals(segments[0], "s", StringComparison.Ordinal) &&
            configuredSiteSlugs.Contains(segments[1]))
        {
            return segments[1];
        }

        return SystemPartition;
    }
}
