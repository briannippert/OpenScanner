using Microsoft.AspNetCore.StaticFiles;

namespace OpenScanner.Server;

/// <summary>How long browsers may keep the web app's files.</summary>
internal static class ClientCaching
{
    /// <summary>
    /// Built files in /assets have a hash of their content in their name, so they never change and need no
    /// checking. The rest, such as index.html, keep their names across updates.
    /// </summary>
    public static void Apply(StaticFileResponseContext context)
    {
        if (context.Context.Request.Path.StartsWithSegments("/assets"))
            context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    }
}
