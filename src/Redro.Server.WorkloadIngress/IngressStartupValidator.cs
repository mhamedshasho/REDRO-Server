using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

internal sealed class IngressStartupValidator(IConfiguration configuration, IOptionsMonitor<IngressOptions> options) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var ingress = options.CurrentValue;
        var enabledSites = ingress.Sites.Where(site => site.Enabled).ToArray();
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

        var rateLimit = configuration.GetValue("Ingress:RateLimitPerSite", 120);
        if (rateLimit is < 1 or > 10000)
        {
            throw new InvalidOperationException("Ingress:RateLimitPerSite must be between 1 and 10000.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
