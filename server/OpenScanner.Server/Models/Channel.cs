using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

/// <summary>
/// Represents a radio channel configuration.
/// </summary>
public class Channel
{
    /// <summary>
    /// Unique identifier for the channel.
    /// </summary>
    public int? Id { get; set; }

    /// <summary>
    /// Frequency in MHz.
    /// </summary>
    public double Frequency { get; set; }

    /// <summary>
    /// Short display name (Alpha Tag).
    /// </summary>
    public string AlphaTag { get; set; } = string.Empty;

    /// <summary>
    /// Detailed description of the channel.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Modulation mode (e.g., "P25", "FM", "NFM").
    /// </summary>
    public string Mode { get; set; } = "P25";

    /// <summary>
    /// Channel type (e.g., "RM" for Repeater/Mobile).
    /// </summary>
    public string Type { get; set; } = "RM";

    /// <summary>
    /// Squelch tone (CTCSS/DCS) or NAC code.
    /// </summary>
    public string Tone { get; set; } = string.Empty;

    /// <summary>Optional SDR FM receive squelch tone in Hz, independent of imported tone labels.</summary>
    [System.ComponentModel.DataAnnotations.Range(60.0, 260.0)]
    public double? CtcssHz { get; set; }

    /// <summary>
    /// Category tag (e.g., "Law Dispatch").
    /// </summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>
    /// FCC License callsign.
    /// </summary>
    public string License { get; set; } = string.Empty;

    /// <summary>
    /// Latitude of the transmitter.
    /// </summary>
    public double? Lat { get; set; }

    /// <summary>
    /// Longitude of the transmitter.
    /// </summary>
    public double? Lon { get; set; }

    /// <summary>
    /// Coverage range in miles.
    /// </summary>
    public double? Range { get; set; } // in miles

    /// <summary>
    /// If true, the channel will be skipped during scanning.
    /// </summary>
    public bool Avoid { get; set; }
    public bool Muted { get; set; }
    public bool EffectiveMuted { get; set; }

    public bool HighPriority { get; set; }

    public int? GroupId { get; set; }
    [JsonPropertyName("groupName")] public string? TransferGroupName { get; set; }
    public bool GroupAvoid { get; set; }
    [JsonIgnore] public bool EffectiveAvoid => Avoid || GroupAvoid;

    /// <summary>
    /// DMR time slot (1 or 2). Only applicable when Mode is "DMR".
    /// </summary>
    public int? DmrSlot { get; set; }

    /// <summary>
    /// DMR color code (0–15). Only applicable when Mode is "DMR".
    /// </summary>
    public int? DmrColorCode { get; set; }

    /// <summary>
    /// DMR talkgroup ID to monitor. Only applicable when Mode is "DMR".
    /// </summary>
    public int? DmrTalkgroup { get; set; }

    /// <summary>
    /// The SDR this channel is pinned to in Manual assignment mode (an
    /// <see cref="SdrDeviceConfig.Id"/>), or null to let the planner place it.
    /// Ignored in Auto mode.
    /// </summary>
    public string? SdrDeviceId { get; set; }

    /// <summary><see cref="Receiver"/> of a channel the DM-1701 listens to.</summary>
    public const string OnDm1701 = "DM1701";

    /// <summary><see cref="Receiver"/> of a channel an SDR listens to.</summary>
    public const string OnSdr = "SDR";

    /// <summary>
    /// What listens to this channel when a DM-1701 and an SDR run together: <see cref="OnDm1701"/> or
    /// <see cref="OnSdr"/>. Null means an SDR. In an update, leaving this out keeps the saved value.
    /// </summary>
    public string? Receiver { get; set; }

    /// <summary>Whether the channel is the DM-1701's, rather than an SDR's.</summary>
    [JsonIgnore]
    public bool IsOnRadio => Receiver == OnDm1701;

    /// <summary>
    /// City this channel serves. Sent with AI call analysis to ground address lookups
    /// when a call doesn't say which town it is in; null leaves it to the server's default.
    /// </summary>
    public string? City { get; set; }

    /// <summary>State this channel serves; see <see cref="City"/>.</summary>
    public string? State { get; set; }

    /// <summary>
    /// Analog FM channel width: "narrow" (12.5 kHz, 2.5 kHz deviation) or "wide" (25 kHz,
    /// 5 kHz deviation). Null picks the mode's default: NFM is narrow, FM is wide. Sets the
    /// channel filter and audio scaling. SDR P25 accepts "p25-narrow" for a 3 kHz cutoff.
    /// </summary>
    public string? Bandwidth { get; set; }

    internal const string NarrowP25 = "p25-narrow";

    /// <summary>SDR P25 demodulation. Null keeps the original C4FM path.</summary>
    public string? P25Demodulation
    {
        get;
        set { field = value; _demodulationSpecified = true; }
    }

    private bool _demodulationSpecified;

    // Only apply at creation. Explicit null is the existing API value for fixed C4FM.
    internal void ApplyNewChannelDefaults()
    {
        if (!_demodulationSpecified && !IsOnRadio && string.Equals(Mode, "P25", StringComparison.OrdinalIgnoreCase))
            P25Demodulation = "auto";
    }

    /// <summary>
    /// Keys for decrypting this channel's voice, for P25 and DMR. In an update, leaving this
    /// out keeps the saved keys and an empty list deletes them.
    /// </summary>
    public List<ChannelKey>? EncryptionKeys { get; set; }

    /// <summary><see cref="EncryptionKeys"/> as stored in the database. Holds the keys, so never serialized.</summary>
    [JsonIgnore]
    public string? EncryptionKeysJson
    {
        get => ChannelKey.ToStorage(EncryptionKeys);
        set => EncryptionKeys = ChannelKey.FromStorage(value);
    }

    /// <summary>
    /// Whether this channel is digital voice (decoded by dsd-fme) or analog. Digital
    /// decoding and analog listening want different tuner gain, so this drives which
    /// gain an SDR runs at.
    /// </summary>
    [JsonIgnore]
    public GainClass GainClass => GainClasses.ForMode(Mode);

    public Channel() { }

    public Channel(double frequency, string alphaTag, string description, string mode = "P25", string type = "RM", string tone = "", string tag = "", string license = "", bool avoid = false, int? dmrSlot = null, int? dmrColorCode = null, int? dmrTalkgroup = null)
    {
        Frequency = frequency;
        AlphaTag = alphaTag;
        Description = description;
        Mode = mode;
        Type = type;
        Tone = tone;
        Tag = tag;
        License = license;
        Avoid = avoid;
        DmrSlot = dmrSlot;
        DmrColorCode = dmrColorCode;
        DmrTalkgroup = dmrTalkgroup;
    }
}
