using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class RecordingCleanupServiceTests
{
    private const long Threshold = 1000;
    private readonly Mock<IDatabase> _db = new();
    private readonly List<string> _deleted = new();
    private int _nextId;

    /// <summary>Free space reported by the fake disk: grows by <see cref="_freedPerDelete"/> per deletion.</summary>
    private long _free;
    private long _freedPerDelete;
    private int _available = int.MaxValue;

    public RecordingCleanupServiceTests()
    {
        _db.Setup(d => d.GetOldestTransmissionIdsAsync(It.IsAny<int>())).ReturnsAsync((int limit) =>
        {
            var n = Math.Min(limit, _available - _deleted.Count);
            return Enumerable.Range(0, Math.Max(0, n)).Select(_ => $"t{_nextId++}").ToList();
        });
        _db.Setup(d => d.DeleteTransmissionAsync(It.IsAny<string>())).Returns((string id) =>
        {
            _deleted.Add(id);
            _free += _freedPerDelete;
            return Task.FromResult(true);
        });
    }

    private RecordingCleanupService Create(long? minFree = Threshold)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Recording:MinFreeDiskBytes"] = minFree?.ToString(),
        }).Build();
        return new RecordingCleanupService(_db.Object, NullLogger<RecordingCleanupService>.Instance, config, () => _free);
    }

    [Fact]
    public async Task EnoughSpace_DeletesNothing()
    {
        _free = Threshold;
        await Create().EnforceFreeSpaceAsync(default);

        Assert.Empty(_deleted);
        _db.Verify(d => d.GetOldestTransmissionIdsAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task UnknownFreeSpace_DeletesNothing()
    {
        _free = -1;
        await Create().EnforceFreeSpaceAsync(default);
        Assert.Empty(_deleted);
    }

    [Fact]
    public async Task LowSpace_DeletesWholeBatchesUntilRecovered()
    {
        // 30 deletions are needed; deletion goes in batches of 25, so two batches run.
        _free = Threshold - 30;
        _freedPerDelete = 1;
        var service = Create();

        await service.EnforceFreeSpaceAsync(default);

        Assert.Equal(50, _deleted.Count);
        Assert.Equal(50, service.TotalPurged);
    }

    [Fact]
    public async Task StopsWhenNothingDeletableIsLeft()
    {
        _free = 0;
        _available = 10;

        await Create().EnforceFreeSpaceAsync(default);

        Assert.Equal(10, _deleted.Count);
    }

    [Fact]
    public async Task CapsDeletionsPerTick()
    {
        _free = 0; // never recovers
        await Create().EnforceFreeSpaceAsync(default);
        Assert.Equal(1000, _deleted.Count);
    }

    [Fact]
    public async Task Cancellation_StopsBeforeTheNextBatch()
    {
        _free = 0;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Create().EnforceFreeSpaceAsync(cts.Token);

        Assert.Empty(_deleted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-5L)]
    public async Task MissingOrInvalidThreshold_DefaultsToTwoGigabytes(long? configured)
    {
        _free = 2L * 1024 * 1024 * 1024 - 1;
        _available = 1;

        await Create(configured).EnforceFreeSpaceAsync(default);

        Assert.Single(_deleted);
    }
}
