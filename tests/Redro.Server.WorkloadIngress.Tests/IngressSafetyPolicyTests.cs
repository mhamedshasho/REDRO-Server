using Xunit;

public sealed class IngressSafetyPolicyTests
{
    [Theory]
    [InlineData("site")]
    [InlineData("our-website-khalil")]
    [InlineData("a1")]
    public void AcceptsValidSlugs(string slug) =>
        Assert.True(IngressSafetyPolicy.IsValidSlug(slug));

    [Theory]
    [InlineData("")]
    [InlineData("-site")]
    [InlineData("site-")]
    [InlineData("UPPERCASE")]
    [InlineData("two words")]
    [InlineData("site_name")]
    [InlineData("../admin")]
    [InlineData("a")]
    public void RejectsInvalidSlugs(string slug) =>
        Assert.False(IngressSafetyPolicy.IsValidSlug(slug));

    [Theory]
    [InlineData("http://127.0.0.1:3000")]
    [InlineData("http://[::1]:8080")]
    public void AcceptsOnlyLoopbackIpUpstreams(string value)
    {
        Assert.True(IngressSafetyPolicy.TryGetSafeUpstream(value, out var uri));
        Assert.True(System.Net.IPAddress.IsLoopback(System.Net.IPAddress.Parse(uri.Host.Trim('[', ']'))));
    }

    [Theory]
    [InlineData("http://192.168.1.10:3000")]
    [InlineData("http://example.com:3000")]
    [InlineData("https://127.0.0.1:3000")]
    [InlineData("http://127.0.0.1:80")]
    [InlineData("http://127.0.0.1:3000/admin")]
    [InlineData("http://user:pass@127.0.0.1:3000")]
    [InlineData("http://127.0.0.1:3000?mode=unsafe")]
    [InlineData("http://127.0.0.1:3000#fragment")]
    public void RejectsUnsafeUpstreams(string value) =>
        Assert.False(IngressSafetyPolicy.TryGetSafeUpstream(value, out _));
}
