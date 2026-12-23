using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controller for accessing transmission history and logs.
/// </summary>
[ApiController]
[Route("api/history")]
[Produces("application/json")]
public class HistoryController : ControllerBase
{
    private readonly IDatabase _db;

    public HistoryController(IDatabase db)
    {
        _db = db;
    }

    /// <summary>
    /// Retrieves the most recent transmission logs.
    /// </summary>
    /// <returns>The latest transmission logs: <see cref="CallListSetting"/> of them, 100 by default.</returns>
    /// <remarks>For paging or filters use <c>GET /api/transmissions</c>.</remarks>
    [HttpGet("")]
    [ProducesResponseType(typeof(IEnumerable<CallLog>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<CallLog>> GetHistory()
    {
        var length = await CallListLengthAsync(_db);
        // The page keeps this many as new calls arrive.
        Response.Headers["X-Call-List-Length"] = length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await _db.GetHistoryAsync(length);
    }

    /// <summary>The setting for how many recent calls the call list keeps (25-500, default 100).</summary>
    public const string CallListSetting = "CallListLength";

    internal static async Task<int> CallListLengthAsync(IDatabase db) =>
        int.TryParse(await db.GetSettingAsync(CallListSetting), out var n) ? Math.Clamp(n, 25, 500) : 100;

    /// <summary>
    /// Retrieves a single transmission log by its ID.
    /// </summary>
    /// <param name="id">The transmission ID.</param>
    /// <returns>The matching call log, or 404 if it no longer exists.</returns>
    [HttpGet("entry/{id}")]
    [ProducesResponseType(typeof(CallLog), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CallLog>> GetById(string id)
    {
        var log = await _db.GetTransmissionByIdAsync(id);
        return log is null ? NotFound() : Ok(log);
    }

    /// <summary>
    /// Transmission counts per UTC hour over the last <paramref name="days"/> days,
    /// for the activity heatmap. Buckets are UTC so each client can place them in
    /// its own time zone; hours with no transmissions are omitted.
    /// </summary>
    /// <param name="days">Window length in days (1–90, default 28: four full weeks,
    /// so every weekday is represented equally).</param>
    [HttpGet("activity")]
    [ProducesResponseType(typeof(IEnumerable<ActivityBucket>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<ActivityBucket>> GetActivity([FromQuery] int days = 28)
    {
        days = Math.Clamp(days, 1, 90);
        return await _db.GetTransmissionHourlyCountsAsync(DateTime.UtcNow.AddDays(-days));
    }

    /// <summary>
    /// Aggregate statistics over the last <paramref name="days"/> days, or between
    /// <paramref name="from"/> and <paramref name="to"/>: headline totals and the busiest
    /// channels, talkgroups, source radios and tone sets.
    /// </summary>
    /// <param name="days">Window length in days (1–90, default 7). Ignored when from and to are given.</param>
    /// <param name="top">How many of each ranked list to return (1–500, default 10). The dashboard
    /// asks for more so every channel gets its own count.</param>
    /// <param name="from">Start of a custom window (ISO 8601; UTC if it has no offset).</param>
    /// <param name="to">End of a custom window, exclusive. At most <see cref="MaxCustomStatsDays"/> days after from.</param>
    /// <param name="detail">Also return the previous window's totals, hourly series, per-channel
    /// series, length buckets, services and call types (for the statistics page).</param>
    [HttpGet("stats")]
    [ProducesResponseType(typeof(TransmissionStats), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TransmissionStats>> GetStats(
        [FromQuery] int days = 7, [FromQuery] int top = 10,
        [FromQuery] string? from = null, [FromQuery] string? to = null, [FromQuery] bool detail = false)
    {
        top = Math.Clamp(top, 1, 500);
        DateTime since, until;
        if (!string.IsNullOrWhiteSpace(from) || !string.IsNullOrWhiteSpace(to))
        {
            if (!ApiDates.TryParseUtc(from ?? string.Empty, out since) || !ApiDates.TryParseUtc(to ?? string.Empty, out until))
                return BadRequest(new { error = "from and to must both be ISO 8601 date/times." });
            if (until <= since) return BadRequest(new { error = "to must be after from." });
            if ((until - since).TotalDays > MaxCustomStatsDays)
                return BadRequest(new { error = $"A custom range can cover at most {MaxCustomStatsDays} days." });
            days = (int)Math.Ceiling((until - since).TotalDays);
        }
        else
        {
            days = Math.Clamp(days, 1, 90);
            until = DateTime.UtcNow;
            since = until.AddDays(-days);
        }

        var stats = await _db.GetTransmissionStatsAsync(since, until, top, detail);
        stats.Days = days;
        stats.From = since.ToString("o");
        stats.To = until.ToString("o");
        return stats;
    }

    /// <summary>The longest custom range the statistics page can ask for, in days.</summary>
    public const int MaxCustomStatsDays = 366;

    /// <summary>
    /// Gets all years for which transmission data exists.
    /// </summary>
    /// <returns>List of years (e.g., ["2023", "2024"]).</returns>
    [HttpGet("years")]
    [ProducesResponseType(typeof(IEnumerable<string>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<string>> GetYears()
    {
        return await _db.GetTransmissionYearsAsync();
    }

    /// <summary>
    /// Gets months with data for a specific year.
    /// </summary>
    /// <param name="year">The year (e.g., "2024").</param>
    /// <returns>List of months.</returns>
    [HttpGet("{year}/months")]
    [ProducesResponseType(typeof(IEnumerable<string>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<string>> GetMonths(string year)
    {
        return await _db.GetTransmissionMonthsAsync(year);
    }

    /// <summary>
    /// Gets days with data for a specific month and year.
    /// </summary>
    /// <param name="year">The year.</param>
    /// <param name="month">The month.</param>
    /// <returns>List of days.</returns>
    [HttpGet("{year}/{month}/days")]
    [ProducesResponseType(typeof(IEnumerable<string>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<string>> GetDays(string year, string month)
    {
        return await _db.GetTransmissionDaysAsync(year, month);
    }

    /// <summary>
    /// Gets channels active on a specific day.
    /// </summary>
    /// <param name="year">The year.</param>
    /// <param name="month">The month.</param>
    /// <param name="day">The day.</param>
    /// <returns>List of channels with activity counts.</returns>
    [HttpGet("{year}/{month}/{day}/channels")]
    [ProducesResponseType(typeof(IEnumerable<dynamic>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<dynamic>> GetChannelsForDay(string year, string month, string day)
    {
        return await _db.GetTransmissionChannelsAsync(year, month, day);
    }

    /// <summary>
    /// Filters transmissions by date and channel.
    /// </summary>
    /// <param name="year">Year.</param>
    /// <param name="month">Month.</param>
    /// <param name="day">Day.</param>
    /// <param name="alphaTag">Channel Name.</param>
    /// <param name="frequency">Frequency in MHz.</param>
    /// <returns>Filtered logs.</returns>
    /// <remarks>Superseded by <c>GET /api/transmissions?channel=&amp;since=&amp;until=</c>, which pages.</remarks>
    [HttpGet("filter")]
    [ProducesResponseType(typeof(IEnumerable<CallLog>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<CallLog>> GetFilteredTransmissions(string year, string month, string day, string alphaTag, double frequency)
    {
        return await _db.GetTransmissionsAsync(year, month, day, alphaTag, frequency);
    }

    /// <summary>
    /// Searches transmissions by text content (transcription or metadata).
    /// </summary>
    /// <param name="q">Search query string.</param>
    /// <returns>Matching logs (at most 100).</returns>
    /// <remarks>Superseded by <c>GET /api/transmissions?q=</c>, which pages.</remarks>
    [HttpGet("search")]
    [ProducesResponseType(typeof(IEnumerable<CallLog>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<CallLog>> SearchTransmissions(string q)
    {
        return await _db.SearchTransmissionsAsync(q);
    }

    /// <summary>
    /// Retrieves all favorited transmission logs.
    /// </summary>
    /// <returns>List of favorited call logs.</returns>
    /// <remarks>Superseded by <c>GET /api/transmissions?favorites=true</c>, which pages.</remarks>
    [HttpGet("favorites")]
    [ProducesResponseType(typeof(IEnumerable<CallLog>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<CallLog>> GetFavorites()
    {
        return await _db.GetFavoritesAsync();
    }

    /// <summary>
    /// Sets or clears the favorite flag on a transmission.
    /// </summary>
    /// <param name="id">Transmission ID.</param>
    /// <param name="request">Body containing the new favorite state.</param>
    [HttpPut("{id}/favorite")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetFavorite(string id, [FromBody] SetFavoriteRequest request)
    {
        await _db.SetFavoriteAsync(id, request.IsFavorite);
        return Ok();
    }

    /// <summary>
    /// Deletes a specific transmission log and its audio file.
    /// </summary>
    /// <param name="id">Transmission ID.</param>
    [HttpDelete("{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteTransmission(string id)
    {
        await _db.DeleteTransmissionAsync(id);
        return Ok();
    }

    /// <summary>
    /// Clears the entire transmission history and deletes all audio files.
    /// </summary>
    [HttpDelete("")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ClearHistory()
    {
        await _db.ClearHistoryAsync();
        return Ok();
    }
}

/// <summary>
/// Request body for setting a transmission's favorite status.
/// </summary>
public record SetFavoriteRequest(bool IsFavorite);
