using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controls the on-demand transcription backfill job and proxies queries to a
/// remote OpenScanner.WhisperServer (models list / health) for the settings UI.
/// </summary>
[ApiController]
[Route("api/transcription")]
[Produces("application/json")]
public class TranscriptionController : ControllerBase
{
    private readonly IBackfillService _backfill;
    private readonly RemoteTranscriptionClient _remoteClient;
    private readonly IDatabase _db;

    public TranscriptionController(IBackfillService backfill, RemoteTranscriptionClient remoteClient, IDatabase db)
    {
        _backfill = backfill;
        _remoteClient = remoteClient;
        _db = db;
    }

    /// <summary>
    /// Downloads every transcribed transmission as a CSV file, oldest first.
    /// Rows are streamed straight from the database, so large histories don't
    /// have to fit in memory.
    /// </summary>
    [HttpGet("export")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task ExportTranscriptions(CancellationToken ct)
    {
        var filename = $"openscanner_transcriptions_{DateTime.UtcNow:yyyyMMdd_HHmm}.csv";
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{filename}\"";

        // UTF-8 BOM so Excel detects the encoding.
        await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), bufferSize: 16 * 1024);
        await writer.WriteLineAsync("timestamp_utc,frequency_mhz,channel,description,duration_s,source_id,target_id,transcription");
        await foreach (var row in _db.StreamTranscribedAsync(ct))
        {
            await writer.WriteLineAsync(string.Join(',',
                Csv(row.Timestamp),
                row.Frequency.ToString("0.0000", CultureInfo.InvariantCulture),
                Csv(row.AlphaTag),
                Csv(row.Description),
                row.Duration?.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
                row.SourceID?.ToString(CultureInfo.InvariantCulture) ?? "",
                row.TargetID?.ToString(CultureInfo.InvariantCulture) ?? "",
                Csv(row.Transcription)));
        }
        await writer.FlushAsync(ct);
    }

    /// <summary>
    /// Quotes a CSV text field (RFC 4180) and neutralizes leading formula characters
    /// so a spreadsheet won't evaluate transcribed text as a formula.
    /// </summary>
    internal static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var v = value.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        if (v[0] is '=' or '+' or '-' or '@' or '\t') v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// Gets the current status/progress of the transcription backfill job.
    /// </summary>
    [HttpGet("backfill")]
    [ProducesResponseType(typeof(OpenScanner.Server.Models.BackfillStatus), StatusCodes.Status200OK)]
    public IActionResult GetBackfillStatus()
    {
        return Ok(_backfill.GetStatus());
    }

    /// <summary>
    /// Starts the backfill job. No-op if it is already running.
    /// </summary>
    [HttpPost("backfill/start")]
    [ProducesResponseType(typeof(OpenScanner.Server.Models.BackfillStatus), StatusCodes.Status200OK)]
    public IActionResult StartBackfill()
    {
        _backfill.Start();
        return Ok(_backfill.GetStatus());
    }

    /// <summary>
    /// Requests the running backfill job to stop after the current clip.
    /// </summary>
    [HttpPost("backfill/stop")]
    [ProducesResponseType(typeof(OpenScanner.Server.Models.BackfillStatus), StatusCodes.Status200OK)]
    public IActionResult StopBackfill()
    {
        _backfill.Stop();
        return Ok(_backfill.GetStatus());
    }

    /// <summary>
    /// Lists the models installed on a remote WhisperServer, used to populate the
    /// remote-model dropdown. Proxied server-side so the browser stays same-origin.
    /// </summary>
    [HttpGet("remote/models")]
    [ProducesResponseType(typeof(IReadOnlyList<RemoteModel>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRemoteModels([FromQuery] string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            return BadRequest(new { error = "A valid absolute server URL is required." });
        }
        try
        {
            var models = await _remoteClient.GetModelsAsync(url, ct);
            return Ok(models);
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = $"Could not reach server: {ex.Message}" });
        }
    }

    /// <summary>
    /// Probes a remote WhisperServer's /health endpoint for the settings "Test" button.
    /// </summary>
    [HttpGet("remote/health")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRemoteHealth([FromQuery] string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            return BadRequest(new { error = "A valid absolute server URL is required." });
        }
        var health = await _remoteClient.HealthAsync(url, ct);
        if (health == null)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { ok = false, error = "Could not reach server." });
        }
        return Ok(new { ok = true, health = health.Value });
    }
}
