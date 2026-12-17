using System.Security.Cryptography;
using System.Text;

namespace PaymentHub.Services;

public static class ApiKeyHasher
{
    // SHA-256 -> lowercase hex (64 chars), matches the CHAR(64) columns.
    public static string Hash(string apiKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey))).ToLowerInvariant();

    // Constant-time comparison to avoid timing attacks.
    public static bool Matches(string apiKey, string? storedHash)
    {
        if (string.IsNullOrEmpty(storedHash)) return false;
        var a = Encoding.ASCII.GetBytes(Hash(apiKey));
        var b = Encoding.ASCII.GetBytes(storedHash.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    // New Hub key: "hk_" + 256 random bits (URL-safe Base64). Generated with a CSPRNG.
    public static string GenerateHubKey() =>
        "hk_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                       .TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
