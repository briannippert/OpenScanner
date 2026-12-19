using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using System.Text.Json;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controller for managing scanner channels and real-time control.
/// </summary>
[ApiController]
[Route("api")]
[Produces("application/json")]
public class ScannerController : ControllerBase
{
    private readonly IDatabase _db;
    private readonly IRadioSource _radio;

    public ScannerController(IDatabase db, IRadioSource radio)
    {
        _db = db;
        _radio = radio;
    }

    /// <summary>
    /// Retrieves all configured radio channels.
    /// </summary>
    /// <returns>A list of channels.</returns>
    [HttpGet("channels")]
    [ProducesResponseType(typeof(IEnumerable<Channel>), StatusCodes.Status200OK)]
    public async Task<IEnumerable<Channel>> GetAllChannels()
    {
        return await _db.GetAllChannelsAsync();
    }

    /// <summary>
    /// Adds a new radio channel.
    /// </summary>
    /// <param name="channel">The channel details.</param>
    /// <returns>The created channel with its ID.</returns>
    [HttpPost("channels")]
    [ProducesResponseType(typeof(Channel), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AddChannel(Channel channel)
    {
        if (ChannelKeyValidator.Apply(channel, stored: null) is string keyError) return BadRequest(keyError);
        if (channel.GroupId.HasValue)
        {
            using var conn = _db.GetConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM scan_groups WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", channel.GroupId.Value);
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 0) return BadRequest("Unknown scan group.");
        }

        if (ChooseReceiver(channel, stored: null) is string receiverError) return Failed(receiverError);
        if (P25SettingsValidator.Apply(channel) is string p25Error) return BadRequest(p25Error);
        if (Duplicate(channel, await _db.GetAllChannelsAsync()) is string duplicate) return Failed(duplicate);

        if (channel.IsOnRadio && _radio is IZoneReceiver receiver)
            return await receiver.SaveChannelAsync(null, channel) is string error
                ? Failed(error)
                : CreatedAtAction(nameof(GetAllChannels), new { id = channel.Id }, channel);

        channel.ApplyNewChannelDefaults();
        var id = await _db.AddChannelAsync(channel);
        channel.Id = id;
        _radio.ReloadChannels();
        return CreatedAtAction(nameof(GetAllChannels), new { id }, channel);
    }

    /// <summary>
    /// Updates an existing channel.
    /// </summary>
    /// <param name="id">The ID of the channel to update.</param>
    /// <param name="channel">The updated channel details.</param>
    [HttpPut("channels/{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateChannel(int id, Channel channel)
    {
        channel.Id = id;

        // Clients never see saved keys, so merge them back in before the row is overwritten.
        var all = (await _db.GetAllChannelsAsync()).ToList();
        var stored = all.FirstOrDefault(c => c.Id == id);
        if (ChannelKeyValidator.Apply(channel, stored) is string keyError) return BadRequest(keyError);
        if (ChooseReceiver(channel, stored) is string receiverError) return Failed(receiverError);
        if (P25SettingsValidator.Apply(channel) is string p25Error) return BadRequest(p25Error);
        if ((stored == null || !SameFrequency(stored, channel)) && Duplicate(channel, all) is string duplicate) return Failed(duplicate);
        bool moved = stored != null && stored.IsOnRadio != channel.IsOnRadio;

        if (channel.GroupId.HasValue)
        {
            using var conn = _db.GetConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT avoid FROM scan_groups WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", channel.GroupId.Value);
            var groupAvoid = await cmd.ExecuteScalarAsync();
            if (groupAvoid == null) return BadRequest("Unknown scan group.");
            channel.GroupAvoid = Convert.ToInt32(groupAvoid) != 0;
        }
        else channel.GroupAvoid = false;

        // A channel that is avoided, or given to another receiver, can't stay held
        if (channel.Avoid || channel.GroupAvoid || moved)
        {
            var state = _radio.GetState();
            if (state.ManualHoldFrequency.HasValue && Math.Abs(state.ManualHoldFrequency.Value - channel.Frequency) < 0.0001)
            {
                _radio.ResumeScan();
            }
        }

        var receiver = _radio as IZoneReceiver;
        if (stored != null && receiver != null && channel.IsOnRadio)
        {
            if (moved) return await receiver.TakeChannelAsync(channel) is string refused ? Failed(refused) : Ok();
            if (receiver.ChangesRadio(stored, channel))
                return await receiver.SaveChannelAsync(stored, channel) is string error ? Failed(error) : Ok();
        }

        await _db.UpdateChannelAsync(channel);
        _radio.ReloadChannels();
        // An SDR's channel that went to another frequency leaves the old one to the radio's zone.
        if (stored != null && receiver != null && !SameFrequency(stored, channel)) await receiver.RelistAsync(stored.Frequency);
        return Ok();
    }

    /// <summary>
    /// Settles which receiver the channel belongs to. There is a choice only when a DM-1701 and SDRs run together;
    /// otherwise it keeps what it has. Returns a message when the request names no such receiver.
    /// </summary>
    private string? ChooseReceiver(Channel channel, Channel? stored)
    {
        var receiver = _radio as IZoneReceiver;
        if (receiver?.HasSdr != true)
            channel.Receiver = stored != null ? stored.Receiver : receiver != null ? Channel.OnDm1701 : Channel.OnSdr;
        else
            channel.Receiver ??= stored?.Receiver ?? Channel.OnSdr;
        return channel.Receiver is null or Channel.OnDm1701 or Channel.OnSdr ? null : "Unknown receiver.";
    }

    /// <summary>A frequency can be listed once, whichever receiver it is on. Returns a message when another channel has it.</summary>
    private string? Duplicate(Channel channel, IEnumerable<Channel> all)
    {
        if (all.FirstOrDefault(c => c.Id != channel.Id && SameFrequency(c, channel)) is not { } other) return null;
        var message = $"{other.AlphaTag} is already on that frequency.";
        return other.IsOnRadio != channel.IsOnRadio ? $"{message} To change what listens to it, edit that channel." : message;
    }

    private static bool SameFrequency(Channel a, Channel b) => Math.Abs(a.Frequency - b.Frequency) < 0.00005;

    /// <summary>
    /// Deletes a channel.
    /// </summary>
    /// <param name="id">The ID of the channel to delete.</param>
    [HttpDelete("channels/{id}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DeleteChannel(int id)
    {
        var receiver = _radio as IZoneReceiver;
        var stored = receiver == null ? null : (await _db.GetAllChannelsAsync()).FirstOrDefault(c => c.Id == id);
        if (stored is { IsOnRadio: true })
            return await receiver!.DeleteChannelAsync(stored) is string error ? Failed(error) : Ok();

        await _db.DeleteChannelAsync(id);
        _radio.ReloadChannels();
        if (stored != null) await receiver!.RelistAsync(stored.Frequency);
        return Ok();
    }

    /// <summary>A plain-text 400, which the client shows to the user.</summary>
    private static ContentResult Failed(string message) =>
        new() { StatusCode = StatusCodes.Status400BadRequest, ContentType = "text/plain", Content = message };

    /// <summary>
    /// Retrieves the current real-time state of the scanner.
    /// </summary>
    /// <returns>The current <see cref="ScannerState"/>.</returns>
    [HttpGet("scanner")]
    [ProducesResponseType(typeof(ScannerState), StatusCodes.Status200OK)]
    public ScannerState GetStatus() => _radio.GetState();

    /// <summary>
    /// Turns the scanner on (start) or off (stop).
    /// </summary>
    /// <param name="request">Whether the scanner should be enabled.</param>
    [HttpPut("scanner/power")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult SetPower([FromBody] PowerRequest request)
    {
        if (request.Enabled) _radio.Start();
        else _radio.Stop();
        return Ok();
    }

    /// <summary>
    /// Holds the scanner on a specific frequency, un-avoiding it if necessary.
    /// </summary>
    /// <param name="request">The frequency to hold, in MHz.</param>
    [HttpPut("scanner/hold")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Hold([FromBody] HoldRequest request)
    {
        await HoldFrequencyInternal(request.Frequency);
        return Ok();
    }

    /// <summary>
    /// Releases any active hold and resumes normal scanning.
    /// </summary>
    [HttpDelete("scanner/hold")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult ReleaseHold()
    {
        _radio.ResumeScan();
        return Ok();
    }

    /// <summary>
    /// Sets the squelch threshold.
    /// </summary>
    /// <param name="request">The squelch threshold, in dB of SNR above the noise floor.</param>
    [HttpPut("scanner/squelch")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult SetSquelch([FromBody] SquelchRequest request)
    {
        _radio.SetSquelch(request.Value);
        return Ok();
    }

    /// <summary>
    /// Monitor: holds the squelch open on an analog channel for a few seconds, so it can be
    /// heard with no signal strong enough to open it. Live audio only; nothing is recorded.
    /// </summary>
    /// <param name="request">The channel frequency (MHz) and how long to monitor, in seconds
    /// (0 ends monitoring; capped at <see cref="MaxMonitorSeconds"/>).</param>
    /// <response code="200">Monitoring started or stopped.</response>
    /// <response code="409">No SDR is receiving that channel. In hop mode, hold it first.</response>
    [HttpPost("scanner/monitor")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public IActionResult Monitor([FromBody] MonitorRequest request)
    {
        double seconds = Math.Clamp(request.Seconds ?? DefaultMonitorSeconds, 0, MaxMonitorSeconds);
        if (!_radio.Monitor(request.Frequency, TimeSpan.FromSeconds(seconds)))
            return Conflict(new { error = "That channel isn't being received right now. Hold it first, then monitor." });
        return Ok(new { frequency = request.Frequency, seconds });
    }

    /// <summary>Monitor duration when the request doesn't give one.</summary>
    public const double DefaultMonitorSeconds = 5;

    /// <summary>Longest a single monitor request holds the squelch open.</summary>
    public const double MaxMonitorSeconds = 60;

    /// <summary>
    /// Sets the RTL-SDR tuner gain.
    /// </summary>
    /// <param name="request">The tuner gain, in dB (0 = AUTO/AGC).</param>
    [HttpPut("scanner/gain")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult SetGain([FromBody] GainRequest request)
    {
        _radio.SetGain(request.Value);
        return Ok();
    }

    /// <summary>
    /// Sets the crystal frequency error correction.
    /// </summary>
    /// <param name="request">The correction, in parts per million.</param>
    [HttpPut("scanner/ppm")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult SetPpm([FromBody] PpmRequest request)
    {
        _radio.SetPpm(request.Value);
        return Ok();
    }

    /// <summary>
    /// Temporarily avoids a frequency for a given duration.
    /// </summary>
    /// <param name="request">The frequency to avoid and how long to avoid it.</param>
    [HttpPost("scanner/avoids")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public IActionResult AddAvoid([FromBody] AvoidRequest request)
    {
        _radio.AvoidFrequency(request.Frequency, request.Duration);
        return Accepted();
    }

    /// <summary>
    /// Starts recording raw IQ data to a file.
    /// </summary>
    /// <param name="request">An optional label for the dump filename.</param>
    [HttpPost("scanner/iq-dump")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult StartIqDump([FromBody] IqDumpRequest? request)
    {
        _radio.StartDumping(request?.Label ?? "sample");
        return Ok();
    }

    /// <summary>
    /// Stops recording raw IQ data.
    /// </summary>
    [HttpDelete("scanner/iq-dump")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult StopIqDump()
    {
        _radio.StopDumping();
        return Ok();
    }

    /// <summary>
    /// Starts high-bandwidth RF spectrum debug mode.
    /// </summary>
    /// <param name="request">The center frequency (MHz) and optional hardware gain (dB).</param>
    [HttpPost("scanner/debug-spectrum")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult StartDebugSpectrum([FromBody] DebugSpectrumRequest request)
    {
        _radio.StartDebugSpectrum(request.Frequency, request.Gain, request.DeviceId);
        return Ok();
    }

    /// <summary>
    /// Reads a numeric "value" from a loose-typed command body, accepting either a JSON
    /// number or a numeric string (older clients send the latter).
    /// </summary>
    private static bool TryReadValue(JsonElement body, out double value)
    {
        value = 0;
        if (!body.TryGetProperty("value", out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.Number)
        {
            value = prop.GetDouble();
            return true;
        }
        return double.TryParse(prop.GetString(), out value);
    }

    /// <summary>
    /// Holds the scanner on a frequency, un-avoiding a matching channel first.
    /// </summary>
    private async Task HoldFrequencyInternal(double frequency)
    {
        var channels = await _db.GetAllChannelsAsync();
        foreach (var ch in channels)
        {
            if (Math.Abs(ch.Frequency - frequency) < 0.0001)
            {
                if (ch.Avoid)
                {
                    ch.Avoid = false;
                    await _db.UpdateChannelAsync(ch);
                    _radio.ReloadChannels();
                }
                break;
            }
        }
        _radio.HoldFrequency(frequency);
    }

    /// <summary>
    /// Sends a direct control command to the scanner service.
    /// </summary>
    /// <remarks>
    /// Deprecated: use the resource-oriented <c>/api/scanner/*</c> endpoints instead.
    /// This action-dispatch endpoint is retained for backward compatibility.
    /// </remarks>
    /// <param name="body">JSON payload with 'action' (start, stop, scan, hold, set_squelch) and optional parameters.</param>
    [HttpPost("control")]
    [Obsolete("Use the resource-oriented /api/scanner/* endpoints instead.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ControlScanner([FromBody] JsonElement body)
    {
        Response.Headers.Append("Deprecation", "true");
        Response.Headers.Append("Link", "</api/scanner>; rel=\"successor-version\"");
        if (!body.TryGetProperty("action", out var actionProp))
            return BadRequest("Action is required");

        var action = actionProp.GetString();
        
        switch (action)
        {
            case "start": _radio.Start(); break;
            case "stop": _radio.Stop(); break;
            case "scan": _radio.ResumeScan(); break;
            case "avoid":
                double? avoidFreq = null;
                double avoidDuration = 10; // Default 10 seconds

                if (body.TryGetProperty("frequency", out var af) && af.ValueKind == JsonValueKind.Number)
                    avoidFreq = af.GetDouble();
                else if (body.TryGetProperty("frequency", out var afs) && double.TryParse(afs.GetString(), out var afd))
                    avoidFreq = afd;

                if (body.TryGetProperty("duration", out var dur) && dur.ValueKind == JsonValueKind.Number)
                    avoidDuration = dur.GetDouble();

                if (avoidFreq.HasValue)
                {
                    _radio.AvoidFrequency(avoidFreq.Value, avoidDuration);
                }
                break;
            case "hold": 
                double? targetFreq = null;
                if (body.TryGetProperty("frequency", out var f) && f.ValueKind == JsonValueKind.Number)
                    targetFreq = f.GetDouble();
                else if (body.TryGetProperty("frequency", out var fs) && double.TryParse(fs.GetString(), out var fd))
                    targetFreq = fd;
                
                if (targetFreq.HasValue)
                {
                    await HoldFrequencyInternal(targetFreq.Value);
                }
                break;
            case "set_squelch":
                if (TryReadValue(body, out var squelchValue)) _radio.SetSquelch(squelchValue);
                break;
            case "set_gain":
                if (TryReadValue(body, out var gainValue)) _radio.SetGain(gainValue);
                break;
            case "set_ppm":
                if (TryReadValue(body, out var ppmValue)) _radio.SetPpm(ppmValue);
                break;
            case "start_dump":
                if (body.TryGetProperty("label", out var labelProp))
                    _radio.StartDumping(labelProp.GetString() ?? "sample");
                else
                    _radio.StartDumping("sample");
                break;
            case "stop_dump":
                _radio.StopDumping();
                break;
            case "debug_spectrum":
                double? debugFreq = null;
                double? debugGain = null;

                if (body.TryGetProperty("frequency", out var df) && df.ValueKind == JsonValueKind.Number)
                    debugFreq = df.GetDouble();
                else if (body.TryGetProperty("frequency", out var dfs) && double.TryParse(dfs.GetString(), out var dfd))
                    debugFreq = dfd;

                if (body.TryGetProperty("value", out var gv) && gv.ValueKind == JsonValueKind.Number)
                    debugGain = gv.GetDouble();
                else if (body.TryGetProperty("gain", out var gs) && double.TryParse(gs.GetString(), out var gd))
                    debugGain = gd;

                if (debugFreq.HasValue)
                {
                    _radio.StartDebugSpectrum(debugFreq.Value, debugGain);
                }
                break;
            default:
                return BadRequest($"Unknown action: {action}");
        }
        return Ok();
    }
}

/// <summary>Request to turn the scanner on or off.</summary>
public record PowerRequest(bool Enabled);

/// <summary>Request to hold the scanner on a frequency (MHz).</summary>
public record HoldRequest(double Frequency);

/// <summary>Request to monitor (open the squelch on) a channel for a while.</summary>
/// <param name="Frequency">Channel frequency in MHz.</param>
/// <param name="Seconds">How long, in seconds; null for the default, 0 to stop.</param>
public record MonitorRequest(double Frequency, double? Seconds = null);

/// <summary>Request to set the squelch threshold (dB of SNR above the noise floor).</summary>
public record SquelchRequest(double Value);

/// <summary>Request to set the RTL-SDR tuner gain (dB; 0 = AUTO/AGC).</summary>
public record GainRequest(double Value);

/// <summary>Request to set the crystal frequency error correction (ppm).</summary>
public record PpmRequest(double Value);

/// <summary>Request to temporarily avoid a frequency (MHz) for a duration (seconds).</summary>
public record AvoidRequest(double Frequency, double Duration = 10);

/// <summary>Request to start an IQ dump with an optional filename label.</summary>
public record IqDumpRequest(string? Label = null);

/// <summary>Request to start RF spectrum debug mode at a center frequency (MHz) with optional gain (dB).</summary>
public record DebugSpectrumRequest(double Frequency, double? Gain = null, string? DeviceId = null);
