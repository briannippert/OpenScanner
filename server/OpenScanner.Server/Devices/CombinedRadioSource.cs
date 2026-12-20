using OpenScanner.Server.Audio;
using OpenScanner.Server.Devices.Dm1701;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Devices;

/// <summary>
/// A DM-1701 and RTL-SDR dongles as one scanner. Both run as they do alone; this merges what they report, mixes their
/// audio, and sends each command to the receiver the channel belongs to (<see cref="Channel.Receiver"/>).
/// </summary>
public sealed class CombinedRadioSource : IRadioSource, IZoneReceiver
{
    /// <summary>The DM-1701's <see cref="SdrDeviceState.Id"/>.</summary>
    public const string RadioDeviceId = "dm1701";

    /// <summary>The DM-1701's <see cref="SdrDeviceState.Role"/>.</summary>
    public const string RadioRole = "Radio";

    // The mixer's queues are keyed by frequency. The radio plays one call at a time, so it gets one queue of its own,
    // centred like everything outside the stereo layout.
    internal const double RadioQueue = -1;

    private readonly IRadioSource _sdr;
    private readonly IRadioSource _radio;
    private readonly IZoneReceiver _zones;
    private readonly IChannelService _channels;

    /// <inheritdoc />
    public event Action<ScannerState>? OnStateChanged;

    /// <inheritdoc />
    public event Action<CallLog>? OnNewLog;

    /// <inheritdoc />
    public event Action<AudioChunk>? OnAudio;

    /// <inheritdoc />
    public event Action<SoloChannel, AudioChunk>? OnChannelAudio;

    /// <inheritdoc />
    public event Action<RadioEvent>? OnNewEvent;

    /// <summary>Initializes a new instance of the <see cref="CombinedRadioSource"/> class.</summary>
    public CombinedRadioSource(RadioCoordinator sdr, Dm1701RadioSource radio, AudioMixer mixer, IChannelService channels)
        : this(sdr, radio, radio, mixer, channels)
    {
    }

    /// <summary>Test seam: any two sources. <paramref name="sdr"/>'s audio is expected to come from <paramref name="mixer"/>.</summary>
    internal CombinedRadioSource(IRadioSource sdr, IRadioSource radio, IZoneReceiver zones, AudioMixer mixer, IChannelService channels)
    {
        (_sdr, _radio, _zones, _channels) = (sdr, radio, zones, channels);

        _sdr.OnStateChanged += _ => OnStateChanged?.Invoke(GetState());
        _radio.OnStateChanged += _ => OnStateChanged?.Invoke(GetState());
        _sdr.OnNewEvent += e => OnNewEvent?.Invoke(e);
        _radio.OnNewEvent += e => OnNewEvent?.Invoke(e);
        // Both pass on every log of the one recording service.
        _sdr.OnNewLog += log => OnNewLog?.Invoke(log);

        mixer.Open(RadioQueue);
        _radio.OnAudio += chunk => mixer.Enqueue(RadioQueue, chunk.Pcm);
        _sdr.OnAudio += chunk => OnAudio?.Invoke(chunk);
        // The radio plays one call at a time, so its own audio needs no mixing to solo.
        _sdr.OnChannelAudio += (channel, chunk) => OnChannelAudio?.Invoke(channel, chunk);
        _radio.OnChannelAudio += (channel, chunk) => OnChannelAudio?.Invoke(channel, chunk);
    }

    // ---------------------------------------------------------------- state

    /// <inheritdoc />
    public ScannerState GetState()
    {
        var sdr = _sdr.GetState();
        var radio = _radio.GetState();
        var states = new[] { sdr, radio };
        var focus = RadioCoordinator.Focus(states);
        var connected = states.Where(s => s.IsHardwareConnected && s.DeviceName != null).ToList();

        return focus with
        {
            Status = states.Select(s => s.Status).MaxBy(RadioCoordinator.StatusRank)!,
            IsHardwareConnected = states.Any(s => s.IsHardwareConnected),
            IsAudioStreaming = states.Any(s => s.IsAudioStreaming),
            ManualHoldFrequency = sdr.ManualHoldFrequency ?? radio.ManualHoldFrequency,
            LastDetectedTone = focus.LastDetectedTone ?? sdr.LastDetectedTone ?? radio.LastDetectedTone,
            Squelch = sdr.Squelch,
            Gain = sdr.Gain,
            Ppm = sdr.Ppm,
            Gps = sdr.Gps,
            RfSpectrum = sdr.RfSpectrum,
            DeviceName = connected.Count > 0 ? string.Join(" + ", connected.Select(s => s.DeviceName)) : null,
            DevicePort = connected.Count > 0 ? string.Join(", ", connected.Select(s => s.DevicePort)) : null,
            ParallelChannels = LiveChannels(sdr, radio),
            Devices = (sdr.Devices ?? Array.Empty<SdrDeviceState>()).Prepend(RadioDevice(radio)).ToArray(),
        };
    }

    /// <summary>
    /// The SDRs' fast-scanned channels plus the calls that only the single-channel fields describe. Clients ignore those
    /// fields once there is a list, so it has to hold every call, or stay null while those fields say it all.
    /// </summary>
    private static ParallelChannelState[]? LiveChannels(ScannerState sdr, ScannerState radio)
    {
        var fast = sdr.ParallelChannels ?? Array.Empty<ParallelChannelState>();
        // A held radio that hears nothing is MONITORING too; it streams only during a call.
        var radioCall = radio is { IsAudioStreaming: true, CurrentChannel: not null } ? Live(radio, RadioDeviceId) : null;
        var sdrCall = fast.Length == 0 && sdr is { Status: "RECEIVING" or "MONITORING", CurrentChannel: not null } ? Live(sdr, null) : null;
        if (fast.Length == 0 && (radioCall == null || sdrCall == null)) return null;
        return fast.Concat(new[] { radioCall, sdrCall }.OfType<ParallelChannelState>()).ToArray();
    }

    private static ParallelChannelState Live(ScannerState s, string? deviceId) => new(
        Channel: s.CurrentChannel!,
        IsActive: s.EncryptedCall == null,
        // Preserve the old meter scale for older clients. Only CurrentSignalDb is a measurement.
        SignalStrength: s.SignalStrength / 2 - 60,
        IsRecording: s.EncryptedCall == null,
        SourceID: s.SourceID,
        TargetID: s.TargetID,
        SpeakerChain: s.SpeakerChain,
        CurrentTone: s.CurrentTone,
        DeviceId: deviceId,
        EncryptedCall: s.EncryptedCall) { CurrentSignalDb = s.CurrentSignalDb };

    private SdrDeviceState RadioDevice(ScannerState radio) => new(
        Id: RadioDeviceId,
        Label: _zones.ReceiverName,
        Product: _zones.ReceiverName,
        Serial: "",
        Attached: radio.IsHardwareConnected,
        Enabled: true,
        Role: RadioRole,
        Status: radio.Status,
        IsHardwareConnected: radio.IsHardwareConnected,
        GainClass: "",
        Gain: null,
        CenterFrequency: null,
        CurrentFrequency: radio.CurrentFrequency,
        Frequencies: _channels.Channels.Where(c => c.IsOnRadio && !c.EffectiveAvoid).Select(c => c.Frequency).ToArray());

    /// <inheritdoc />
    public RadioDiagnostics GetDiagnostics()
    {
        var sdr = _sdr.GetDiagnostics();
        return sdr with { RestartCount = sdr.RestartCount + _radio.GetDiagnostics().RestartCount };
    }

    // ---------------------------------------------------------------- commands

    /// <summary>The receiver a frequency belongs to. One that isn't listed goes to the SDRs, which can tune anywhere.</summary>
    private IRadioSource For(double frequency) =>
        _channels.Channels.Any(c => c.IsOnRadio && Math.Abs(c.Frequency - frequency) < 0.0001) ? _radio : _sdr;

    /// <inheritdoc />
    public void HoldFrequency(double freq)
    {
        var target = For(freq);
        var other = target == _radio ? _sdr : _radio;
        if (other.GetState().ManualHoldFrequency != null) other.ResumeScan();   // one hold at a time
        target.HoldFrequency(freq);
    }

    /// <inheritdoc />
    public void ResumeScan()
    {
        // Releasing a hold must not cut off a call on the receiver that isn't held.
        var held = new[] { _sdr, _radio }.Where(r => r.GetState().ManualHoldFrequency != null).ToList();
        foreach (var r in held.Count > 0 ? held : new List<IRadioSource> { _sdr, _radio }) r.ResumeScan();
    }

    /// <inheritdoc />
    public void AvoidFrequency(double freq, double durationSeconds) => For(freq).AvoidFrequency(freq, durationSeconds);

    /// <inheritdoc />
    public void Start()
    {
        _radio.Start();
        _sdr.Start();
    }

    /// <inheritdoc />
    public void Stop()
    {
        _radio.Stop();
        _sdr.Stop();
    }

    /// <inheritdoc />
    public void ReloadChannels() => _channels.ReloadChannels();

    /// <inheritdoc />
    public byte[][] GetPreRollBuffer() => _radio.GetState().IsAudioStreaming ? _radio.GetPreRollBuffer() : _sdr.GetPreRollBuffer();

    // The radio has none of these.

    /// <inheritdoc />
    public bool Monitor(double frequency, TimeSpan duration) => _sdr.Monitor(frequency, duration);

    /// <inheritdoc />
    public void SetSquelch(double db) => _sdr.SetSquelch(db);

    /// <inheritdoc />
    public void SetGain(double db) => _sdr.SetGain(db);

    /// <inheritdoc />
    public void SetPpm(double ppm) => _sdr.SetPpm(ppm);

    /// <inheritdoc />
    public void StartDebugSpectrum(double freq, double? gain = null, string? deviceId = null) => _sdr.StartDebugSpectrum(freq, gain, deviceId);

    /// <inheritdoc />
    public void StartDumping(string label) => _sdr.StartDumping(label);

    /// <inheritdoc />
    public void StopDumping() => _sdr.StopDumping();

    // ---------------------------------------------------------------- the radio's zones and channels

    /// <inheritdoc />
    public string ReceiverName => _zones.ReceiverName;

    /// <inheritdoc />
    public IReadOnlyList<string> Zones => _zones.Zones;

    /// <inheritdoc />
    public int? CurrentZone => _zones.CurrentZone;

    /// <inheritdoc />
    public bool HasSdr => true;

    /// <inheritdoc />
    public Task<bool> SetZoneAsync(int index) => _zones.SetZoneAsync(index);

    /// <inheritdoc />
    public bool ChangesRadio(Channel stored, Channel channel) => _zones.ChangesRadio(stored, channel);

    /// <inheritdoc />
    public Task<string?> SaveChannelAsync(Channel? stored, Channel channel) => _zones.SaveChannelAsync(stored, channel);

    /// <inheritdoc />
    public Task<string?> DeleteChannelAsync(Channel stored) => _zones.DeleteChannelAsync(stored);

    /// <inheritdoc />
    public Task<string?> TakeChannelAsync(Channel channel) => _zones.TakeChannelAsync(channel);

    /// <inheritdoc />
    public Task RelistAsync(double frequency) => _zones.RelistAsync(frequency);
}
