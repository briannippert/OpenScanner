using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenScanner.Server.Devices.Dm1701;

namespace OpenScanner.Tests;

/// <summary>A DM-1701's stored channels and zones, built and read independently of the code under test.</summary>
public sealed class FakeCodeplug
{
    private const int Records = 0x3790, ZoneData = 0x8030, ZoneSize = 0xB0;

    public byte[] Image { get; } = new byte[0xB000];
    public Dictionary<int, byte[]> Tags { get; } = new();
    public bool FailTags;

    public FakeCodeplug(List<(string Name, FakeDm1701.RadioChannel[] Channels)> zones)
    {
        int number = 0;
        for (int z = 0; z < zones.Count; z++)
        {
            Image[0x8010] |= (byte)(1 << z);
            Name(zones[z].Name).CopyTo(Image, ZoneData + z * ZoneSize);
            for (int i = 0; i < zones[z].Channels.Length; i++)
            {
                var c = zones[z].Channels[i];
                Image[0x3780 + number / 8] |= (byte)(1 << (number % 8));
                number++;
                BinaryPrimitives.WriteUInt16LittleEndian(Image.AsSpan(ZoneData + z * ZoneSize + 16 + 2 * i), (ushort)number);
                var r = Record(number);
                Name(c.Name).CopyTo(r);
                var bcd = uint.Parse((c.Hz / 10).ToString(CultureInfo.InvariantCulture), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                BinaryPrimitives.WriteUInt32LittleEndian(r[0x10..], bcd);
                BinaryPrimitives.WriteUInt32LittleEndian(r[0x14..], bcd);
                r[0x18] = (byte)(c.Mode == "fm" ? 0 : 1);
                BinaryPrimitives.WriteUInt16LittleEndian(r[0x20..], (ushort)(c.Mode == "fm" ? 0x1567 : 0xFFFF));
                r[0x2C] = 9;
                if (c.Mode != "p25") continue;
                r[0x33] = 4;
                ushort check = Dm1701Codeplug.NameCheck(r);
                Tags[number] = new byte[] { 2, 0xFF, (byte)check, (byte)(check >> 8), 1, 0, 0x17, 0x81, 0x17, 0x81 };
            }
        }
    }

    private static byte[] Name(string name) => Encoding.ASCII.GetBytes(name.PadRight(16, '?')).Select((b, i) => i < name.Length ? b : (byte)0xFF).ToArray();

    public Span<byte> Record(int number) => Image.AsSpan(Records + (number - 1) * 56, 56);

    public bool Used(int number) => (Image[0x3780 + (number - 1) / 8] & (1 << ((number - 1) % 8))) != 0;

    public bool ReceiveOnly(int number) => (Record(number)[0x33] & 4) != 0;

    public List<int> Members(int zone)
    {
        var members = new List<int>();
        for (int i = 0; BinaryPrimitives.ReadUInt16LittleEndian(Image.AsSpan(ZoneData + zone * ZoneSize + 16 + 2 * i)) is var n and not 0; i++) members.Add(n);
        return members;
    }

    public List<(string Name, FakeDm1701.RadioChannel[] Channels)> Zones() => Enumerable.Range(0, 68)
        .Where(z => (Image[0x8010 + z / 8] & (1 << (z % 8))) != 0)
        .Select(z => (Text(Image.AsSpan(ZoneData + z * ZoneSize)), Members(z).Select(Channel).ToArray())).ToList();

    private static string Text(ReadOnlySpan<byte> data) => Encoding.ASCII.GetString(data[..16]).TrimEnd('?');

    private FakeDm1701.RadioChannel Channel(int number)
    {
        var r = Record(number);
        var hz = long.Parse(BinaryPrimitives.ReadUInt32LittleEndian(r[0x10..]).ToString("X", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) * 10;
        bool p25 = Tags.TryGetValue(number, out var tag) && tag[0] == 2 && r[0x18] == 1 && (r[0x33] & 4) != 0
            && BinaryPrimitives.ReadUInt16LittleEndian(tag.AsSpan(2)) == Dm1701Codeplug.NameCheck(r);
        int tone = BinaryPrimitives.ReadUInt16LittleEndian(r[0x20..]);
        return new(Text(r), hz, p25 ? "p25" : r[0x18] == 0 ? "fm" : "dmr", tone == 0xFFFF ? "none:0" : "ctcss:" + tone.ToString("X", CultureInfo.InvariantCulture), (r[0x33] & 2) != 0);
    }
}
