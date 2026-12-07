using System.Diagnostics;

namespace Fruvi.Api.Security;

/// <summary>
/// Applies OWASP security headers and request correlation IDs to every HTTP response.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var reqId = context.Request.Headers["X-Request-Id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(reqId) || reqId.Length > 64)
            reqId = Activity.Current?.Id ?? Guid.NewGuid().ToString("N")[..16];

        context.TraceIdentifier = reqId;
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-Request-Id"] = reqId;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "SAMEORIGIN";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(self), payment=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin-allow-popups";
            headers.Remove("X-Powered-By");
            headers.Remove("Server");
            return Task.CompletedTask;
        });

        await next(context);
    }
}
