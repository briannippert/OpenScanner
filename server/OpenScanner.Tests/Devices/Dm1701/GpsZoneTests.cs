using System.Buffers.Binary;
using System.Text;
using Moq;
using OpenScanner.Server.Devices.Dm1701;
using OpenScanner.Server.Models;

namespace OpenScanner.Tests;

public class GpsZoneTests
{
    [Fact]
    public async Task CreatesGpsZoneAndPreservesUserChannelsOnRefresh()
    {
        var image = new byte[0xA8000]; var tags = new Dictionary<int, byte[]>();
        image[0x8010] = 1; Encoding.ASCII.GetBytes("HOME").CopyTo(image, 0x8030);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x8040, 2), 1); image[0x3780] = 1;
        Encoding.ASCII.GetBytes("HOME CH").CopyTo(image, 0x3790);
        var client = new Mock<IDm1701Client>();
        client.Setup(c => c.ReadBlockAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((int address, CancellationToken _) => image.AsSpan(address, 4096).ToArray());
        client.Setup(c => c.WriteBlocksAsync(It.IsAny<IReadOnlyDictionary<int, byte[]>>(), It.IsAny<CancellationToken>())).Callback<IReadOnlyDictionary<int, byte[]>, CancellationToken>((blocks, _) => { foreach (var (address, data) in blocks) data.CopyTo(image, address); }).Returns(Task.CompletedTask);
        client.Setup(c => c.GetChannelTagAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((int number, CancellationToken _) => tags.GetValueOrDefault(number));
        client.Setup(c => c.SetChannelTagAsync(It.IsAny<int>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>())).Callback<int, byte[]?, CancellationToken>((n, tag, _) => { if (tag == null) tags.Remove(n); else tags[n] = tag; }).Returns(Task.CompletedTask);
        Channel Ch(double frequency, string name) => new(frequency, name, "", "NFM");
        var first = await new Dm1701Codeplug(client.Object, default).SyncGpsZoneAsync([Ch(155, "DISCOVERED")], []);
        Assert.Single(first.Owned); Assert.Equal(80, first.Capacity);
        Assert.Equal("GPS", Encoding.ASCII.GetString(image, 0x8030 + 0xB0, 3));
        var unchanged = await new Dm1701Codeplug(client.Object, default).SyncGpsZoneAsync([Ch(155, "DISCOVERED")], first.Owned);
        Assert.False(unchanged.Changed);
        await new Dm1701Codeplug(client.Object, default).AddAsync(1, "GPS", Ch(156, "USER"));
        var refreshed = await new Dm1701Codeplug(client.Object, default).SyncGpsZoneAsync([Ch(157, "NEW")], first.Owned);
        Assert.Equal(2, refreshed.Count); Assert.Single(refreshed.Owned);
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(0x8040, 2)));
        var gpsAddress = 0x8030 + 0xB0 + 16;
        var userNumber = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(gpsAddress, 2));
        Assert.Equal("USER", Encoding.ASCII.GetString(image, 0x3790 + (userNumber - 1) * 56, 4));
        var modifiedNumber = refreshed.Owned[0].Number;
        image[0x3790 + (modifiedNumber - 1) * 56] = (byte)'X';
        var again = await new Dm1701Codeplug(client.Object, default).SyncGpsZoneAsync([Ch(158, "NEXT")], refreshed.Owned);
        Assert.Equal(3, again.Count);
        Assert.Equal((byte)'X', image[0x3790 + (modifiedNumber - 1) * 56]);
    }
    [Fact]
    public async Task FailedP25TagWriteRollsBackCodeplug()
    {
        var image = new byte[0xA8000]; image[0x8010] = 1; Encoding.ASCII.GetBytes("HOME").CopyTo(image, 0x8030);
        image[0x3780] = 1; BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x8040, 2), 1);
        var before = image.ToArray(); var client = new Mock<IDm1701Client>();
        client.Setup(c => c.ReadBlockAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((int address, CancellationToken _) => image.AsSpan(address, 4096).ToArray());
        client.Setup(c => c.WriteBlocksAsync(It.IsAny<IReadOnlyDictionary<int, byte[]>>(), It.IsAny<CancellationToken>())).Callback<IReadOnlyDictionary<int, byte[]>, CancellationToken>((blocks, _) => { foreach (var (address, data) in blocks) data.CopyTo(image, address); }).Returns(Task.CompletedTask);
        client.Setup(c => c.GetChannelTagAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);
        client.Setup(c => c.SetChannelTagAsync(It.IsAny<int>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("tag failure"));
        await Assert.ThrowsAsync<IOException>(() => new Dm1701Codeplug(client.Object, default).SyncGpsZoneAsync([new Channel(155, "P25", "", "P25")], []));
        Assert.Equal(before, image);
    }
    [Fact]
    public async Task ConcurrentCodeplugChangePreventsWrites()
    {
        var image = new byte[0xA8000]; image[0x8010] = 1; Encoding.ASCII.GetBytes("HOME").CopyTo(image, 0x8030);
        image[0x3780] = 1; BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x8040, 2), 1);
        var zoneReads = 0; var client = new Mock<IDm1701Client>();
        client.Setup(c => c.ReadBlockAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((int address, CancellationToken _) => {
            var block = image.AsSpan(address, 4096).ToArray();
            if (address == 0x8000 && ++zoneReads > 1) block[0x100] ^= 1;
            return block;
        });
        client.Setup(c => c.GetChannelTagAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((byte[]?)null);
        await Assert.ThrowsAsync<Dm1701EditException>(() => new Dm1701Codeplug(client.Object, default).SyncGpsZoneAsync([new Channel(155, "NEW", "", "NFM")], []));
        client.Verify(c => c.WriteBlocksAsync(It.IsAny<IReadOnlyDictionary<int, byte[]>>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
