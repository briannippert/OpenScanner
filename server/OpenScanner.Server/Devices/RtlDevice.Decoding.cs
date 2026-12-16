using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using OpenScanner.Server.Audio;
using OpenScanner.Server.DSP;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Devices;

// The channel a hopping or held dongle is locked to: its decoder, activity and timeouts.
public partial class RtlDevice
{
    internal void LockOn(Channel channel, double? detectedDb = null)
    {
        _logger.LogInformation($"Locked on to {channel.AlphaTag} ({channel.Frequency} MHz)");

        UpdateState(_state with 
        { 
            Status = _manualOverride ? "MONITORING" : "RECEIVING",
            CurrentFrequency = channel.Frequency,
            CurrentChannel = channel,
            CurrentSignalDb = detectedDb,
            IsAudioStreaming = true,
            ParallelChannels = null
        });

        // Brief delay to let the USB device release after scanner stop before decoder claims it
        Task.Delay(150).ContinueWith(_ => {
            // Guard: only start if we're still locked to this channel
            if (_state.Status != "RECEIVING" && _state.Status != "MONITORING") return;
            if (_state.CurrentChannel?.Frequency != channel.Frequency) return;
            StartDecoding(channel);
        });

        // Safety timeout — DMR needs more time to sync (TDMA framing + AMBE vocoder)
        if (!_manualOverride)
        {
            int initialTimeout = channel.Mode == "DMR" ? 20000 : 10000;
            RestartSessionTimeout(initialTimeout);
        }
    }

    private void RestartSessionTimeout(int ms)
    {
        _sessionTimeoutCts?.Cancel();
        _sessionTimeoutCts = new CancellationTokenSource();
        var token = _sessionTimeoutCts.Token;

        Task.Delay(ms, token).ContinueWith(_ => 
        {
            if (!token.IsCancellationRequested)
            {
                // If we are currently recording, don't timeout
                if (IsRecordingLockedChannel) return;

                _logger.LogInformation("Session timeout (no data), resuming scan...");
                StopDecoding();
                UpdateState(_state with { Status = "IDLE" });
                StartScanning();
            }
        });
    }

    private void StopDecoding()
    {
        _decodeCts?.Cancel();
        // The recording is stopped here, so its pending stop timer must not fire into the next
        // channel's recording.
        _activityTimeout.Cancel();
        ClearEncryptedCall();
        if (_state.CurrentChannel != null)
        {
            _recordingService.StopParallelRecording(_state.CurrentChannel.Frequency, _lastDetectedTone);
            // Clear the detected tone so it doesn't bleed onto the next transmission.
            _lastDetectedTone = null;
        }
        if (_lockedAudioFrequency is double locked)
        {
            _mixer.Close(locked);
            _toneDetector.ResetStream(locked);
            _lockedAudioFrequency = null;
        }

        if (_currentDecoder != null)
        {
            _currentDecoder.Stop();
            _currentDecoder = null;
        }
        
        // Clear the pre-roll buffer when leaving a channel so that stale audio from
        // the outgoing frequency cannot bleed into the next transmission's recording.
        lock (_preRollBuffer)
        {
            _preRollBuffer.Clear();
        }
    }

    private void StartDecoding(Channel channel)
    {
        StopDecoding();

        // Reset per-call state for the new channel.
        UpdateState(_state with { SourceID = null, TargetID = null, SpeakerChain = null });
        
        _decodeCts = new CancellationTokenSource();
        var token = _decodeCts.Token;

        try 
        {
            _currentDecoder = string.Equals(channel.Mode, "P25", StringComparison.OrdinalIgnoreCase)
                && (channel.P25Demodulation is "auto" or "lsm" || channel.Bandwidth == Channel.NarrowP25)
                ? new IqCaptureDecoder(_logger, _decoderFactory)
                : _decoderFactory.GetDecoder(channel.Mode);
            // The decoder runs its own capture, so it needs the same front-end settings as the
            // wideband scan that found the signal — otherwise the scanner detects at one gain
            // and listens at another.
            _currentDecoder.Tuning = CurrentTuning(channel);
            var filter = ChannelPipeline.CreateNoiseReducer(channel);
            if (_currentDecoder is InProcessAnalogDecoder analog)
            {
                analog.SquelchDb = _state.Squelch ?? DefaultSquelchSnrDb;
                // Monitor audio goes to the live stream only.
                var monitorFilter = ChannelPipeline.CreateNoiseReducer(channel);
                analog.OnMonitorAudio += chunk => _mixer.Enqueue(channel.Frequency,
                    monitorFilter?.Process(chunk, _db.NfmNoiseReduction) ?? chunk);
            }

            _lockedAudioFrequency = channel.Frequency;
            _mixer.Open(channel.Frequency);

            _currentDecoder.OnAudio += (chunk) => 
            {
                var original = chunk;
                chunk = filter?.Process(chunk, _db.NfmNoiseReduction) ?? chunk;

                // Maintain pre-roll buffer
                lock (_preRollBuffer)
                {
                    _preRollBuffer.AddLast(chunk);
                    long currentSize = 0;
                    foreach (var b in _preRollBuffer) currentSize += b.Length;
                    while (currentSize > PreRollMaxBytes && _preRollBuffer.First != null)
                    {
                        currentSize -= _preRollBuffer.First.Value.Length;
                        _preRollBuffer.RemoveFirst();
                    }
                }

                // Analyze for Fire Tone Outs and MDC1200 signaling. The tone detector is shared
                // with other SDRs, so this channel gets its own keyed stream.
                _toneDetector.ProcessAudio(original, channel.Frequency);
                _mdc.ProcessAudio(original);
                _mixer.Enqueue(channel.Frequency, chunk);

                _recordingService.ProcessAudio(channel.Frequency, chunk);

                if (IsRecordingLockedChannel)
                {
                    ResetActivityTimeout(); 
                }
            };

            _currentDecoder.OnActivity += (src, tgt, tone) => HandleActivity(channel, src, tgt, tone);
            _currentDecoder.OnEncrypted += (label) => HandleEncrypted(channel, label);
            _currentDecoder.OnMetadata += (line) => LogDecoderMetadata(channel.AlphaTag, line);

            // Start safely
            Task.Run(async () => 
            {
                try 
                {
                    await _currentDecoder.StartAsync(channel, token);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Decoder error");
                    if (_state.Status == "RECEIVING") UpdateState(_state with { Status = "IDLE" });
                }
            }, token);
        }
        catch (Exception ex)
        {
             _logger.LogError(ex, "Failed to initialize decoder");
             return;
        }
    }

    private void ClearEncryptedCall()
    {
        _encryptedLeaveTimer.Cancel();
        _encryptedLabelTimer.Cancel();
        if (_state.EncryptedCall != null) UpdateState(_state with { EncryptedCall = null });
    }

    /// <summary>
    /// An encrypted call with no key is on the locked channel. Label it and drop anything recorded
    /// of it before it was identified; a scan then moves on, and skips the channel for a while so it
    /// doesn't lock straight back on to the same call. A manual hold stays.
    /// </summary>
    private void HandleEncrypted(Channel channel, string label)
    {
        if (_state.CurrentChannel == null || Math.Abs(_state.CurrentChannel.Frequency - channel.Frequency) > 0.001) return;

        if (_recordingService.IsChannelRecording(channel.Frequency))
        {
            _activityTimeout.Cancel();
            _recordingService.StopEncryptedRecording(channel.Frequency, _lastDetectedTone);
            _lastDetectedTone = null;
        }
        lock (_preRollBuffer) _preRollBuffer.Clear();

        if (_state.EncryptedCall != label)
        {
            _logger.LogInformation("Encrypted call on {Channel}: {Label}", channel.AlphaTag, label);
            UpdateState(_state with { EncryptedCall = label, Status = _manualOverride ? "MONITORING" : _state.Status });
        }
        _encryptedLabelTimer.Arm(EncryptedLabelMs, ClearEncryptedCall);

        if (_manualOverride || _encryptedLeaveTimer.IsArmed) return;
        _encryptedLeaveTimer.Arm(EncryptedStayMs, () =>
        {
            if (_manualOverride || _state.CurrentChannel?.Frequency != channel.Frequency) return;
            AvoidFrequency(channel.Frequency, EncryptedSkipSeconds);
        });
    }

    private void ResetActivityTimeout()
    {
        // Throttle updates to avoid task thrashing (e.g. max 2 times per second)
        if ((DateTime.UtcNow - _lastActivityReset).TotalMilliseconds < 500) return;
        _lastActivityReset = DateTime.UtcNow;
        ScheduleStopTimeout();
    }

    // (Re)schedule the timer that finalizes the current transmission once audio
    // stops. Normally 2s of silence ends a transmission; once a fire tone-out has
    // been detected for this transmission we wait ToneHoldMs of silence instead,
    // so the tone and the following dispatch voice are captured as a single
    // transmission (with the speech available to transcribe). Because this timer
    // is re-armed on every audio chunk, the hold is measured from the last audio
    // — i.e. from when the tone actually ends — not from when it was detected.
    private void ScheduleStopTimeout()
    {
        if (!_manualOverride)
        {
            RestartSessionTimeout(5000); // 5s hang time
        }

        bool withinToneHold = _lastDetectedTone != null;
        int stopDelayMs = withinToneHold ? ToneHoldMs : ActivityTimeoutMs;

        // Armed from the decoder audio callback, HandleActivity and the tone detector at once;
        // ActivityTimer guarantees a superseded arm can't fire and cut the recording early.
        _activityTimeout.Arm(stopDelayMs, () =>
        {
            if (_state.CurrentChannel != null)
            {
                _recordingService.StopParallelRecording(_state.CurrentChannel.Frequency, _lastDetectedTone);
                // Clear the detected tone so it doesn't bleed onto the next transmission.
                _lastDetectedTone = null;
            }

            if (_manualOverride) UpdateState(_state with { Status = "MONITORING" });
        });
    }

    private void HandleActivity(Channel originChannel, int? src = null, int? tgt = null, string? tone = null)
    {
        // STRICT ATTRIBUTION: Ignore activity if we have moved to a different channel
        if (_state.CurrentChannel == null || Math.Abs(_state.CurrentChannel.Frequency - originChannel.Frequency) > 0.001) return;

        // A playable call has taken over from an encrypted one.
        ClearEncryptedCall();

        // Capture the previous source ID before UpdateState overwrites it.
        var prevSourceID = _state.SourceID;

        // Build the live speaker chain for the UI: append when the talker changes.
        string? updatedChain = _state.SpeakerChain;
        if (src.HasValue && src != prevSourceID)
        {
            updatedChain = updatedChain == null
                ? src.Value.ToString()
                : $"{updatedChain} → {src.Value}";
        }

        // Valid Activity detected
        if (_state.Status != "RECEIVING" || 
            (src.HasValue && _state.SourceID != src) || 
            (tone != null && _state.CurrentTone != tone))
        {
            UpdateState(_state with { 
                Status = "RECEIVING", 
                SourceID = src ?? _state.SourceID, 
                TargetID = tgt ?? _state.TargetID,
                SpeakerChain = updatedChain,
                CurrentTone = tone ?? _state.CurrentTone,
                LastTranscription = null 
            });
        }

        // Emergency calls route the tone to _lastDetectedTone so it is persisted
        // to the DB (normally only fire tones flow through that path).
        bool newEmergency = tone == "EMRG" && _lastDetectedTone != "EMRG";
        if (newEmergency)
            _lastDetectedTone = "EMRG";
        
        // Start recording if not already started. Recordings are keyed by channel so that
        // several SDRs can each record what they are locked on to at the same time.
        var freq = originChannel.Frequency;
        if (!_recordingService.IsChannelRecording(freq))
        {
            _recordingService.StartParallelRecording(originChannel, src, tgt, _preRollBuffer);
            // Clear the pre-roll buffer after flushing it into the recording so that
            // subsequent transmissions do not inherit audio from this one.
            lock (_preRollBuffer)
            {
                _preRollBuffer.Clear();
            }
        }
        else if (src.HasValue)
        {
            if (!prevSourceID.HasValue)
            {
                // Late-arriving IDs — first activity event fired before dsd-fme emitted TGT/SRC.
                _recordingService.UpdateSourceTarget(freq, src, tgt);
            }
            else if (src != prevSourceID)
            {
                // Talker changed — append to the speaker chain within the same recording.
                _recordingService.AppendSpeaker(freq, src.Value);
            }
        }
        else if (tgt.HasValue && !prevSourceID.HasValue)
        {
            _recordingService.UpdateSourceTarget(freq, null, tgt);
        }

        // Once per transmission, after the recording exists so the event links to it.
        if (newEmergency)
            RaiseEmergencyEvent(originChannel, src, _recordingService.RecordingIdFor(freq));

        ResetActivityTimeout();
    }
}
