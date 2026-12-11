using OpenScanner.Server.Models;

namespace OpenScanner.Server.Interfaces;

/// <summary>A radio whose GPS scan channels live in a dedicated codeplug zone.</summary>
public interface IGpsZoneReceiver
{
    Task RestoreGpsZoneAsync();
    Task<(int Count, int Capacity)> UpdateGpsZoneAsync(IReadOnlyList<Channel> channels);
}
