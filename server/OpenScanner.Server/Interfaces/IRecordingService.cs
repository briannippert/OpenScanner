using OpenScanner.Server.Models;

namespace OpenScanner.Server.Interfaces;

public interface IRecordingService
{
    event Action<CallLog>? OnNewLog;
    event Action<Channel, double>? OnVerifiedAudio;
    Task WhenFinalized();

    /// <summary>
    /// Whether any recording is active (legacy single-channel check).
    /// </summary>
    bool IsRecording { get; }

    /// <summary>
    /// Whether a specific channel (by frequency) is currently recording in parallel mode.
    /// </summary>
    bool IsChannelRecording(double frequency);

    /// <summary>
    /// The transmission log id (<c>log_{startTime}</c>) of the currently active
    /// recording, or the most recently started one in parallel mode. Null when no
    /// recording is active. Matches the id assigned to the finalized <see cref="CallLog"/>,
    /// so callers can link concurrent events to the recording they coincide with.
    /// </summary>
    string? CurrentRecordingId { get; }

    /// <summary>
    /// The transmission log id of the recording active on <paramref name="frequency"/>,
    /// or null when that channel isn't recording.
    /// </summary>
    string? RecordingIdFor(double frequency);

    /// <summary>Number of recordings currently in flight (parallel channels + legacy single).</summary>
    int ActiveRecordingCount { get; }

    /// <summary>Ids of the recordings currently in flight, newest first.</summary>
    IReadOnlyCollection<string> ActiveRecordingIds { get; }

    void StartRecording(Channel channel, int? src, int? tgt, LinkedList<byte[]> preRollBuffer);
    void UpdateSourceTarget(int? src, int? tgt);
    void UpdateSourceTarget(double frequency, int? src, int? tgt);
    void AppendSpeaker(int src);
    void AppendSpeaker(double frequency, int src);
    void StopRecording(Channel channel, string? lastDetectedTone);

    /// <summary>
    /// Starts a recording keyed by the channel's frequency. Any number can run at once, which
    /// several SDRs need: each can be receiving a different channel at the same moment.
    /// </summary>
    void StartParallelRecording(Channel channel, int? src, int? tgt, LinkedList<byte[]>? preRollBuffer);

    /// <summary>Stops and finalizes the recording keyed by <paramref name="frequency"/>.</summary>
    void StopParallelRecording(double frequency, string? lastDetectedTone);

    /// <summary>
    /// Ends the recording keyed by <paramref name="frequency"/> because the call turned out to be
    /// encrypted. One that has only just started holds nothing but that call and is deleted;
    /// an older one has a playable call before it and is saved as usual.
    /// </summary>
    void StopEncryptedRecording(double frequency, string? lastDetectedTone);
    void ProcessAudio(byte[] audio);
    void ProcessAudio(double frequency, byte[] audio);
}
