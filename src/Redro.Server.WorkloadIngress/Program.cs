using System.Net;
using System.Text.RegularExpressions;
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

    // Public workload routes have one explicit namespace. The admin Control
    // Plane, databases, and arbitrary local ports are never routable here.
    if (segments.Length < 2 || !string.Equals(segments[0], "s", StringComparison.Ordinal))
    {
        return Results.NotFound(new { error = "site_route_not_found" });
    }

    var slug = segments[1];
    if (!Regex.IsMatch(slug, "^[a-z0-9](?:[a-z0-9-]{0,46}[a-z0-9])?$"))
    {
        return Results.NotFound(new { error = "site_route_not_found" });
    }

    var site = options.CurrentValue.Sites.FirstOrDefault(item =>
        item.Enabled && string.Equals(item.Slug, slug, StringComparison.Ordinal));
    if (site is null || !TryGetSafeUpstream(site.UpstreamBaseUrl, out var upstreamBase))
    {
        return Results.NotFound(new { error = "site_not_found_or_disabled" });
    }

    var relativePath = string.Join('/', segments.Skip(2));
    if (relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Any(part => part is "." or ".." || part.Contains('\')))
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

    using var outbound = new HttpRequestMessage(
        new HttpMethod(context.Request.Method),
        targetUri);

    if (context.Request.ContentLength is > 0 ||
        context.Request.Headers.ContainsKey("Transfer-Encoding"))
    {
        outbound.Content = new StreamContent(context.Request.Body);
        CopyContentHeaders(context.Request.Headers, outbound.Content.Headers);
    }

    CopyRequestHeaders(context.Request.Headers, outbound.Headers);

    try
    {
        using var response = await clients.CreateClient("workload-upstream")
            .SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);

        context.Response.StatusCode = (int)response.StatusCode;
        CopyResponseHeaders(response.Headers, context.Response.Headers);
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

static bool TryGetSafeUpstream(string? value, out Uri upstream)
{
    upstream = null!;
    if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
        candidate.Scheme != Uri.UriSchemeHttp ||
        !IPAddress.TryParse(candidate.Host, out var address) ||
        !IPAddress.IsLoopback(address) ||
        candidate.Port is < 1024 or > 65535 ||
        candidate.UserInfo.Length != 0 ||
        candidate.Query.Length != 0 ||
        candidate.Fragment.Length != 0 ||
        candidate.AbsolutePath != "/")
    {
        return false;
    }

    upstream = candidate;
    return true;
}

static void CopyRequestHeaders(
    IHeaderDictionary source,
    System.Net.Http.Headers.HttpRequestHeaders destination)
{
    foreach (var header in source)
    {
        if (IsHopByHop(header.Key) ||
            header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
            header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
            header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        if (!destination.TryAddWithoutValidation(header.Key, header.Value.ToArray()))
        {
            // Headers that are valid only as content headers are copied below.
        }
    }
}

static void CopyContentHeaders(
    IHeaderDictionary source,
    System.Net.Http.Headers.HttpContentHeaders destination)
{
    foreach (var header in source)
    {
        if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
            header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
            IsHopByHop(header.Key))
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
    foreach (var header in source)
    {
        if (IsHopByHop(header.Key) ||
            header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        destination[header.Key] = header.Value.ToArray();
    }
}

static bool IsHopByHop(string name) =>
    name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("TE", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Trailer", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
    name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase);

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
}
