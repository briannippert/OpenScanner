using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OpenScanner.Server;
using Xunit;

namespace OpenScanner.Tests;

public class ClientCachingTests
{
    [Theory]
    [InlineData("/assets/index-abc123.js", "public, max-age=31536000, immutable")]
    [InlineData("/index.html", null)]
    [InlineData("/favicon.svg", null)]
    public async Task OnlyFilesNamedByTheirContentAreKept(string path, string? expected)
    {
        var root = Directory.CreateTempSubdirectory("openscanner_dist_");
        try
        {
            var file = Path.Combine(root.FullName, path.TrimStart('/'));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
            using var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app =>
                app.UseStaticFiles(new StaticFileOptions
                {
                    FileProvider = new PhysicalFileProvider(root.FullName),
                    OnPrepareResponse = ClientCaching.Apply,
                }))).StartAsync();
            var response = await host.GetTestClient().GetAsync(path);
            response.EnsureSuccessStatusCode();
            Assert.Equal(expected, response.Content.Headers.TryGetValues("Cache-Control", out _) ? "wrong place"
                : response.Headers.TryGetValues("Cache-Control", out var values) ? string.Join(", ", values) : null);
        }
        finally { root.Delete(true); }
    }
}
