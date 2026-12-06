using Microsoft.Extensions.Logging;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Analog AM voice (airband), received in process. See <see cref="InProcessAnalogDecoder"/>.
/// </summary>
public class AM : InProcessAnalogDecoder
{
    public AM(ILogger<AM> logger) : base(logger)
    {
    }
}
