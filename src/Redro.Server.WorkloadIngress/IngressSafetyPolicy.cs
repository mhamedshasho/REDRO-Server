using System.Net;
using System.Text.RegularExpressions;

public static partial class IngressSafetyPolicy
{
    private static readonly Regex SlugPattern = new(
        "^[a-z0-9](?:[a-z0-9-]{0,46}[a-z0-9])?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsValidSlug(string? value) =>
        !string.IsNullOrWhiteSpace(value) && SlugPattern.IsMatch(value);

    public static bool TryGetSafeUpstream(string? value, out Uri upstream)
    {
        upstream = null!;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            candidate.Scheme != Uri.UriSchemeHttp ||
            !IPAddress.TryParse(candidate.Host.Trim('[', ']'), out var address) ||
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
}
