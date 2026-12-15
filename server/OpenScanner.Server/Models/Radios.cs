using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

/// <summary>
/// A per-channel display name for a radio source ID (SRC) or talkgroup (TG).
/// A "channel" is identified by the (AlphaTag, Frequency) pair, matching how
/// transmissions are keyed in history.
/// </summary>
public class RadioAlias
{
    /// <summary>Unique identifier.</summary>
    public int? Id { get; set; }

    /// <summary>Namespace of <see cref="Value"/>: "SRC" (radio/unit ID) or "TG" (talkgroup).</summary>
    public string Kind { get; set; } = "SRC";

    /// <summary>The radio ID or talkgroup number being named.</summary>
    public int Value { get; set; }

    /// <summary>The display name to show instead of the raw number.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Channel alpha tag this alias applies to.</summary>
    public string AlphaTag { get; set; } = string.Empty;

    /// <summary>Channel frequency (MHz) this alias applies to.</summary>
    public double Frequency { get; set; }
}

/// <summary>
/// A distinct SRC or TG observed on a channel within a lookback window — the
/// candidates a user can assign a <see cref="RadioAlias"/> name to.
/// </summary>
public class AliasCandidate
{
    public string AlphaTag { get; set; } = string.Empty;
    public double Frequency { get; set; }
    public string Kind { get; set; } = string.Empty;
    public int Value { get; set; }
    public int Count { get; set; }
    public string? LastSeen { get; set; }
}

/// <summary>
/// A decoded signaling event surfaced to the event log — either a fire tone-out
/// (two-tone / Quick Call II) detection or an MDC1200 data packet.
/// </summary>
public class RadioEvent
{
    /// <summary>Unique identifier for the event.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Timestamp of the detection (ISO 8601).</summary>
    public string Timestamp { get; set; } = string.Empty;

    /// <summary>Event discriminator: "TONE_OUT", "MDC_PTT", or "EMERGENCY" (P25 or MDC1200).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Human-friendly label (tone set name, or MDC unit/op description).</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Frequency the event was detected on, in MHz.</summary>
    public double Frequency { get; set; }

    /// <summary>Channel alpha tag at the time of detection, if known.</summary>
    public string? AlphaTag { get; set; }

    /// <summary>Fire tone-out Tone A frequency in Hz (TONE_OUT only).</summary>
    public double? ToneA { get; set; }

    /// <summary>Fire tone-out Tone B frequency in Hz (TONE_OUT only).</summary>
    public double? ToneB { get; set; }

    /// <summary>MDC1200 unit (radio) ID (MDC_* only).</summary>
    public int? UnitId { get; set; }

    /// <summary>Id of the transmission recording this event coincided with, if any.</summary>
    public string? TransmissionId { get; set; }
}

/// <summary>
/// A decoded MDC1200 data packet.
/// </summary>
public class Mdc1200Packet
{
    /// <summary>16-bit unit (radio) ID.</summary>
    public int UnitId { get; set; }

    /// <summary>MDC opcode.</summary>
    public int Op { get; set; }

    /// <summary>MDC argument byte.</summary>
    public int Arg { get; set; }

    /// <summary>True when the packet represents an emergency.</summary>
    public bool IsEmergency { get; set; }

    /// <summary>Human-friendly description of the op/arg.</summary>
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Configuration for a Fire Tone Out (2-tone paging) set.
/// </summary>
public class FireToneSet
{
    /// <summary>Receive frequency in MHz, or null to listen on every channel.</summary>
    [System.ComponentModel.DataAnnotations.Range(0.001, 100000.0)]
    public double? ChannelFrequency { get; set; }

    /// <summary>
    /// Unique identifier.
    /// </summary>
    public int? Id { get; set; }

    /// <summary>
    /// Friendly name for the tone set (e.g., "Station 1").
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Frequency of Tone A in Hz.
    /// </summary>
    public double FrequencyA { get; set; }

    /// <summary>
    /// Frequency of Tone B in Hz.
    /// </summary>
    public double FrequencyB { get; set; }

    /// <summary>
    /// Description of the unit or alert.
    /// </summary>
    public string? Description { get; set; }
}
