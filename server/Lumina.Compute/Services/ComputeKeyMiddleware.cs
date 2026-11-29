using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Lumina.Compute.Services;

/// <summary>
/// Secures all /api/v1/compute/* remote endpoints with constant-time X-Compute-Key validation,
/// and restricts /api/v1/dashboard/* to either local loopback or an authenticated X-Compute-Key.
/// </summary>
public class ComputeKeyMiddleware(RequestDelegate next, NodeConfigService config)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;

        if (path.StartsWithSegments("/api/v1/compute") || path.StartsWithSegments("/hubs/compute"))
        {
            var supplied = context.Request.Headers["X-Compute-Key"].FirstOrDefault()
                           ?? context.Request.Query["computeKey"].FirstOrDefault();
            if (!IsValidKey(supplied, config.GetPairingKey()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Missing or invalid X-Compute-Key." });
                return;
            }
        }
        else if (path.StartsWithSegments("/api/v1/dashboard"))
        {
            var supplied = context.Request.Headers["X-Compute-Key"].FirstOrDefault()
                           ?? context.Request.Query["computeKey"].FirstOrDefault();
            var remoteIp = context.Connection.RemoteIpAddress;
            var isLoopback = remoteIp is null || IPAddress.IsLoopback(remoteIp);

            if (!isLoopback && !IsValidKey(supplied, config.GetPairingKey()))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Dashboard configuration is restricted to localhost or X-Compute-Key." });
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
