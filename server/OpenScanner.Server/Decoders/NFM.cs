using Microsoft.Extensions.Logging;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Analog FM voice (both "NFM" and "FM"; the channel's bandwidth picks narrow or wide), received
/// in process. See <see cref="InProcessAnalogDecoder"/>.
/// </summary>
public class NFM : InProcessAnalogDecoder
{
    public NFM(ILogger<NFM> logger) : base(logger)
    {
    }
}
