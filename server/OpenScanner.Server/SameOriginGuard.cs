namespace OpenScanner.Server;

/// <summary>
/// Refuses requests that a browser sends on behalf of another website. The API has no login, so without this any page
/// open on the same network could reboot the host, change settings or delete recordings. WebSockets need it too:
/// browsers don't apply CORS to them.
/// </summary>
public static class SameOriginGuard
{
    /// <summary>The configuration list of other origins that may use the API, e.g. <c>https://wall.example</c>.</summary>
    public const string AllowedOriginsKey = "AllowedOrigins";

    public static string[] AllowedOrigins(IConfiguration config) =>
        (config.GetSection(AllowedOriginsKey).Get<string[]>() ?? [])
            .Select(o => o.Trim().TrimEnd('/')).Where(o => o.Length > 0).ToArray();

    /// <summary>
    /// Whether to serve this request. Browsers add Origin to every cross-origin request that could change something, so
    /// one without it is a plain page load or a program such as curl or the desktop app.
    /// </summary>
    public static bool IsAllowed(HttpRequest request, IReadOnlyCollection<string> allowedOrigins)
    {
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;

        // Set by the browser and out of a page's reach. Settles it behind a proxy that rewrites Host.
        if (request.Headers["Sec-Fetch-Site"] == "same-origin") return true;
        if (allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false; // includes "null"

        // Another website can't add X-Forwarded-Host without a preflight, which is refused here as well.
        return Matches(uri, request.Host)
            || request.Headers["X-Forwarded-Host"].ToString() is { Length: > 0 } forwarded
                && Matches(uri, new HostString(forwarded.Split(',')[0].Trim()));
    }

    /// <summary>The scheme is left out: a proxy may serve HTTPS and pass requests on over HTTP.</summary>
    private static bool Matches(Uri origin, HostString host) =>
        host.HasValue
        && string.Equals(origin.Host, host.Host, StringComparison.OrdinalIgnoreCase)
        && origin.Port == (host.Port ?? (origin.Scheme == Uri.UriSchemeHttps ? 443 : 80));

    public static void UseSameOriginGuard(this IApplicationBuilder app, IReadOnlyCollection<string> allowedOrigins)
    {
        app.Use(async (context, next) =>
        {
            if (IsAllowed(context.Request, allowedOrigins))
            {
                await next();
                return;
            }
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { message = "Requests from other websites are not allowed." });
        });
    }
}
