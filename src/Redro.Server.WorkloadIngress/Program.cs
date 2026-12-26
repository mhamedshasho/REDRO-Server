using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

var listenUrl = builder.Configuration["Ingress:ListenUrl"] ?? "http://127.0.0.1:5088";
if (!Uri.TryCreate(listenUrl, UriKind.Absolute, out var listenUri) ||
    listenUri.Scheme != Uri.UriSchemeHttp ||
    !IPAddress.TryParse(listenUri.Host, out var listenAddress) ||
    !IPAddress.IsLoopback(listenAddress))
{
    throw new InvalidOperationException(
        "Workload Ingress must listen on an explicit loopback IP over HTTP. Public binding is not supported.");
}

builder.WebHost.UseUrls(listenUri.ToString().TrimEnd('/'));
builder.Services.Configure<IngressOptions>(builder.Configuration.GetSection("Ingress"));
var configuredIngress = builder.Configuration.GetSection("Ingress").Get<IngressOptions>() ?? new IngressOptions();
var enabledSites = configuredIngress.Sites.Where(site => site.Enabled).ToArray();
var duplicateSlug = enabledSites
    .GroupBy(site => site.Slug, StringComparer.Ordinal)
    .FirstOrDefault(group => group.Count() > 1);
if (duplicateSlug is not null)
{
    throw new InvalidOperationException($"Enabled site slug '{duplicateSlug.Key}' is configured more than once.");
}

foreach (var site in enabledSites)
{
    if (!IngressSafetyPolicy.IsValidSlug(site.Slug) ||
        !IngressAccessPolicy.IsSupportedMode(site.AccessMode))
    {
        throw new InvalidOperationException($"Enabled site '{site.Slug}' has an invalid slug or access mode.");
    }

    if (!IngressSafetyPolicy.TryGetSafeUpstream(site.UpstreamBaseUrl, out _))
    {
        throw new InvalidOperationException(
            $"Enabled site '{site.Slug}' must use an HTTP loopback upstream IP and a port between 1024 and 65535.");
    }

    if (string.Equals(site.AccessMode, IngressAccessPolicy.ProtectedApi, StringComparison.Ordinal))
    {
        var variableName = site.AccessTokenEnvironmentVariable;
        var token = string.IsNullOrWhiteSpace(variableName) ? null : Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrEmpty(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                $"Enabled protected site '{site.Slug}' requires an environment token of at least 32 UTF-8 bytes.");
        }
    }
}

var configuredRateLimit = builder.Configuration.GetValue("Ingress:RateLimitPerSite", 120);
if (configuredRateLimit is < 1 or > 10000)
{
    throw new InvalidOperationException("Ingress:RateLimitPerSite must be between 1 and 10000.");
}

var perSiteLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
{
    // Read options from the active request scope. This also keeps the limiter
    // aligned with configuration providers applied before the host is built.
    var currentSites = context.RequestServices
        .GetRequiredService<IOptionsMonitor<IngressOptions>>()
        .CurrentValue.Sites;
    var currentSiteSlugs = currentSites
        .Where(site => site.Enabled)
        .Select(site => site.Slug)
        .ToHashSet(StringComparer.Ordinal);
    var currentLimit = context.RequestServices
        .GetRequiredService<IConfiguration>()
        .GetValue("Ingress:RateLimitPerSite", 120);
    if (currentLimit is < 1 or > 10000)
    {
        throw new InvalidOperationException("Ingress:RateLimitPerSite must be between 1 and 10000.");
    }

    var partitionKey = IngressRateLimitPolicy.GetPartitionKey(
        context.Request.Path.Value,
        currentSiteSlugs);
    return RateLimitPartition.GetFixedWindowLimiter(
        partitionKey,
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = currentLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
});
builder.Services.AddHttpClient("workload-upstream", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    AutomaticDecompression = DecompressionMethods.None,
    ConnectTimeout = TimeSpan.FromSeconds(5),
    PooledConnectionLifetime = TimeSpan.FromMinutes(2)
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    var startedAt = Stopwatch.GetTimestamp();
    try
    {
        await next();
    }
    finally
    {
        var currentSiteSlugs = context.RequestServices
            .GetRequiredService<IOptionsMonitor<IngressOptions>>()
            .CurrentValue.Sites
            .Where(site => site.Enabled)
            .Select(site => site.Slug)
            .ToHashSet(StringComparer.Ordinal);
        var siteKey = IngressRateLimitPolicy.GetPartitionKey(context.Request.Path.Value, currentSiteSlugs);
        app.Logger.LogInformation(
            "Ingress request completed: Site={SiteKey} Method={Method} StatusCode={StatusCode} ElapsedMs={ElapsedMs}",
            siteKey,
            context.Request.Method,
            context.Response.StatusCode,
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
    }
});

app.UseRouting();
app.Use(async (context, next) =>
{
    using var lease = await perSiteLimiter.AcquireAsync(context, 1, context.RequestAborted);
    if (!lease.IsAcquired)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(
            new { error = "ingress_rate_limit_exceeded" },
            context.RequestAborted);
        return;
    }

    await next();
});

app.Use(async (context, next) =>
{
    const long maxBodyBytes = 25 * 1024 * 1024;
    var bodySize = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (bodySize is { IsReadOnly: false })
    {
        bodySize.MaxRequestBodySize = maxBodyBytes;
    }

    if (context.Request.ContentLength > maxBodyBytes)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Cache-Control"] = "no-store";
    await next();
});

app.MapGet("/healthz", () => Results.Ok(new
{
    service = "REDRO Workload Ingress",
    status = "healthy",
    utc = DateTimeOffset.UtcNow
}));

app.Map("/{**catchAll}", async (
    HttpContext context,
    IHttpClientFactory clients,
    IOptionsMonitor<IngressOptions> options,
    ILoggerFactory loggerFactory) =>
{
    var logger = loggerFactory.CreateLogger("REDRO.WorkloadIngress");
    var segments = context.Request.Path.Value?
        .Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];

    if (segments.Length < 2 || !string.Equals(segments[0], "s", StringComparison.Ordinal))
    {
        return Results.NotFound(new { error = "site_route_not_found" });
    }

    var slug = segments[1];
    if (!IngressSafetyPolicy.IsValidSlug(slug))
    {
        return Results.NotFound(new { error = "site_route_not_found" });
    }

    var site = options.CurrentValue.Sites.FirstOrDefault(item =>
        item.Enabled && string.Equals(item.Slug, slug, StringComparison.Ordinal));
    if (site is null || !IngressSafetyPolicy.TryGetSafeUpstream(site.UpstreamBaseUrl, out var upstreamBase))
    {
        return Results.NotFound(new { error = "site_not_found_or_disabled" });
    }

    if (!IngressAccessPolicy.IsMethodAllowed(site.AccessMode, context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers["Allow"] = site.AccessMode == IngressAccessPolicy.PublicReadOnly
            ? "GET, HEAD, OPTIONS"
            : "GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS";
        return Results.Empty;
    }

    var expectedToken = site.AccessMode == IngressAccessPolicy.ProtectedApi
        ? Environment.GetEnvironmentVariable(site.AccessTokenEnvironmentVariable)
        : null;
    if (!IngressAccessPolicy.IsAuthorized(site.AccessMode, context.Request.Headers.Authorization, expectedToken))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (site.AccessMode == IngressAccessPolicy.ProtectedApi)
        {
            context.Response.Headers["WWW-Authenticate"] = "Bearer";
        }
        return Results.Empty;
    }

    var relativePath = string.Join('/', segments.Skip(2));
    if (relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Any(part => part is "." or ".." || part.Contains('\\')))
    {
        return Results.BadRequest(new { error = "invalid_path" });
    }

    var targetUri = new Uri(upstreamBase, relativePath + context.Request.QueryString);
    if (!string.Equals(targetUri.Host, upstreamBase.Host, StringComparison.OrdinalIgnoreCase) ||
        targetUri.Port != upstreamBase.Port ||
        targetUri.Scheme != Uri.UriSchemeHttp)
    {
        return Results.BadRequest(new { error = "invalid_upstream_path" });
    }

    using var outbound = new HttpRequestMessage(new HttpMethod(context.Request.Method), targetUri);
    if (context.Request.ContentLength is > 0 ||
        context.Request.Headers.ContainsKey("Transfer-Encoding"))
    {
        outbound.Content = new StreamContent(context.Request.Body);
        CopyContentHeaders(context.Request.Headers, outbound.Content.Headers);
    }

    CopyRequestHeaders(context.Request.Headers, outbound.Headers,
        stripAuthorization: site.AccessMode == IngressAccessPolicy.ProtectedApi);

    try
    {
        using var response = await clients.CreateClient("workload-upstream")
            .SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);

        context.Response.StatusCode = (int)response.StatusCode;
        CopyResponseHeaders(response.Headers, context.Response.Headers);

        if (response.Headers.Location is { IsAbsoluteUri: true } location &&
            string.Equals(location.Host, upstreamBase.Host, StringComparison.OrdinalIgnoreCase) &&
            location.Port == upstreamBase.Port)
        {
            context.Response.Headers["Location"] = $"/s/{slug}{location.PathAndQuery}";
        }

        if (response.Content is not null)
        {
            CopyResponseHeaders(response.Content.Headers, context.Response.Headers);
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // The client disconnected; no response should be attempted.
    }
    catch (HttpRequestException exception)
    {
        logger.LogWarning(exception, "Configured workload upstream is unavailable for site {SiteSlug}", slug);
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            await context.Response.WriteAsJsonAsync(new { error = "site_upstream_unavailable" });
        }
    }
    catch (OperationCanceledException)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
            await context.Response.WriteAsJsonAsync(new { error = "site_upstream_timeout" });
        }
    }

    return Results.Empty;
});

app.Run();


static HashSet<string> GetRequestConnectionTokens(IHeaderDictionary headers) =>
    headers.TryGetValue("Connection", out var values)
        ? values.SelectMany(value => (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Select(value => value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

static HashSet<string> GetResponseConnectionTokens(System.Net.Http.Headers.HttpHeaders headers) =>
    headers.TryGetValues("Connection", out var values)
        ? values.SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Select(value => value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

static bool IsUntrustedForwardingHeader(string name) =>
    name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
    name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("X-Real-IP", StringComparison.OrdinalIgnoreCase);

static bool IsHopByHop(string name, HashSet<string> connectionTokens) =>
    connectionTokens.Contains(name) ||
    name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("TE", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Trailer", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase);

static void CopyRequestHeaders(
    IHeaderDictionary source,
    System.Net.Http.Headers.HttpRequestHeaders destination,
    bool stripAuthorization)
{
    var connectionTokens = GetRequestConnectionTokens(source);
    foreach (var header in source)
    {
        if (IsHopByHop(header.Key, connectionTokens) ||
            IsUntrustedForwardingHeader(header.Key) ||
            header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
            header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
            (stripAuthorization && header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
        {
            continue;
        }

        destination.TryAddWithoutValidation(header.Key, header.Value.ToArray());
    }
}

static void CopyContentHeaders(
    IHeaderDictionary source,
    System.Net.Http.Headers.HttpContentHeaders destination)
{
    var connectionTokens = GetRequestConnectionTokens(source);
    foreach (var header in source)
    {
        if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
            IsHopByHop(header.Key, connectionTokens) ||
            IsUntrustedForwardingHeader(header.Key))
        {
            continue;
        }

        destination.TryAddWithoutValidation(header.Key, header.Value.ToArray());
    }
}

static void CopyResponseHeaders(
    System.Net.Http.Headers.HttpHeaders source,
    IHeaderDictionary destination)
{
    var connectionTokens = GetResponseConnectionTokens(source);
    foreach (var header in source)
    {
        if (IsHopByHop(header.Key, connectionTokens) ||
            header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        destination[header.Key] = header.Value.ToArray();
    }
}

sealed class IngressOptions
{
    public string ListenUrl { get; set; } = "http://127.0.0.1:5088";
    public List<IngressSite> Sites { get; set; } = [];
}

sealed class IngressSite
{
    public string Slug { get; set; } = string.Empty;
    public string UpstreamBaseUrl { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string AccessMode { get; set; } = IngressAccessPolicy.PublicReadOnly;
    public string AccessTokenEnvironmentVariable { get; set; } = string.Empty;
}

public partial class Program { }
