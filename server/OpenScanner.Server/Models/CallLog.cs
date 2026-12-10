using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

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
