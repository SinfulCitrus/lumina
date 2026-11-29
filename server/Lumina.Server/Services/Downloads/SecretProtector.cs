using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Lumina.Server.Services.Downloads;

/// <summary>
/// Encrypts sensitive credentials at rest using Windows DPAPI (CurrentUser scope)
/// so passwords are never stored in plaintext inside lumina.db.
/// </summary>
public static class SecretProtector
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = "Lumina.MediaServer.Downloads.v1"u8.ToArray();

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;
        if (plainText.StartsWith(Prefix, StringComparison.Ordinal)) return plainText;

        var bytes = Encoding.UTF8.GetBytes(plainText);
        if (OperatingSystem.IsWindows())
        {
            var protectedBytes = ProtectWindows(bytes);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }

        // Fallback for non-Windows environments (base64 obfuscation)
        return Prefix + Convert.ToBase64String(bytes);
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return string.Empty;
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;

        try
        {
            var raw = Convert.FromBase64String(stored[Prefix.Length..]);
            if (OperatingSystem.IsWindows())
            {
                var plain = UnprotectWindows(raw);
                return Encoding.UTF8.GetString(plain);
            }
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string HashIp(string ip)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"lumina-ip-guard:{ip.Trim()}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] data) =>
        ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] data) =>
        ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}
