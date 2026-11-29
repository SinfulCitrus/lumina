using System.Security.Cryptography;
using System.Text;

namespace Lumina.Server.Services.Compute;

/// <summary>
/// Issues and validates short-lived, single-resource HMAC-SHA256 tokens for remote compute nodes
/// so GPU workers can pull a single source video or push a single job output without holding user JWTs.
/// </summary>
public class ComputeTokenService
{
    private readonly byte[] _hmacKey;

    public ComputeTokenService(SettingsService settings)
    {
        var secret = settings.GetJwtSecretAsync().GetAwaiter().GetResult();
        _hmacKey = SHA256.HashData(Encoding.UTF8.GetBytes($"lumina-compute-hmac:{secret}"));
    }

    public string CreateToken(Guid targetId, string scope, TimeSpan ttl)
    {
        var exp = DateTimeOffset.UtcNow.Add(ttl).ToUnixTimeSeconds();
        var payload = $"{targetId:N}|{scope}|{exp}";
        var sig = Sign(payload);
        var raw = $"{payload}|{sig}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public bool ValidateToken(string? token, Guid expectedTargetId, string expectedScope)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;

        try
        {
            var b64 = token.Replace('-', '+').Replace('_', '/');
            switch (b64.Length % 4)
            {
                case 2: b64 += "=="; break;
                case 3: b64 += "="; break;
            }
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            var parts = raw.Split('|');
            if (parts.Length != 4) return false;

            if (!Guid.TryParseExact(parts[0], "N", out var id) || id != expectedTargetId) return false;
            if (!string.Equals(parts[1], expectedScope, StringComparison.Ordinal)) return false;
            if (!long.TryParse(parts[2], out var exp)) return false;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return false;

            var expectedSig = Sign($"{parts[0]}|{parts[1]}|{parts[2]}");
            var a = Encoding.UTF8.GetBytes(parts[3]);
            var b = Encoding.UTF8.GetBytes(expectedSig);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch
        {
            return false;
        }
    }

    private string Sign(string payload)
    {
        using var hmac = new HMACSHA256(_hmacKey);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
