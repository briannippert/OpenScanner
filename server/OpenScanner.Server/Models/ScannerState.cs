using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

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
)
{
    /// <summary>One SDR's own overload reading, sent to clients as <see cref="SdrDeviceState.ClippedPercent"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? ClippedPercent { get; init; }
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
/// <param name="Quality">Recent P25 link-control results.</param>
/// <param name="Calibration">Carrier offset statistics for this channel.</param>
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
    string? EncryptedCall = null,
    ChannelQuality? Quality = null,
    CalibrationReading? Calibration = null
)
{
    /// <summary>FastScan power in dBFS, or the original receiver reading for a combined call.</summary>
    public double? CurrentSignalDb { get; init; } = SignalStrength;

    /// <summary>How far above the channel's idle noise its recent transmissions peaked, in dB. Null until one has been heard.</summary>
    public double? SnrDb { get; init; }
}

/// <summary>Recent link-control and LDU2 encryption sync checks, each limited to 100 results.</summary>
public record ChannelQuality(int Checks, int Errors, int Ldu2Checks = 0, int Ldu2Errors = 0);

/// <summary>Median carrier offset and median absolute deviation, in Hz.</summary>
public record CalibrationReading(int Samples, double OffsetHz, double MadHz);

/// <summary>
/// A single point in the RF spectrum.
/// </summary>
public record SpectrumPoint(double Frequency, double Db);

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
