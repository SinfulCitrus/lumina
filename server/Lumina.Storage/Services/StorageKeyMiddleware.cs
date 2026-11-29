using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Lumina.Storage.Services;

/// <summary>
/// Secures all /api/v1/storage/* and /hubs/storage endpoints with constant-time X-Storage-Key validation
/// (except /api/v1/storage/signed/* which enforces per-path HMAC-SHA256 signed tokens),
/// and restricts /api/v1/dashboard/* to local loopback or an authenticated X-Storage-Key.
/// </summary>
public class StorageKeyMiddleware(RequestDelegate next, StorageConfigService config)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;

        if (path.StartsWithSegments("/api/v1/storage/signed"))
        {
            // Enforced inside StorageNodeController via StorageTokenSigner
            await next(context);
            return;
        }

        if (path.StartsWithSegments("/api/v1/storage") || path.StartsWithSegments("/hubs/storage"))
        {
            var supplied = context.Request.Headers["X-Storage-Key"].FirstOrDefault()
                           ?? context.Request.Query["storageKey"].FirstOrDefault();
            if (!IsValidKey(supplied, config.GetPairingKey()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Missing or invalid X-Storage-Key." });
                return;
            }
        }
        else if (path.StartsWithSegments("/api/v1/dashboard"))
        {
            var supplied = context.Request.Headers["X-Storage-Key"].FirstOrDefault();
            var remoteIp = context.Connection.RemoteIpAddress;
            var isLoopback = remoteIp is null || IPAddress.IsLoopback(remoteIp);

            if (!isLoopback && !IsValidKey(supplied, config.GetPairingKey()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Dashboard access is restricted to localhost or X-Storage-Key." });
                return;
            }
        }

        await next(context);
    }

    public static bool IsValidKey(string? supplied, string expected)
    {
        if (string.IsNullOrWhiteSpace(supplied) || string.IsNullOrWhiteSpace(expected))
            return false;

        var a = SHA256.HashData(Encoding.UTF8.GetBytes(supplied.Trim()));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected.Trim()));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
