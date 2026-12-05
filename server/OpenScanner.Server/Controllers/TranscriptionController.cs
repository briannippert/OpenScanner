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
    private readonly ILogger<TranscriptionController> _logger;

    public TranscriptionController(IBackfillService backfill, RemoteTranscriptionClient remoteClient, IDatabase db, ILogger<TranscriptionController> logger)
    {
        _backfill = backfill;
        _remoteClient = remoteClient;
        _db = db;
        _logger = logger;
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
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"openscanner_transcriptions_{DateTime.UtcNow:yyyyMMdd_HHmm}.csv\"";

        // UTF-8 BOM so Excel detects the encoding.
        await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), bufferSize: 16 * 1024);
        await TranscriptExport.WriteCsvAsync(writer, _db.StreamExportRowsAsync(includeUntranscribed: false, ct), ct);
        await writer.FlushAsync(ct);
    }

    /// <summary>
    /// Downloads every recording as a ZIP: the audio files under <c>audio/</c>, plus
    /// <c>transmissions.csv</c> giving each file's time, channel, IDs and transcript.
    /// Streamed as it is built, so no temporary copy is made however large it gets.
    /// </summary>
    [HttpGet("export/audio")]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task ExportAudio(CancellationToken ct)
    {
        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition = $"attachment; filename=\"openscanner_recordings_{DateTime.UtcNow:yyyyMMdd_HHmm}.zip\"";

        var files = await TranscriptExport.WriteAudioZipAsync(
            Response.Body, () => _db.StreamExportRowsAsync(includeUntranscribed: true, ct), AppPaths.RecordingsDir, ct);
        _logger.LogInformation("Exported {Count} recording(s) as a ZIP", files);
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
        if (!IsHttpUrl(url))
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
        if (!IsHttpUrl(url))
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

    /// <summary>
    /// True for an absolute http(s) URL. A bare check for "absolute" is not enough: on Linux a
    /// path such as <c>/srv/x</c> parses as an absolute <c>file://</c> URI.
    /// </summary>
    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
