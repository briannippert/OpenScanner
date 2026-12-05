using System.Text.Json.Serialization;

namespace OpenScanner.Server.Services;

/// <summary>
/// Reads a department's public document list from PowerDMS and finds its daily logs. The list is
/// cached per department for an hour, since every history day the UI shows asks about it.
/// </summary>
public class PowerDmsClient
{
    internal const string BaseUrl = "https://public.powerdms.com";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);

    private readonly IHttpClientFactory _httpFactory;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private readonly Dictionary<string, (List<PowerDmsDocument> Docs, DateTimeOffset Expiry)> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public PowerDmsClient(IHttpClientFactory httpFactory, TimeProvider time)
    {
        _httpFactory = httpFactory;
        _time = time;
    }

    /// <summary>
    /// The daily log for <paramref name="date"/>, or null when the department has none. When
    /// several match, the newest upload (highest id) wins.
    /// </summary>
    /// <exception cref="Exception">The document list could not be fetched or parsed.</exception>
    public async Task<PowerDmsDocument?> FindDailyLogAsync(string department, DateOnly date, CancellationToken ct = default)
    {
        var docs = await GetDocumentsAsync(department, ct);
        var day = date.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return docs
            .Where(d => d.Name.Contains(day, StringComparison.OrdinalIgnoreCase)
                     && d.Name.Contains("Daily Log", StringComparison.OrdinalIgnoreCase))
            .MaxBy(d => d.Id);
    }

    /// <summary>Opens the PDF of a document for streaming. The caller disposes the stream.</summary>
    /// <exception cref="HttpRequestException">PowerDMS refused or could not be reached.</exception>
    public async Task<Stream> OpenDocumentAsync(string department, string documentId, CancellationToken ct = default)
    {
        var url = $"{BaseUrl}/{Uri.EscapeDataString(department)}/documents/{Uri.EscapeDataString(documentId)}/download";
        var response = await _httpFactory.CreateClient().GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        try
        {
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStreamAsync(ct);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<List<PowerDmsDocument>> GetDocumentsAsync(string department, CancellationToken ct)
    {
        await _cacheLock.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(department, out var hit) && _time.GetUtcNow() < hit.Expiry)
                return hit.Docs;

            var url = $"{BaseUrl}/{Uri.EscapeDataString(department)}/documents";
            var response = await _httpFactory.CreateClient().GetFromJsonAsync<PowerDmsDocumentListResponse>(url, ct)
                ?? throw new InvalidOperationException("PowerDMS returned null document list.");
            var docs = response.Data
                ?? throw new InvalidOperationException("PowerDMS document list 'data' field was null.");

            _cache[department] = (docs, _time.GetUtcNow().Add(CacheTtl));
            return docs;
        }
        finally
        {
            _cacheLock.Release();
        }
    }
}

public record PowerDmsDocument(string Id, string Name, string PublicUrl);

/// <summary>Wrapper for the PowerDMS API envelope: { "data": [...], "error": ... }</summary>
public record PowerDmsDocumentListResponse([property: JsonPropertyName("data")] List<PowerDmsDocument>? Data);
