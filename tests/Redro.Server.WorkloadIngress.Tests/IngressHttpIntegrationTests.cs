using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

[CollectionDefinition("Ingress integration tests", DisableParallelization = true)]
public sealed class IngressIntegrationCollection { }

[Collection("Ingress integration tests")]
public sealed class IngressHttpIntegrationTests : IDisposable
{
    private const string TokenEnvironmentVariable = "REDRO_INGRESS_TEST_TOKEN";
    private const string Token = "integration-test-token-with-at-least-32-bytes";

    public IngressHttpIntegrationTests() =>
        Environment.SetEnvironmentVariable(TokenEnvironmentVariable, Token);

    [Fact]
    public async Task HealthEndpointReturnsHealthy()
    {
        using var factory = CreateFactory("PublicReadOnly");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("healthy", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnknownSiteRouteReturnsNotFound()
    {
        using var factory = CreateFactory("PublicReadOnly");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/s/missing-site");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PublicReadOnlyRejectsMutationRequestsBeforeProxying()
    {
        using var factory = CreateFactory("PublicReadOnly");
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/s/test-site", new StringContent("blocked"));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedApiRejectsMissingBearerToken()
    {
        using var factory = CreateFactory("ProtectedApi");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/s/test-site");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Fact]
    public async Task ProtectedApiRejectsIncorrectBearerToken()
    {
        using var factory = CreateFactory("ProtectedApi");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "incorrect-token");

        using var response = await client.GetAsync("/s/test-site");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedApiAcceptsValidBearerTokenAndAttemptsUpstreamRequest()
    {
        using var factory = CreateFactory("ProtectedApi");
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.GetAsync("/s/test-site");

        // The test upstream is intentionally not running. A 502 proves the request
        // passed route, method, and authentication checks and reached the proxy.
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedApiForwardsRequestAndDoesNotLeakIngressToken()
    {
        var upstreamBuilder = WebApplication.CreateBuilder();
        upstreamBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var upstream = upstreamBuilder.Build();
        upstream.MapGet("/ping", (HttpContext context) => Results.Json(new
        {
            authorization = context.Request.Headers.Authorization.ToString(),
            path = context.Request.Path.Value
        }));
        await upstream.StartAsync();

        var addresses = upstream.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!;
        var upstreamAddress = addresses.Addresses.Single();

        using var factory = CreateFactory("ProtectedApi", upstreamAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);

        using var response = await client.GetAsync("/s/test-site/ping");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("", document.RootElement.GetProperty("authorization").GetString());
        Assert.Equal("/ping", document.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public async Task ProtectedApiForwardsPostBodyAndContentTypeWithoutLeakingIngressToken()
    {
        var upstreamBuilder = WebApplication.CreateBuilder();
        upstreamBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var upstream = upstreamBuilder.Build();
        upstream.MapPost("/submit", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            return Results.Json(new
            {
                authorization = context.Request.Headers.Authorization.ToString(),
                contentType = context.Request.ContentType,
                body = await reader.ReadToEndAsync()
            });
        });
        await upstream.StartAsync();

        var addresses = upstream.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!;
        var upstreamAddress = addresses.Addresses.Single();

        using var factory = CreateFactory("ProtectedApi", upstreamAddress);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        using var content = new StringContent("""{"message":"hello"}""", System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/s/test-site/submit", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("", document.RootElement.GetProperty("authorization").GetString());
        Assert.Equal("application/json; charset=utf-8", document.RootElement.GetProperty("contentType").GetString());
        Assert.Equal("""{"message":"hello"}""", document.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public void StartupRejectsEnabledSiteWithNonLoopbackUpstream()
    {
        using var factory = CreateConfiguredFactory(new Dictionary<string, string?>
        {
            ["Ingress:Sites:0:Slug"] = "unsafe-site",
            ["Ingress:Sites:0:UpstreamBaseUrl"] = "http://192.168.1.10:3000",
            ["Ingress:Sites:0:Enabled"] = "true",
            ["Ingress:Sites:0:AccessMode"] = "PublicReadOnly"
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public void StartupRejectsDuplicateEnabledSiteSlugs()
    {
        using var factory = CreateConfiguredFactory(new Dictionary<string, string?>
        {
            ["Ingress:Sites:0:Slug"] = "duplicate-site",
            ["Ingress:Sites:0:UpstreamBaseUrl"] = "http://127.0.0.1:3000",
            ["Ingress:Sites:0:Enabled"] = "true",
            ["Ingress:Sites:0:AccessMode"] = "PublicReadOnly",
            ["Ingress:Sites:1:Slug"] = "duplicate-site",
            ["Ingress:Sites:1:UpstreamBaseUrl"] = "http://127.0.0.1:3001",
            ["Ingress:Sites:1:Enabled"] = "true",
            ["Ingress:Sites:1:AccessMode"] = "PublicReadOnly"
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public void StartupRejectsOutOfRangeRateLimit()
    {
        using var factory = CreateConfiguredFactory(new Dictionary<string, string?>
        {
            ["Ingress:RateLimitPerSite"] = "0"
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task RateLimitIsIsolatedPerConfiguredSite()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Ingress:RateLimitPerSite"] = "1",
                    ["Ingress:Sites:0:Slug"] = "first-site",
                    ["Ingress:Sites:0:UpstreamBaseUrl"] = "http://127.0.0.1:65534",
                    ["Ingress:Sites:0:Enabled"] = "true",
                    ["Ingress:Sites:0:AccessMode"] = "PublicReadOnly",
                    ["Ingress:Sites:1:Slug"] = "second-site",
                    ["Ingress:Sites:1:UpstreamBaseUrl"] = "http://127.0.0.1:65534",
                    ["Ingress:Sites:1:Enabled"] = "true",
                    ["Ingress:Sites:1:AccessMode"] = "PublicReadOnly"
                })));
        using var client = factory.CreateClient();

        using var firstRequest = await client.GetAsync("/s/first-site");
        using var limitedRequest = await client.GetAsync("/s/first-site");
        using var secondSiteRequest = await client.GetAsync("/s/second-site");

        Assert.Equal(HttpStatusCode.BadGateway, firstRequest.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limitedRequest.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, secondSiteRequest.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateConfiguredFactory(Dictionary<string, string?> values) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(values)));

    private static WebApplicationFactory<Program> CreateFactory(string accessMode, string upstreamBaseUrl = "http://127.0.0.1:65534") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Ingress:Sites:0:Slug"] = "test-site",
                    ["Ingress:Sites:0:UpstreamBaseUrl"] = upstreamBaseUrl,
                    ["Ingress:Sites:0:Enabled"] = "true",
                    ["Ingress:Sites:0:AccessMode"] = accessMode,
                    ["Ingress:Sites:0:AccessTokenEnvironmentVariable"] = TokenEnvironmentVariable
                })));

    public void Dispose() =>
        Environment.SetEnvironmentVariable(TokenEnvironmentVariable, null);
}
