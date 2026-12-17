namespace OpenScanner.Server.Models;

/// <summary>
/// The user's change to one 10-code. The default lists ship with the client; only the
/// differences are stored, so updating those lists never overwrites what the user set.
/// </summary>
public class TenCodeOverride
{
    /// <summary>Two-letter state code, or "ALL" for the common list every state falls back to.</summary>
    public string State { get; set; } = string.Empty;

    /// <summary>What follows "10-", e.g. "50" or "70L".</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>The meaning to show. Empty when the code is hidden.</summary>
    public string Meaning { get; set; } = string.Empty;

    /// <summary>True to show no meaning for this code.</summary>
    public bool Hidden { get; set; }
}
