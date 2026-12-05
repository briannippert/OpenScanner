using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controller for PowerDMS daily log integration.
/// Proxies PDF documents from the PowerDMS public API to work around browser CORS restrictions.
/// </summary>
[ApiController]
[Route("api/powerdms")]
public class PowerDmsController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly IDatabase _db;
    private readonly PowerDmsClient _powerDms;
    private readonly ILogger<PowerDmsController> _logger;

    public PowerDmsController(IConfiguration config, IDatabase db, PowerDmsClient powerDms, ILogger<PowerDmsController> logger)
    {
        _config = config;
        _db = db;
        _powerDms = powerDms;
        _logger = logger;
    }

    /// <summary>
    /// The PowerDMS department slug, managed from the web-app settings (DB),
    /// falling back to appsettings. Returns null when not configured.
    /// </summary>
    private async Task<string?> GetDepartmentAsync()
    {
        var fromDb = await _db.GetSettingAsync("PowerDmsDepartment");
        if (!string.IsNullOrWhiteSpace(fromDb)) return fromDb.Trim();
        return _config["PowerDMS:Department"] is { Length: > 0 } d ? d : null;
    }

    private static DateOnly? TryDate(int year, int month, int day)
    {
        try { return new DateOnly(year, month, day); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>
    /// Returns the configured PowerDMS department slug, or null if not configured.
    /// The client uses this to decide whether to show the daily log button.
    /// </summary>
    [HttpGet("config")]
    [ProducesResponseType(typeof(PowerDmsConfigResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetConfig()
    {
        return Ok(new PowerDmsConfigResponse(await GetDepartmentAsync()));
    }

    /// <summary>
    /// Checks whether a daily log exists in PowerDMS for the given date without downloading the PDF.
    /// Uses the same cached document list as the proxy endpoint.
    /// </summary>
    [HttpGet("check/{year}/{month}/{day}")]
    [ProducesResponseType(typeof(PowerDmsCheckResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CheckDailyLog(int year, int month, int day, CancellationToken ct)
    {
        var dept = await GetDepartmentAsync();
        if (dept is null || TryDate(year, month, day) is not { } date)
            return Ok(new PowerDmsCheckResponse(false));

        try
        {
            return Ok(new PowerDmsCheckResponse(await _powerDms.FindDailyLogAsync(dept, date, ct) is not null));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) // an HttpClient timeout is a 503 too
        {
            _logger.LogError(ex, "Failed to fetch PowerDMS document list for check ({Department})", dept);
            return StatusCode(503, "Failed to retrieve PowerDMS document list.");
        }
    }

    /// <summary>
    /// Streams the PowerDMS daily log PDF for the given date.
    /// Fetches the document list (cached for 1 hour), finds the matching entry, and proxies the PDF.
    /// </summary>
    [HttpGet("daily-log/{year}/{month}/{day}")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetDailyLog(int year, int month, int day, CancellationToken ct)
    {
        var dept = await GetDepartmentAsync();
        if (dept is null)
            return StatusCode(503, "PowerDMS integration is not configured.");

        if (TryDate(year, month, day) is not { } date)
            return BadRequest("Invalid date.");

        PowerDmsDocument? doc;
        try
        {
            doc = await _powerDms.FindDailyLogAsync(dept, date, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) // an HttpClient timeout is a 503 too
        {
            _logger.LogError(ex, "Failed to fetch PowerDMS document list for {Department}", dept);
            return StatusCode(503, "Failed to retrieve PowerDMS document list.");
        }

        if (doc is null)
            return NotFound($"No daily log found for {date:MMMM d, yyyy}.");

        Stream stream;
        try
        {
            stream = await _powerDms.OpenDocumentAsync(dept, doc.Id, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) // an HttpClient timeout is a 503 too
        {
            _logger.LogError(ex, "Failed to proxy PowerDMS PDF for document {Id}", doc.Id);
            return StatusCode(503, "Failed to retrieve PDF from PowerDMS.");
        }

        return File(stream, "application/pdf", $"DailyLog-{year}-{month:D2}-{day:D2}.pdf");
    }
}

public record PowerDmsConfigResponse(string? Department);

public record PowerDmsCheckResponse(bool Exists);
