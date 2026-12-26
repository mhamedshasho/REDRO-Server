using Xunit;

public sealed class IngressAccessPolicyTests
{
    private const string Token = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void SupportsOnlyExplicitAccessModes()
    {
        Assert.True(IngressAccessPolicy.IsSupportedMode("PublicReadOnly"));
        Assert.True(IngressAccessPolicy.IsSupportedMode("ProtectedApi"));
        Assert.False(IngressAccessPolicy.IsSupportedMode("Public"));
        Assert.False(IngressAccessPolicy.IsSupportedMode(null));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public void PublicReadOnlyAllowsSafeMethods(string method) =>
        Assert.True(IngressAccessPolicy.IsMethodAllowed(IngressAccessPolicy.PublicReadOnly, method));

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public void PublicReadOnlyRejectsMutationMethods(string method) =>
        Assert.False(IngressAccessPolicy.IsMethodAllowed(IngressAccessPolicy.PublicReadOnly, method));

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    public void ProtectedApiAllowsSupportedApiMethods(string method) =>
        Assert.True(IngressAccessPolicy.IsMethodAllowed(IngressAccessPolicy.ProtectedApi, method));

    [Fact]
    public void PublicReadOnlyDoesNotRequireBearerToken() =>
        Assert.True(IngressAccessPolicy.IsAuthorized(IngressAccessPolicy.PublicReadOnly, null, null));

    [Fact]
    public void ProtectedApiRequiresCorrectBearerToken()
    {
        Assert.True(IngressAccessPolicy.IsAuthorized(IngressAccessPolicy.ProtectedApi, $"Bearer {Token}", Token));
        Assert.False(IngressAccessPolicy.IsAuthorized(IngressAccessPolicy.ProtectedApi, null, Token));
        Assert.False(IngressAccessPolicy.IsAuthorized(IngressAccessPolicy.ProtectedApi, "Bearer wrong-token", Token));
        Assert.False(IngressAccessPolicy.IsAuthorized(IngressAccessPolicy.ProtectedApi, $"Basic {Token}", Token));
    }

    [Fact]
    public void UnknownModeNeverAuthorizes() =>
        Assert.False(IngressAccessPolicy.IsAuthorized("Unknown", null, Token));
}
