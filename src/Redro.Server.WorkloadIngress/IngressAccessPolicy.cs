using System.Security.Cryptography;
using System.Text;

public static class IngressAccessPolicy
{
    public const string PublicReadOnly = "PublicReadOnly";
    public const string ProtectedApi = "ProtectedApi";

    public static bool IsSupportedMode(string? mode) =>
        string.Equals(mode, PublicReadOnly, StringComparison.Ordinal) ||
        string.Equals(mode, ProtectedApi, StringComparison.Ordinal);

    public static bool IsMethodAllowed(string? mode, string? method)
    {
        if (string.Equals(mode, PublicReadOnly, StringComparison.Ordinal))
            return method is "GET" or "HEAD" or "OPTIONS";

        return string.Equals(mode, ProtectedApi, StringComparison.Ordinal) &&
            method is "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS";
    }

    public static bool IsAuthorized(string? mode, string? authorizationHeader, string? expectedToken)
    {
        if (string.Equals(mode, PublicReadOnly, StringComparison.Ordinal))
            return true;

        if (!string.Equals(mode, ProtectedApi, StringComparison.Ordinal) ||
            string.IsNullOrEmpty(expectedToken) ||
            authorizationHeader is null ||
            !authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;

        var suppliedToken = authorizationHeader["Bearer ".Length..].Trim();
        if (suppliedToken.Length == 0)
            return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expectedToken));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken));
        return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
    }
}
