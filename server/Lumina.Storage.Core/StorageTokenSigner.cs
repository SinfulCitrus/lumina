using System.Security.Cryptography;
using System.Text;

namespace Lumina.Storage.Core;

/// <summary>
/// Issues and verifies short-lived HMAC-SHA256 signed read/write tokens for direct LAN transfers
/// between Lumina.Storage nodes, Lumina.Compute nodes, and playback clients without sharing PairingKeys.
/// </summary>
public static class StorageTokenSigner
{
    public static string CreateToken(string pairingKey, string path, string scope, TimeSpan ttl)
    {
        var pathHash = ComputePathHash(path);
        var exp = DateTimeOffset.UtcNow.Add(ttl).ToUnixTimeSeconds();
        var payload = $"{pathHash}|{scope}|{exp}";
        var sig = Sign(pairingKey, payload);
        var raw = $"{payload}|{sig}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static bool ValidateToken(string pairingKey, string? token, string expectedPath, string expectedScope)
    {
        if (string.IsNullOrWhiteSpace(pairingKey) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(expectedPath))
            return false;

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

            var expectedPathHash = ComputePathHash(expectedPath);
            if (!string.Equals(parts[0], expectedPathHash, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(parts[1], expectedScope, StringComparison.Ordinal)) return false;
            if (!long.TryParse(parts[2], out var exp)) return false;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return false;

            var expectedSig = Sign(pairingKey, $"{parts[0]}|{parts[1]}|{parts[2]}");
            var a = Encoding.UTF8.GetBytes(parts[3]);
            var b = Encoding.UTF8.GetBytes(expectedSig);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch
        {
            return false;
        }
    }

    private static string ComputePathHash(string path)
    {
        var normalized = StoragePathGuard.NormalizePath(path);
        if (OperatingSystem.IsWindows())
            normalized = normalized.ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string Sign(string pairingKey, string payload)
    {
        var keyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"lumina-storage-hmac:{pairingKey.Trim()}"));
        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
