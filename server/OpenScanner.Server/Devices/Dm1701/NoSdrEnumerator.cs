using OpenScanner.Server.Models;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>Lists no dongles, for a receiver that isn't an SDR.</summary>
public class NoSdrEnumerator : IDeviceEnumerator
{
    /// <inheritdoc />
    public Task<IReadOnlyList<SdrDeviceInfo>> EnumerateAsync(CancellationToken token = default) =>
        Task.FromResult<IReadOnlyList<SdrDeviceInfo>>(Array.Empty<SdrDeviceInfo>());
}
