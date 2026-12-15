using Microsoft.Extensions.Logging;
using OpenScanner.Server.Devices;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Hop-mode analog receiver built on the same DSP as parallel FastScan: rtl_sdr captures
/// 960 kS/s of raw IQ and a single <see cref="ChannelPipeline"/> channelizes, demodulates,
/// filters and squelches it in process.
///
/// <para>This replaced an <c>rtl_fm</c> pipeline that sounded noticeably worse. That pipeline:
/// <list type="bullet">
/// <item>demodulated NFM over a 48 kHz bandwidth, about four times wider than the channel;</item>
/// <item>had no de-emphasis or voice filtering;</item>
/// <item>made up for its low output with 3x gain and hard clipping;</item>
/// <item>squelched at a fixed raw level of 50 that ignored the user's squelch setting and
/// depended on tuner gain. When noise sat above that level it recorded static for as long as
/// it stayed locked on.</item>
/// </list>
/// Running both scan modes through one chain means a fix to one is a fix to both.</para>
/// </summary>
public abstract class InProcessAnalogDecoder(ILogger logger) : IqCaptureDecoder(logger, null)
{
}
