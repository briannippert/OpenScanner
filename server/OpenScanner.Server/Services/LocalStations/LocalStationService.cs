using System.IO.Compression;
using System.Text.Json;

namespace OpenScanner.Server.Services.LocalStations;

/// <summary>Downloads and caches the FCC public land-mobile license archive.</summary>
public sealed class LocalStationService(IHttpClientFactory clients, IConfiguration configuration)
{
    private const string ArchiveUrl = "https://data.fcc.gov/download/pub/uls/complete/l_LMpriv.zip";
    private readonly SemaphoreSlim _archiveLock = new(1, 1);
    private string CachePath => Path.Combine(configuration["Database:DataDir"] ?? AppPaths.DataDir, "fcc-land-mobile.zip");

    public async Task<(double Lat, double Lon)> ZipLocationAsync(string zip, CancellationToken ct)
    {
        if (zip.Length != 5 || zip.Any(c => c is < '0' or > '9')) throw new ArgumentException("Enter a five-digit US ZIP code.");
        using var client = clients.CreateClient();
        using var response = await client.GetAsync($"https://api.zippopotam.us/us/{zip}", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new ArgumentException("ZIP code not found.");
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var place = json.RootElement.GetProperty("places")[0];
        return (double.Parse(place.GetProperty("latitude").GetString()!, System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(place.GetProperty("longitude").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
    }

    public async Task<List<FccArchive.Station>> FindAsync(double lat, double lon, CancellationToken ct, double radiusMiles = 25)
    {
        await _archiveLock.WaitAsync(ct);
        try
        {
            var path = CachePath;
            if (!File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(7))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".download";
                try
                {
                    using var client = clients.CreateClient(); client.Timeout = TimeSpan.FromMinutes(15);
                    using var response = await client.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                    response.EnsureSuccessStatusCode();
                    await using (var output = File.Create(temporary)) await response.Content.CopyToAsync(output, ct);
                    using (var archive = ZipFile.OpenRead(temporary))
                        foreach (var entry in new[] { "LO.dat", "HD.dat", "EN.dat", "FR.dat", "EM.dat" })
                            if (archive.GetEntry(entry) == null) throw new InvalidDataException("FCC archive is incomplete.");
                    File.Move(temporary, path, true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { File.Delete(temporary); throw; }
                catch { File.Delete(temporary); if (!File.Exists(path)) throw; }
            }
            return await Task.Run(() => { using var stream = File.OpenRead(path); return FccArchive.Find(stream, lat, lon, radiusMiles, ct); }, ct);
        }
        finally { _archiveLock.Release(); }
    }
}
