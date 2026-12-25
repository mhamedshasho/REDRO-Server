using Xunit;

public sealed class IngressRateLimitPolicyTests
{
    private static readonly IReadOnlySet<string> ConfiguredSites =
        new HashSet<string>(["public-site", "private-api"], StringComparer.Ordinal);

    [Theory]
    [InlineData("/s/public-site", "public-site")]
    [InlineData("/s/private-api/users", "private-api")]
    public void ConfiguredSitesReceiveTheirOwnPartition(string path, string expected) =>
        Assert.Equal(expected, IngressRateLimitPolicy.GetPartitionKey(path, ConfiguredSites));

    [Theory]
    [InlineData("/healthz")]
    [InlineData("/s/unknown-site")]
    [InlineData("/s/Public-site")]
    [InlineData("/other/path")]
    [InlineData("/")]
    public void UnknownAndSystemRoutesShareBoundedPartition(string path) =>
        Assert.Equal(IngressRateLimitPolicy.SystemPartition,
            IngressRateLimitPolicy.GetPartitionKey(path, ConfiguredSites));
}
