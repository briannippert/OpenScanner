using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controller for the user's changes to the 10-code meanings shown on transcripts. The
/// default lists ship with the client; this stores only what was changed, added or hidden.
/// </summary>
[ApiController]
[Route("api/tencodes")]
[Produces("application/json")]
public partial class TenCodesController : ControllerBase
{
    private const int MaxMeaningLength = 200;

    private readonly IDatabase _db;

    public TenCodesController(IDatabase db)
    {
        _db = db;
    }

    /// <summary>The new meaning of a code.</summary>
    /// <param name="Meaning">What the code means; not needed when it is hidden.</param>
    /// <param name="Hidden">True to show no meaning for the code.</param>
    public record TenCodeChange(string? Meaning, bool Hidden = false);

    /// <summary>Retrieves every changed, added or hidden code.</summary>
    [HttpGet("")]
    [ProducesResponseType(typeof(IEnumerable<TenCodeOverride>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<TenCodeOverride>> GetOverrides() => await _db.GetTenCodeOverridesAsync();

    /// <summary>Changes, adds or hides one code.</summary>
    /// <param name="state">Two-letter state code, or "ALL" for the common list.</param>
    /// <param name="code">What follows "10-", e.g. "50" or "70L".</param>
    /// <param name="change">The new meaning.</param>
    [HttpPut("{state}/{code}")]
    [ProducesResponseType(typeof(TenCodeOverride), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Save(string state, string code, TenCodeChange change)
    {
        if (!TryNormalize(ref state, ref code)) return BadRequest("Unknown state or 10-code.");

        var meaning = change.Hidden ? string.Empty : change.Meaning?.Trim() ?? string.Empty;
        if (!change.Hidden && meaning.Length == 0) return BadRequest("Enter a meaning.");
        if (meaning.Length > MaxMeaningLength) return BadRequest($"Keep the meaning under {MaxMeaningLength} characters.");

        var entry = new TenCodeOverride { State = state, Code = code, Meaning = meaning, Hidden = change.Hidden };
        await _db.SaveTenCodeOverrideAsync(entry);
        return Ok(entry);
    }

    /// <summary>Removes the change to one code, so its default meaning (if any) applies again.</summary>
    [HttpDelete("{state}/{code}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reset(string state, string code)
    {
        if (!TryNormalize(ref state, ref code)) return BadRequest("Unknown state or 10-code.");
        await _db.DeleteTenCodeOverrideAsync(state, code);
        return Ok();
    }

    // "nh" -> "NH", "04" -> "4", "70l" -> "70L": one spelling per code, matching the client's lookup.
    private static bool TryNormalize(ref string state, ref string code)
    {
        state = state.Trim().ToUpperInvariant();
        var match = CodePattern().Match(code.Trim().ToUpperInvariant());
        if (!StatePattern().IsMatch(state) || !match.Success) return false;
        code = int.Parse(match.Groups[1].Value) + match.Groups[2].Value;
        return true;
    }

    [GeneratedRegex(@"\A(?:[A-Z]{2}|ALL)\z")]
    private static partial Regex StatePattern();

    [GeneratedRegex(@"\A([0-9]{1,3})([A-Z]?)\z")]
    private static partial Regex CodePattern();
}
