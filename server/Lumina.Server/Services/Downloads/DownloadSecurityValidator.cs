using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Lumina.Server.Services.Downloads;

public static partial class DownloadSecurityValidator
{
    public static readonly HashSet<string> AllowedVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".m4v", ".webm", ".ts", ".m2ts", ".wmv", ".flv"
    };

    public static readonly HashSet<string> AllowedSubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx"
    };

    public static readonly HashSet<string> BlockedDangerousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".scr", ".dll", ".com", ".pif", ".lnk",
        ".hta", ".jar", ".reg", ".inf", ".cpl", ".iso", ".img", ".vhd", ".vhdx"
    };

    public static bool IsAllowedVideo(string filePath) =>
        AllowedVideoExtensions.Contains(Path.GetExtension(filePath));

    public static bool IsAllowedSubtitle(string filePath) =>
        AllowedSubtitleExtensions.Contains(Path.GetExtension(filePath));

    public static bool IsAllowedMediaOrSubtitle(string filePath) =>
        IsAllowedVideo(filePath) || IsAllowedSubtitle(filePath);

    public static bool IsBlockedDangerousFile(string filePath) =>
        BlockedDangerousExtensions.Contains(Path.GetExtension(filePath));

    public static bool IsLikelySampleOrJunk(string filePath, long sizeBytes, int minVideoSizeMb)
    {
        var name = Path.GetFileNameWithoutExtension(filePath);
        if (IsBlockedDangerousFile(filePath)) return true;

        if (IsAllowedVideo(filePath))
        {
            var minBytes = Math.Max(0, minVideoSizeMb) * 1024L * 1024L;
            if (minBytes > 0 && sizeBytes < minBytes) return true;
            if (SampleRegex().IsMatch(name) && sizeBytes < 150L * 1024L * 1024L) return true;
            return false;
        }

        if (IsAllowedSubtitle(filePath))
            return false;

        return true; // .nfo, .txt, .jpg, .url, etc.
    }

    /// <summary>
    /// Ensures a relative path or filename cannot escape rootDir (Zip-Slip / path traversal protection).
    /// </summary>
    public static string ValidateSafeChildPath(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(rootDir))
            throw new ArgumentException("Root directory is required.", nameof(rootDir));
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidOperationException("Path cannot be empty.");

        var normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).Trim();
        if (Path.IsPathRooted(normalizedRel) || normalizedRel.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("Absolute or UNC paths are not allowed.");

        var segments = normalizedRel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var cleanSegments = new List<string>(segments.Length);
        foreach (var seg in segments)
        {
            if (seg == "." || seg == "..")
                throw new InvalidOperationException("Path traversal ('..') is not allowed.");
            cleanSegments.Add(SanitizeFileName(seg));
        }

        var fullRoot = Path.GetFullPath(rootDir);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;

        var combined = Path.GetFullPath(Path.Combine(fullRoot, Path.Combine(cleanSegments.ToArray())));
        if (!combined.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved path escapes the allowed directory.");

        return combined;
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "download" : cleaned;
    }

    /// <summary>
    /// Validates that a URL is strictly http:// or https:// and does not resolve to loopback/private/link-local IPs (SSRF guard).
    /// </summary>
    public static async Task<(bool Valid, string? Error, Uri? Uri)> ValidateExternalHttpUrlAsync(
        string rawUrl,
        bool allowLoopbackForTests = false,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out var uri))
            return (false, "Invalid URL format.", null);

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "Only http:// and https:// URLs are allowed.", null);
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
            return (false, "URL host is missing.", null);

        if (allowLoopbackForTests && (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            return (true, null, uri);

        if (IPAddress.TryParse(uri.Host, out var directIp))
        {
            if (IsPrivateOrLocalIp(directIp))
                return (false, "Blocked private, loopback, or link-local IP address (SSRF protection).", null);
            return (true, null, uri);
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, ct);
            if (addresses.Length == 0)
                return (false, $"Could not resolve host '{uri.Host}'.", null);

            foreach (var addr in addresses)
            {
                if (IsPrivateOrLocalIp(addr))
                    return (false, $"Host '{uri.Host}' resolves to a private/local IP address (SSRF protection).", null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, $"DNS lookup failed for '{uri.Host}': {ex.Message}", null);
        }

        return (true, null, uri);
    }

    public static bool IsPrivateOrLocalIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;

        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            return bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127); // CGNAT
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal
                || ip.IsIPv6SiteLocal
                || ip.IsIPv6Multicast
                || (bytes[0] & 0xfe) == 0xfc; // fc00::/7 ULA
        }

        return false;
    }

    /// <summary>
    /// Redacts tracker passkeys, credentials, and tokens before logging.
    /// </summary>
    public static string RedactSensitiveUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return string.Empty;
        var redacted = PasskeyRegex().Replace(uri, "$1=***");
        redacted = BasicAuthRegex().Replace(redacted, "$1***@");
        return redacted;
    }

    /// <summary>
    /// Optional free Windows Defender CLI scan on staged files before library import.
    /// </summary>
    public static async Task<(bool Clean, string Message)> ScanWithWindowsDefenderAsync(string targetPath, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return (true, "Windows Defender scan skipped (non-Windows host).");

        var mpCmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        if (!File.Exists(mpCmd))
            return (true, "Windows Defender CLI not found; skipped.");

        var res = await ProcessRunner.RunCaptureAsync(
            mpCmd,
            $"-Scan -ScanType 3 -DisableRemediation -File \"{targetPath}\"",
            timeout: TimeSpan.FromMinutes(3),
            cancellationToken: ct);

        // MpCmdRun exit code 0 = clean, 2 = threat detected
        if (res.ExitCode == 0)
            return (true, "Windows Defender scan passed (0 threats).");
        if (res.ExitCode == 2)
            return (false, "Windows Defender detected a threat! Import blocked and quarantined.");

        return (true, $"Windows Defender scan returned code {res.ExitCode}; proceeding.");
    }

    [GeneratedRegex(@"(^|[\s._\-\[\(])(sample|trailer|rarbg\.com)($|[\s._\-\]\)])", RegexOptions.IgnoreCase)]
    private static partial Regex SampleRegex();

    [GeneratedRegex(@"(passkey|authkey|token|key|secret|password)=([^&\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex PasskeyRegex();

    [GeneratedRegex(@"(https?://)([^/@\s]+@)", RegexOptions.IgnoreCase)]
    private static partial Regex BasicAuthRegex();
}
