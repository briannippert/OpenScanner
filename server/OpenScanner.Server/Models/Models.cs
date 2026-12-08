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
    /// channel filter and audio scaling; ignored by digital modes and AM.
    /// </summary>
    public string? Bandwidth { get; set; }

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

/// <summary>
/// Number of transmissions in one hour, for the activity heatmap.
/// </summary>
public class ActivityBucket
{
    /// <summary>Start of the hour, UTC (ISO 8601, e.g. 2026-11-11T20:00:00Z).</summary>
    public string Hour { get; set; } = string.Empty;

    /// <summary>Number of transmissions that started in that hour.</summary>
    public int Count { get; set; }
}

/// <summary>
/// Aggregate statistics over a window of transmissions, for the statistics page.
/// </summary>
public class TransmissionStats
{
    /// <summary>Length of the window in days.</summary>
    public int Days { get; set; }

    /// <summary>Headline totals for the window.</summary>
    public StatsSummary Summary { get; set; } = new();

    /// <summary>Busiest channels, most transmissions first.</summary>
    public List<ChannelStat> Channels { get; set; } = new();

    /// <summary>Busiest talkgroups (per channel), most transmissions first.</summary>
    public List<RadioIdStat> Talkgroups { get; set; } = new();

    /// <summary>Most active source radios (per channel), most transmissions first.</summary>
    public List<RadioIdStat> Sources { get; set; } = new();

    /// <summary>Fire tone-outs by tone set, most frequent first.</summary>
    public List<ToneStat> Tones { get; set; } = new();
}

/// <summary>Headline totals for a window of transmissions.</summary>
public class StatsSummary
{
    /// <summary>Number of transmissions recorded.</summary>
    public int Transmissions { get; set; }
    /// <summary>Total recorded audio, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
    /// <summary>Longest single transmission, in seconds.</summary>
    public double LongestSeconds { get; set; }
    /// <summary>Transmissions that have a transcript.</summary>
    public int Transcribed { get; set; }
    /// <summary>Transmissions that followed a detected fire tone-out.</summary>
    public int ToneOuts { get; set; }
    /// <summary>Distinct channels that had at least one transmission.</summary>
    public int ActiveChannels { get; set; }
}

/// <summary>Activity on one channel.</summary>
public class ChannelStat
{
    /// <summary>Channel name at the time of recording (may be empty).</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>Number of transmissions.</summary>
    public int Count { get; set; }
    /// <summary>Total recorded audio, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
    /// <summary>Timestamp of the channel's latest transmission in the window, as stored (ISO 8601 UTC).</summary>
    public string? LastHeard { get; set; }
}

/// <summary>Activity for one talkgroup or source radio on one channel.</summary>
public class RadioIdStat
{
    /// <summary>Channel name the ID was heard on (aliases are per channel).</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>The talkgroup or source radio ID.</summary>
    public long Id { get; set; }
    /// <summary>Number of transmissions.</summary>
    public int Count { get; set; }
    /// <summary>Total recorded audio, in seconds.</summary>
    public double AirtimeSeconds { get; set; }
}

/// <summary>How often one fire tone set was detected.</summary>
public class ToneStat
{
    /// <summary>Tone set name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Number of tone-outs.</summary>
    public int Count { get; set; }
}

/// <summary>
/// Represents a recorded transmission log.
/// </summary>
public class CallLog
{
    /// <summary>
    /// Unique identifier for the log entry.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Timestamp of the recording start (ISO 8601).
    /// </summary>
    public string Timestamp { get; set; } = string.Empty;

    /// <summary>
    /// Frequency recorded in MHz.
    /// </summary>
    public double Frequency { get; set; }

    /// <summary>
    /// Channel name at the time of recording.
    /// </summary>
    public string AlphaTag { get; set; } = string.Empty;

    /// <summary>
    /// Channel description.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Receiver latitude.
    /// </summary>
    public double? Lat { get; set; }

    /// <summary>
    /// Receiver longitude.
    /// </summary>
    public double? Lon { get; set; }

    /// <summary>
    /// Receiver altitude in feet.
    /// </summary>
    public double? Alt { get; set; }

    /// <summary>
    /// P25 Unit ID (Radio ID).
    /// </summary>
    public int? SourceID { get; set; }

    /// <summary>
    /// P25 Talkgroup ID.
    /// </summary>
    public int? TargetID { get; set; }

    /// <summary>
    /// Ordered chain of speaker IDs for the call, e.g. "12345 → 67890 → 12345".
    /// </summary>
    public string? SpeakerChain { get; set; }
    
    /// <summary>
    /// Filename of the audio recording (relative to /audio).
    /// </summary>
    [JsonPropertyName("audio_path")]
    public string? AudioPath { get; set; }
    
    /// <summary>
    /// Duration of the recording in seconds.
    /// </summary>
    public double? Duration { get; set; }
    
    /// <summary>
    /// AI-generated text transcription.
    /// </summary>
    public string? Transcription { get; set; }

    /// <summary>
    /// Detected Fire Tone Out sequence (if any).
    /// </summary>
    public string? DetectedTone { get; set; }

    /// <summary>
    /// Whether this recording has been marked as a favorite.
    /// </summary>
    public bool IsFavorite { get; set; }

    /// <summary>
    /// AI call analysis (call type, summary, incident location) from the remote
    /// WhisperServer's <c>/transmission</c> endpoint, when available. Not a column on
    /// <c>transmissions</c>: it lives in <c>transmission_insights</c> and is attached to
    /// live broadcasts.
    /// </summary>
    public TransmissionInsight? Insight { get; set; }

    public CallLog() { }

    public CallLog(string id, string timestamp, double frequency, string alphaTag, string description, double? lat, double? lon, string? audioPath, double? duration, string? transcription = null, int? sourceID = null, int? targetID = null, string? detectedTone = null, string? speakerChain = null)
    {
        Id = id;
        Timestamp = timestamp;
        Frequency = frequency;
        AlphaTag = alphaTag;
        Description = description;
        Lat = lat;
        Lon = lon;
        AudioPath = audioPath;
        Duration = duration;
        Transcription = transcription;
        SourceID = sourceID;
        TargetID = targetID;
        DetectedTone = detectedTone;
        SpeakerChain = speakerChain;
    }
}

/// <summary>
/// Configuration for a Fire Tone Out (2-tone paging) set.
/// </summary>
public class FireToneSet
{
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
/// GPS Telemetry data.
/// </summary>
public record GpsData(
    double Lat,
    double Lon,
    double Alt,
    double Speed,
    string Time,
    int Fix,
    int Sats,
    int? SatsVisible = null,
    double? Hdop = null
);

/// <summary>
/// Scanning mode for a frequency bank.
/// </summary>
public enum ScanMode
{
    /// <summary>
    /// All frequencies fit within 2.4 MHz window - scan continuously
    /// without frequency hopping for maximum responsiveness.
    /// </summary>
    FastScan,

    /// <summary>
    /// Frequencies exceed 2.4 MHz window - use dwell-based frequency
    /// hopping with 2-second dwell per 0.5 MHz cluster.
    /// </summary>
    FrequencyHop
}

/// <summary>
/// Represents a scanning bank with optimized mode selection.
/// </summary>
public class ScanBank
{
    /// <summary>
    /// Center frequency for this bank.
    /// </summary>
    public double CenterFrequency { get; set; }

    /// <summary>
    /// List of frequencies covered by this bank.
    /// </summary>
    public List<double> Frequencies { get; set; } = new();

    /// <summary>
    /// Total frequency spread in MHz (max - min).
    /// </summary>
    public double SpreadMHz { get; set; }

    /// <summary>
    /// Scan mode for this bank (FastScan or FrequencyHop).
    /// </summary>
    public ScanMode Mode { get; set; }

    /// <summary>
    /// Dwell time in milliseconds (for FrequencyHop mode).
    /// </summary>
    public int DwellTimeMs { get; set; } = 300;
}

/// <summary>
/// Per-channel state during parallel FastScan decoding.
/// </summary>
/// <param name="Channel">The channel this state describes.</param>
/// <param name="IsActive">True while a carrier or voice is present.</param>
/// <param name="SignalStrength">Current signal level.</param>
/// <param name="IsRecording">True while the channel's audio is being recorded.</param>
/// <param name="SourceID">Radio ID of the current talker, when the decoder reports one.</param>
/// <param name="TargetID">Talkgroup of the current call, when the decoder reports one.</param>
/// <param name="SpeakerChain">Recent talkers on the call, when known.</param>
/// <param name="CurrentTone">Fire tone currently being heard, if any.</param>
/// <param name="MeasuredOffsetHz">
/// Measured frequency error of the received carrier, in Hz, or null when the channel is
/// idle. Over a transmitter known to be on-frequency this is the dongle's crystal error,
/// which is what makes the ppm setting calibratable instead of guesswork.
/// </param>
/// <param name="DeviceId">The SDR (<see cref="SdrDeviceConfig.Id"/>) carrying this channel.</param>
/// <param name="EncryptedCall">Describes the encrypted call on the air, if the channel has no key for it.</param>
public record ParallelChannelState(
    Channel Channel,
    bool IsActive,
    double SignalStrength,
    bool IsRecording,
    int? SourceID = null,
    int? TargetID = null,
    string? SpeakerChain = null,
    string? CurrentTone = null,
    double? MeasuredOffsetHz = null,
    string? DeviceId = null,
    string? EncryptedCall = null
);

/// <summary>
/// A single point in the RF spectrum.
/// </summary>
public record SpectrumPoint(double Frequency, double Db);

/// <summary>
/// Snapshot of the transcription worker pool: how many clips are waiting and
/// how many workers are draining the queue.
/// </summary>
public record TranscriptionQueueStatus(int Queued, int Workers);

/// <summary>
/// Instantaneous system resource sample surfaced on the debug page. The client
/// polls this once per second to build the rolling CPU/memory graphs.
/// </summary>
public record SystemStats(
    double CpuPercent,
    double MemPercent,
    long MemUsedMb,
    long MemTotalMb,
    TranscriptionQueueStatus Transcription,
    double? TempCelsius        // CPU/SoC temperature in °C; null when no thermal sensor is available
);

/// <summary>State of a systemd unit (or the process itself when systemd is absent).</summary>
public record ServiceStatus(string Name, string State, string Detail);

/// <summary>A TCP socket the host is listening on.</summary>
public record ListeningPort(string Protocol, int Port, string Process);

/// <summary>Running services and open ports surfaced on the debug page.</summary>
public record ServicesSnapshot(List<ServiceStatus> Services, List<ListeningPort> Ports);

/// <summary>
/// Progress/status of the on-demand transcription backfill job, which re-transcribes
/// recordings from the last 24 hours that are missing a transcription.
/// </summary>
public record BackfillStatus(
    bool Running,
    int Total,
    int Processed,
    int Succeeded,
    int Failed,
    string? Current,
    string? StartedUtc,
    string? FinishedUtc,
    string? Message
);

/// <summary>Compact SDR/scanner state for the debug page.</summary>
public record ScannerSummary(
    string Status,
    bool HardwareConnected,
    double? Frequency,
    double? SignalDb,
    double SignalStrength,
    double? Gain,
    double? Squelch,
    bool AudioStreaming
);

/// <summary>GPS link health: gpsd connectivity, fix age, and the last location.</summary>
public record GpsDiagnostics(bool GpsdConnected, double? SecondsSinceFix, GpsData? Location);

/// <summary>Aggregate recording/transcription counts from the database.</summary>
public record DbStats(int TotalRecordings, int Transcribed, int Pending, string? OldestUtc, string? NewestUtc);

/// <summary>The shape of the database, without its contents, for support packages.</summary>
/// <param name="QuickCheck">"ok", or the first problem SQLite's quick_check found.</param>
/// <param name="TableRows">Row count of each table.</param>
/// <param name="ChannelsByMode">Number of channels in each mode.</param>
public record DbSummary(string? QuickCheck, Dictionary<string, long> TableRows, Dictionary<string, long> ChannelsByMode);

/// <summary>Connected real-time WebSocket client counts.</summary>
public record ConnectionStats(int ControlClients, int AudioClients);

/// <summary>In-flight recording activity.</summary>
public record RecordingActivity(int ActiveCount, List<string> ActiveIds);

/// <summary>SDR reliability counters surfaced from the capture watchdog.</summary>
public record RadioDiagnostics(int RestartCount, double ThroughputKbps);

/// <summary>Status of the low-disk recording cleanup service.</summary>
public record CleanupStatus(string? LastRunUtc, long? LastFreeBytes, int TotalPurged);

/// <summary>
/// Composite, slower-changing diagnostics surfaced on the System Debug page
/// (polled less frequently than the per-second CPU/memory <see cref="SystemStats"/>).
/// </summary>
public record DiagnosticsSnapshot(
    string Uptime,
    ScannerSummary Scanner,
    GpsDiagnostics Gps,
    DbStats Database,
    ConnectionStats Connections,
    RecordingActivity Recording,
    RadioDiagnostics Radio,
    CleanupStatus Cleanup,
    string? TranscriptionModelStatus
);

/// <summary>
/// Storage usage statistics surfaced in the settings UI.
/// </summary>
public record StorageInfo(
    long RecordingsBytes,
    int RecordingsCount,
    long DatabaseBytes,
    long DiskFreeBytes,
    long DiskTotalBytes
);

/// <summary>
/// Real-time status of the scanner hardware and software.
/// </summary>
public record ScannerState(
    string Status, // "IDLE", "SCANNING", "RECEIVING", "MONITORING", "DEBUG"
    double SignalStrength,
    bool IsHardwareConnected = false,
    double? CurrentFrequency = null,
    Channel? CurrentChannel = null,
    double? CurrentSignalDb = null,
    bool IsAudioStreaming = false,
    double? Squelch = null,
    double? Gain = null,
    double? Ppm = null,
    string? DeviceName = null,
    string? DevicePort = null,
    SpectrumPoint[]? RfSpectrum = null,
    GpsData? Gps = null,
    double? ManualHoldFrequency = null,
    string? LastTranscription = null,
    int? SourceID = null,
    int? TargetID = null,
    string? SpeakerChain = null,
    string? CurrentTone = null,
    string? LastDetectedTone = null,
    ParallelChannelState[]? ParallelChannels = null,
    SdrDeviceState[]? Devices = null,
    string? EncryptedCall = null // an encrypted call with no key for it is on the current channel
);
        
/// <summary>
/// The AI analysis of one transmission's transcript, as returned by the remote
/// WhisperServer's <c>/transmission</c> endpoint. Routine chatter (the server returns
/// <c>{}</c>) is stored with <see cref="IsIncident"/> false so it is not re-analyzed.
/// </summary>
public class TransmissionInsight
{
    /// <summary>The transmission this analysis belongs to.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>When the analysis ran (round-trip UTC).</summary>
    public string AnalyzedAt { get; set; } = string.Empty;
    /// <summary>False for routine chatter.</summary>
    public bool IsIncident { get; set; }
    /// <summary>Call type, e.g. fire, medical, traffic_stop.</summary>
    public string? CallType { get; set; }
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>One-line summary of the call.</summary>
    public string? Summary { get; set; }
    /// <summary>e.g. dispatched, en_route, on_scene, cleared.</summary>
    public string? IncidentStatus { get; set; }
    /// <summary>Address as spoken.</summary>
    public string? Address { get; set; }
    /// <summary>Business or landmark name.</summary>
    public string? PlaceName { get; set; }
    /// <summary>Cross street, if given.</summary>
    public string? CrossStreet { get; set; }
    /// <summary>City.</summary>
    public string? City { get; set; }
    /// <summary>State.</summary>
    public string? State { get; set; }
    /// <summary>The geocoder's matched address.</summary>
    public string? MatchedAddress { get; set; }
    /// <summary>Incident latitude, when geocoded.</summary>
    public double? Lat { get; set; }
    /// <summary>Incident longitude, when geocoded.</summary>
    public double? Lon { get; set; }
    /// <summary>
    /// Groups transmissions about the same incident: the transmission id of the call that
    /// started the group. Null for routine chatter and for incidents with neither a location
    /// nor a related call in a group.
    /// </summary>
    public string? IncidentId { get; set; }
    /// <summary>
    /// The earlier call on the same channel that this one continues, as identified by the AI
    /// server's <c>/v2/transmission</c> (always one of the history ids sent). Null under v1.
    /// </summary>
    public string? RelatedCallId { get; set; }
    /// <summary>
    /// Which call the location was spoken in: "transmission", "history" (inherited from the
    /// related call) or null. Reported by <c>/v2/transmission</c>; not stored.
    /// </summary>
    public string? LocationSource { get; set; }
}

/// <summary>
/// An earlier transcribed call on a channel, sent as context to <c>/v2/transmission</c>, with
/// the call type and summary its own analysis stored (null when not analyzed yet).
/// </summary>
public class ChannelHistoryCall
{
    public string Id { get; set; } = string.Empty;
    public string Timestamp { get; set; } = string.Empty;
    public string? Transcription { get; set; }
    public int? SourceID { get; set; }
    public int? TargetID { get; set; }
    public string? SpeakerChain { get; set; }
    public string? CallType { get; set; }
    public string? Summary { get; set; }
}

/// <summary>A geolocated incident saved before incident grouping existed.</summary>
public class UngroupedIncident
{
    /// <summary>The analyzed transmission.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>Incident latitude.</summary>
    public double Lat { get; set; }
    /// <summary>Incident longitude.</summary>
    public double Lon { get; set; }
    /// <summary>Transmission start (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
}

/// <summary>An existing incident call that a new call may belong to.</summary>
public class IncidentCandidate
{
    /// <summary>The candidate's transmission.</summary>
    public string TransmissionId { get; set; } = string.Empty;
    /// <summary>The incident group it belongs to.</summary>
    public string IncidentId { get; set; } = string.Empty;
    /// <summary>Incident latitude.</summary>
    public double Lat { get; set; }
    /// <summary>Incident longitude.</summary>
    public double Lon { get; set; }
    /// <summary>Transmission start (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
}

/// <summary>A geolocated incident for the map: the insight plus its transmission.</summary>
public class MapCall
{
    /// <summary>Transmission id.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Transmission start (round-trip UTC).</summary>
    public string Timestamp { get; set; } = string.Empty;
    /// <summary>Frequency in MHz.</summary>
    public double Frequency { get; set; }
    /// <summary>Channel name.</summary>
    public string AlphaTag { get; set; } = string.Empty;
    /// <summary>Recording filename (relative to /audio).</summary>
    [JsonPropertyName("audio_path")]
    public string? AudioPath { get; set; }
    /// <summary>Recording length in seconds.</summary>
    public double? Duration { get; set; }
    /// <summary>Transcript.</summary>
    public string? Transcription { get; set; }
    /// <summary>Call type.</summary>
    public string? CallType { get; set; }
    /// <summary>police or fire.</summary>
    public string? Service { get; set; }
    /// <summary>Summary.</summary>
    public string? Summary { get; set; }
    /// <summary>Incident status.</summary>
    public string? IncidentStatus { get; set; }
    /// <summary>Address as spoken.</summary>
    public string? Address { get; set; }
    /// <summary>Business or landmark name.</summary>
    public string? PlaceName { get; set; }
    /// <summary>The geocoder's matched address.</summary>
    public string? MatchedAddress { get; set; }
    /// <summary>Incident latitude; null when the call has no location (daily report only).</summary>
    public double? Lat { get; set; }
    /// <summary>Incident longitude; null when the call has no location (daily report only).</summary>
    public double? Lon { get; set; }
    /// <summary>
    /// The incident this call belongs to. Calls sharing it are the same incident and are
    /// shown as one marker.
    /// </summary>
    public string IncidentId { get; set; } = string.Empty;
    /// <summary>The incident's AI summary, when one has been made (2+ calls and a server that supports it).</summary>
    public IncidentSummary? IncidentSummary { get; set; }
}

/// <summary>Filter for <see cref="MapCall"/> queries. <paramref name="LocatedOnly"/> keeps calls with a location (the map).</summary>
public record MapCallFilter(string SinceUtc, string? UntilUtc, IReadOnlyList<string>? CallTypes, string? Service, int Limit, bool LocatedOnly = true);

/// <summary>How often a geocoded address was matched on a channel, for the Whisper prompt.</summary>
public class AddressCount
{
    /// <summary>The geocoder's matched address, e.g. "16 SHEPARD AVE, SALEM, NH, 03079".</summary>
    public string Address { get; set; } = string.Empty;
    /// <summary>How many analyzed calls matched it.</summary>
    public int Count { get; set; }
}

/// <summary>
/// One call of an incident with its stored analysis, sent to <c>/v2/incident/summary</c>.
/// </summary>
public class IncidentCallRow
{
    public string Id { get; set; } = string.Empty;
    public string Timestamp { get; set; } = string.Empty;
    public double Frequency { get; set; }
    public string AlphaTag { get; set; } = string.Empty;
    public string? Transcription { get; set; }
    public int? SourceID { get; set; }
    public int? TargetID { get; set; }
    public string? CallType { get; set; }
    public string? Service { get; set; }
    public string? Summary { get; set; }
    public string? IncidentStatus { get; set; }
    public string? Address { get; set; }
    public string? MatchedAddress { get; set; }
    public string? PlaceName { get; set; }
}

/// <summary>One step of an incident, from <c>/v2/incident/summary</c>.</summary>
public class IncidentTimelineEntry
{
    /// <summary>The transmission this step was taken from.</summary>
    public string CallId { get; set; } = string.Empty;
    /// <summary>When it was said (as returned by the server).</summary>
    public string? Time { get; set; }
    /// <summary>The unit involved, when the call names it or is spoken by it.</summary>
    public string? Unit { get; set; }
    /// <summary>What happened.</summary>
    public string Event { get; set; } = string.Empty;
}

/// <summary>
/// An AI summary of all the calls of one incident, from <c>/v2/incident/summary</c>. The text
/// is stored and shown exactly as returned: the server has already dropped any statement the
/// transmissions do not support.
/// </summary>
public class IncidentSummary
{
    /// <summary>The incident (see <see cref="TransmissionInsight.IncidentId"/>).</summary>
    public string IncidentId { get; set; } = string.Empty;
    /// <summary>A short title.</summary>
    public string? Headline { get; set; }
    /// <summary>One to three sentences.</summary>
    public string? Summary { get; set; }
    /// <summary>The incident's call type.</summary>
    public string? CallType { get; set; }
    /// <summary>The latest incident status supplied: dispatched, en_route, on_scene or cleared.</summary>
    public string? Status { get; set; }
    /// <summary>Units involved, without Dispatch.</summary>
    public List<string> Units { get; set; } = new();
    /// <summary>Each transmission that added information, oldest first.</summary>
    public List<IncidentTimelineEntry> Timeline { get; set; } = new();
    /// <summary>How many unsupported statements the server dropped.</summary>
    public int Omitted { get; set; }
    /// <summary>How many calls were summarized.</summary>
    public int CallCount { get; set; }
    /// <summary>When the summary was made (round-trip UTC).</summary>
    public string UpdatedAt { get; set; } = string.Empty;
}
