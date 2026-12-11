using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>An edit the radio can't take, with a message for the user. Nothing was written.</summary>
public class Dm1701EditException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="Dm1701EditException"/> class.</summary>
    public Dm1701EditException(string message) : base(message) { }
}

/// <summary>
/// Edits the channels and zones stored on the radio. The layout is RadioFoundry's <c>open-firmware-cps.md</c> 7.3 and,
/// for P25, <c>channel-modes.md</c> 2: a P25 channel is a receive-only DMR record plus a tag that says what it really is.
///
/// <para>Only the fields that change are touched. A new channel is receive only, and so is one whose frequency or mode
/// changes: a scanner must never set up a transmitter.</para>
/// </summary>
public class Dm1701Codeplug
{
    /// <summary>The unit the radio reads and writes.</summary>
    public const int BlockSize = 4096;

    private const int ChannelCount = 1024, PerBank = 128, RecordSize = 56, NameSize = 16;
    private const int Bank0 = 0x3780, Bank1 = 0x9B1B0, BankSize = 16 + PerBank * RecordSize;
    private const int ZoneBitmap = 0x8010, ZoneData = 0x8030, ZoneLayout = 0x806F, ZoneSlots = 68;
    private const int Rx = 0x10, Tx = 0x14, Mode = 0x18, RxTone = 0x20, ColorCode = 0x2C, Slot = 0x31, Flags = 0x33;
    private const byte RxOnly = 0x04, Wide = 0x02, Slot2 = 0x40;
    private const byte KindP25 = 2, TagTransmit = 0x01, TagOwnBase = 0x02, TagFallback = 0x04;
    private const int MaxTag = 59;      // what one request holds
    private const ushort AnyNac = 0xF7E;

    private readonly IDm1701Client _client;
    private readonly CancellationToken _token;
    private readonly Dictionary<int, byte[]> _original = new();
    private readonly Dictionary<int, byte[]> _blocks = new();

    /// <summary>Initializes a new instance of the <see cref="Dm1701Codeplug"/> class, for one edit.</summary>
    public Dm1701Codeplug(IDm1701Client client, CancellationToken token) => (_client, _token) = (client, token);

    /// <summary>Whether a block holds channels or zones, the only ones ever written. The radio's keys are elsewhere.</summary>
    internal static bool IsEditable(int address) =>
        address % BlockSize == 0 && address is (>= 0x3000 and < 0x6000) or (>= 0x8000 and < 0xB000) or (>= 0x9B000 and < 0xA8000);

    /// <summary>Whether saving changes something the radio stores, rather than OpenScanner's own notes.</summary>
    internal static bool Differs(Channel a, Channel b) =>
        a.AlphaTag != b.AlphaTag || !Dm1701ChannelSync.SameFrequency(a.Frequency, b.Frequency) || Family(a) != Family(b)
        || (Family(a) == "FM" && IsWide(a) != IsWide(b))
        || (Family(a) is "FM" or "P25" && !SameTone(a, b))
        || (Family(a) == "DMR" && ((a.DmrSlot ?? 1) != (b.DmrSlot ?? 1) || (a.DmrColorCode ?? 1) != (b.DmrColorCode ?? 1)));

    /// <summary>Whether two channels of one mode open on the same tone or NAC, however it is written.</summary>
    private static bool SameTone(Channel a, Channel b)
    {
        try { return Family(a) == "P25" ? ParseNac(a.Tone) == ParseNac(b.Tone) : ParseTone(a.Tone) == ParseTone(b.Tone); }
        catch (Dm1701EditException) { return false; }
    }

    private static string Family(Channel c) => c.Mode is "FM" or "NFM" ? "FM" : c.Mode;

    private static bool IsWide(Channel c) => c.Bandwidth switch { "wide" => true, "narrow" => false, _ => c.Mode == "FM" };

    /// <summary>Adds a channel to the end of a zone.</summary>
    public async Task AddAsync(int zone, string zoneName, Channel channel)
    {
        Validate(channel);
        var (slot, members) = await FindZoneAsync(zone, zoneName);
        if (members.Count >= slot.Capacity) throw new Dm1701EditException("This zone is full.");
        int number = await FreeChannelAsync();

        var record = new byte[RecordSize];
        record.AsSpan(RxTone, 4).Fill(0xFF);
        record[0x28] = 0x16;        // the format's default for an unused field
        SetName(record, channel.AlphaTag);
        Apply(record, null, channel);
        await WriteAsync(RecordAddress(number), record);
        await SetUsedAsync(number, true);
        members.Add(number);
        await SetMembersAsync(slot, members);

        await SaveAsync(number, await TagAsync(number), channel.Mode == "P25" ? NewP25Tag(channel) : null);
    }

    /// <summary>Changes a channel. It changes in every zone that has it.</summary>
    public async Task UpdateAsync(int number, Channel current, Channel wanted)
    {
        Validate(wanted);
        var record = await RecordAsync(number, current);
        var oldTag = await TagAsync(number);
        bool live = oldTag != null && IsLive(oldTag, record);

        bool sameMode = Family(current) == Family(wanted);
        bool moved = !Dm1701ChannelSync.SameFrequency(current.Frequency, wanted.Frequency);
        byte[]? tag = oldTag;
        SetName(record, wanted.AlphaTag);
        if (sameMode && live)
        {
            if (oldTag!.Length > MaxTag) throw new Dm1701EditException("This channel can only be changed on the radio.");
            if (moved) SetFrequency(record, wanted.Frequency);
            if (Family(wanted) == "DMR") SetDmr(record, wanted);
            tag = oldTag.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(tag.AsSpan(2), NameCheck(record));
            if (moved) tag[4] &= unchecked((byte)~TagTransmit);
            if (tag[0] == KindP25 && !SameTone(current, wanted)) tag = WithNac(tag, ParseNac(wanted.Tone));
        }
        else
        {
            Apply(record, current, wanted);
            if (wanted.Mode == "P25") tag = NewP25Tag(wanted);
            // A tag left for this name could turn the plain channel into something else.
            else if (live || (oldTag != null && Check(oldTag) == NameCheck(record))) tag = null;
        }
        await WriteAsync(RecordAddress(number), record);
        await SaveAsync(number, oldTag, tag);
    }

    /// <summary>Takes a channel out of a zone, and off the radio when no other zone has it.</summary>
    public async Task DeleteAsync(int zone, string zoneName, int number, Channel current)
    {
        await RecordAsync(number, current);
        var (slot, members) = await FindZoneAsync(zone, zoneName);
        if (members.RemoveAll(m => m == number) == 0) throw Changed();
        if (members.Count == 0) throw new Dm1701EditException("A zone needs at least one channel.");
        await SetMembersAsync(slot, members);

        var tag = await TagAsync(number);
        bool used = (await ZonesAsync()).Any(z => z.Members.Contains(number));
        if (!used) await SetUsedAsync(number, false);
        await SaveAsync(number, tag, used ? tag : null);
    }

    /// <summary>Entries previously created by OpenScanner, including their exact radio contents.</summary>
    public record GpsOwned(int Number, byte[] Record, byte[]? Tag);
    public record GpsZoneResult(IReadOnlyList<GpsOwned> Owned, int Count, int Capacity, string ZoneName, bool Changed);

    /// <summary>Reconciles a GPS zone without modifying channels that the user owns.</summary>
    public async Task<GpsZoneResult> SyncGpsZoneAsync(IReadOnlyList<Channel> desired, IReadOnlyList<GpsOwned> previous)
    {
        var zones = await ZonesAsync();
        var matches = zones.Where(z => z.Name.Equals("GPS", StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1) throw new Dm1701EditException("More than one GPS zone exists; rename one before using GPS discovery.");
        var bitmap = await ReadAsync(ZoneBitmap, (ZoneSlots + 7) / 8);
        var (capacity, size) = (await ReadAsync(ZoneLayout, 1))[0] <= 4 ? (80, 0xB0) : (16, 0x30);
        ZoneSlot slot;
        if (matches.Count == 0)
        {
            if (desired.Count == 0) throw new Dm1701EditException("No supported nearby channels to add to a GPS zone.");
            var index = Enumerable.Range(0, ZoneSlots).FirstOrDefault(i => (bitmap[i / 8] & (1 << (i % 8))) == 0, -1);
            if (index < 0) throw new Dm1701EditException("The radio has no room for another zone.");
            int address = ZoneData + index * size;
            var empty = new byte[size]; SetName(empty, "GPS");
            await WriteAsync(address, empty);
            bitmap[index / 8] |= (byte)(1 << (index % 8));
            await WriteAsync(ZoneBitmap, bitmap);
            slot = new ZoneSlot(address, capacity, "GPS", []);
        }
        else slot = matches[0];
        var members = slot.Members.ToList();
        var tags = new Dictionary<int, (byte[]? Before, byte[]? After)>();
        var verifiedTags = new Dictionary<int, byte[]?>();
        foreach (var owned in previous)
        {
            if (owned.Number is < 1 or > ChannelCount || !members.Contains(owned.Number) || owned.Record.Length != RecordSize || !await IsUsedAsync(owned.Number)) continue;
            var record = await ReadAsync(RecordAddress(owned.Number), RecordSize);
            var tag = await TagAsync(owned.Number);
            if (!record.AsSpan().SequenceEqual(owned.Record) || !SameBytes(tag, owned.Tag)) continue;
            verifiedTags[owned.Number] = tag;
            members.Remove(owned.Number);
            if (!zones.Any(z => z.Address != slot.Address && z.Members.Contains(owned.Number)))
                await SetUsedAsync(owned.Number, false);
        }
        var existing = new HashSet<long>();
        foreach (var number in members)
        {
            var record = await ReadAsync(RecordAddress(number), RecordSize);
            existing.Add(BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(Rx, 4)));
        }
        var added = new List<GpsOwned>();
        foreach (var candidate in desired)
        {
            if (members.Count >= capacity) break;
            Validate(candidate);
            var record = new byte[RecordSize]; record.AsSpan(RxTone, 4).Fill(0xFF); record[0x28] = 0x16;
            SetName(record, candidate.AlphaTag); Apply(record, null, candidate);
            var freq = BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(Rx, 4));
            if (!existing.Add(freq)) continue;
            var number = await FreeChannelAsync();
            var before = await TagAsync(number);
            verifiedTags[number] = before;
            var after = candidate.Mode == "P25" ? NewP25Tag(candidate) : null;
            await WriteAsync(RecordAddress(number), record); await SetUsedAsync(number, true);
            members.Add(number); added.Add(new GpsOwned(number, record, after));
            if (!SameBytes(before, after)) tags[number] = (before, after);
        }
        if (members.Count == 0) throw new Dm1701EditException("No supported nearby channels fit the GPS zone.");
        await SetMembersAsync(slot, members);
        var changed = _blocks.Where(b => !b.Value.AsSpan().SequenceEqual(_original[b.Key])).ToDictionary(b => b.Key, b => b.Value);
        var writtenTags = new List<int>();
        foreach (var address in changed.Keys)
            if (!(await _client.ReadBlockAsync(address, _token)).AsSpan().SequenceEqual(_original[address])) throw Changed();
        foreach (var (number, originalTag) in verifiedTags)
            if (!SameBytes(await TagAsync(number), originalTag)) throw Changed();
        try
        {
            if (changed.Count > 0) await _client.WriteBlocksAsync(changed, _token);
            foreach (var (number, pair) in tags) { writtenTags.Add(number); await _client.SetChannelTagAsync(number, pair.After, _token); }
        }
        catch (Exception original)
        {
            var rollbackFailed = false;
            try { if (changed.Count > 0) await _client.WriteBlocksAsync(changed.Keys.ToDictionary(a => a, a => _original[a]), CancellationToken.None); }
            catch { rollbackFailed = true; }
            foreach (var number in writtenTags)
                try { await _client.SetChannelTagAsync(number, tags[number].Before, CancellationToken.None); }
                catch { rollbackFailed = true; }
            if (rollbackFailed) throw new IOException("GPS zone update failed and rollback was incomplete; inspect the radio's codeplug.", original);
            throw;
        }
        return new GpsZoneResult(added, members.Count, capacity, slot.Name, changed.Count > 0 || tags.Count > 0);
    }

    private static bool SameBytes(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    // ---------------------------------------------------------------- records

    private static void Validate(Channel c)
    {
        if (c.AlphaTag.Length is 0 or > NameSize || c.AlphaTag.Trim() != c.AlphaTag || c.AlphaTag.Any(ch => ch is < ' ' or > '~'))
            throw new Dm1701EditException($"The radio takes names of 1 to {NameSize} plain letters, digits and symbols.");
        if (c.Frequency is not ((>= 136 and <= 174) or (>= 400 and <= 480)))
            throw new Dm1701EditException("The radio receives 136-174 and 400-480 MHz.");
        if (Family(c) == "FM") ParseTone(c.Tone);
        if (c.Mode == "P25") ParseNac(c.Tone);
        if (c.Mode == "DMR" && (c.DmrSlot is not (null or 1 or 2) || c.DmrColorCode is < 0 or > 15))
            throw new Dm1701EditException("The slot is 1 or 2 and the color code 0 to 15.");
    }

    /// <summary>Writes a plain channel's fields, or the stand-in record of a P25 one. Only what differs from <paramref name="current"/>.</summary>
    private static void Apply(byte[] record, Channel? current, Channel wanted)
    {
        bool newMode = current == null || Family(current) != Family(wanted);
        if (current == null || !Dm1701ChannelSync.SameFrequency(current.Frequency, wanted.Frequency)) SetFrequency(record, wanted.Frequency);
        if (newMode)
        {
            if (Family(wanted) is not ("FM" or "DMR" or "P25")) throw new Dm1701EditException($"OpenScanner can't make {wanted.Mode} channels.");
            record[Mode] = (byte)(Family(wanted) == "FM" ? 0 : 1);
            record[Flags] = (byte)((record[Flags] | RxOnly) & ~Wide);
            record.AsSpan(RxTone, 4).Fill(0xFF);
        }
        if (Family(wanted) == "FM")
        {
            record[Flags] = (byte)(IsWide(wanted) ? record[Flags] | Wide : record[Flags] & ~Wide);
            if (newMode || !SameTone(current!, wanted))
                BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(RxTone), ParseTone(wanted.Tone));
        }
        else if (wanted.Mode == "DMR")
        {
            SetDmr(record, wanted);
        }
    }

    private static void SetName(byte[] record, string name)
    {
        record.AsSpan(0, NameSize).Fill(0xFF);
        Encoding.ASCII.GetBytes(name, record);
    }

    private static void SetFrequency(byte[] record, double mhz)
    {
        var bcd = Convert.ToUInt32(((long)Math.Round(mhz * 1e5)).ToString(CultureInfo.InvariantCulture), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(Rx), bcd);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(Tx), bcd);
        record[Flags] |= RxOnly;
    }

    private static void SetDmr(byte[] record, Channel c)
    {
        record[ColorCode] = (byte)(c.DmrColorCode ?? 1);
        record[Slot] = (byte)(c.DmrSlot == 2 ? record[Slot] | Slot2 : record[Slot] & ~Slot2);
    }

    /// <summary>"97.4" or "D023" (inverted: "D023I") as the record stores it; empty is none.</summary>
    internal static ushort ParseTone(string? text)
    {
        var tone = (text ?? "").Trim().ToUpperInvariant();
        if (tone.Length == 0) return 0xFFFF;
        if (tone[0] == 'D')
        {
            bool inverted = tone.EndsWith('I');
            var digits = tone[1..].TrimEnd('I', 'N');
            if (digits.Length == 3 && digits.All(d => d is >= '0' and <= '7'))
                return (ushort)(Convert.ToUInt16(digits, 16) | (inverted ? 0xC000 : 0x8000));
        }
        else if (double.TryParse(tone, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var hz) && hz is >= 60 and <= 260)
        {
            return Convert.ToUInt16(((int)Math.Round(hz * 10)).ToString(CultureInfo.InvariantCulture), 16);
        }
        throw new Dm1701EditException("The tone is a CTCSS frequency like 97.4, a DCS code like D023, or empty.");
    }

    // ---------------------------------------------------------------- tags

    private static ushort Check(byte[] tag) => BinaryPrimitives.ReadUInt16LittleEndian(tag.AsSpan(2));

    private static bool IsLive(byte[] tag, byte[] record) =>
        tag.Length >= 5 && tag[0] is not (0 or 0xFF) && Check(tag) == NameCheck(record)
        && ((tag[4] & TagOwnBase) != 0 || (record[Mode] == 1 && (record[Flags] & RxOnly) != 0));

    /// <summary>The check a tag keeps of its channel's name: FNV-1a over the name, folded to 16 bits.</summary>
    internal static ushort NameCheck(ReadOnlySpan<byte> record)
    {
        uint h = 2166136261;
        bool ended = false;
        for (int i = 0; i < NameSize; i++)
        {
            ended |= record[i] is 0 or 0xFF;
            h = unchecked((h ^ (ended ? (byte)0 : record[i])) * 16777619);
        }
        return (ushort)(h ^ (h >> 16));
    }

    private static byte[] NewP25Tag(Channel c)
    {
        var name = new byte[NameSize];
        SetName(name, c.AlphaTag);
        var tag = new byte[] { KindP25, 0xFF, 0, 0, 0 };
        BinaryPrimitives.WriteUInt16LittleEndian(tag.AsSpan(2), NameCheck(name));
        return WithNac(tag, ParseNac(c.Tone));
    }

    private static int BlockOffset(byte[] tag) => (tag[4] & TagFallback) != 0 ? 9 : 5;

    private static byte[] WithNac(byte[] tag, ushort nac)
    {
        int at = BlockOffset(tag);
        if (tag.Length < at + 5) Array.Resize(ref tag, at + 5);
        BinaryPrimitives.WriteUInt16LittleEndian(tag.AsSpan(at + 1), (ushort)(0x8000 | nac));
        BinaryPrimitives.WriteUInt16LittleEndian(tag.AsSpan(at + 3), (ushort)(nac == AnyNac ? 0 : 0x8000 | nac));
        return tag;
    }

    /// <summary>A P25 channel's NAC as three hex digits; empty when it receives any.</summary>
    internal static string NacLabel(byte[]? tag)
    {
        if (tag is not { Length: >= 5 } || tag[0] != KindP25) return "";
        int at = BlockOffset(tag) + 1;
        int value = tag.Length >= at + 2 ? BinaryPrimitives.ReadUInt16LittleEndian(tag.AsSpan(at)) : 0;
        int nac = (value & 0x8000) != 0 ? value & 0xFFF : 0x293;
        return nac == AnyNac ? "" : nac.ToString("X3", CultureInfo.InvariantCulture);
    }

    private static ushort ParseNac(string? text)
    {
        var nac = (text ?? "").Trim();
        if (nac.Length == 0) return AnyNac;
        if (nac.Length <= 3 && ushort.TryParse(nac, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) && value != 0xF7F)
            return value;
        throw new Dm1701EditException("The NAC is up to three hex digits like 293, or empty for any.");
    }

    private Task<byte[]?> TagAsync(int number) => _client.GetChannelTagAsync(number, _token);

    // ---------------------------------------------------------------- zones

    private record ZoneSlot(int Address, int Capacity, string Name, List<int> Members);

    private async Task<List<ZoneSlot>> ZonesAsync()
    {
        var bitmap = await ReadAsync(ZoneBitmap, (ZoneSlots + 7) / 8);
        var (capacity, size) = (await ReadAsync(ZoneLayout, 1))[0] <= 4 ? (80, 0xB0) : (16, 0x30);
        var zones = new List<ZoneSlot>();
        for (int i = 0; i < ZoneSlots; i++)
        {
            if ((bitmap[i / 8] & (1 << (i % 8))) == 0) continue;
            int address = ZoneData + i * size;
            var data = await ReadAsync(address, size);
            if (data[0] is 0 or 0xFF) continue;
            var members = new List<int>();
            for (int k = 0; k < capacity; k++)
            {
                int n = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(NameSize + 2 * k));
                if (n is 0 or 0xFFFF) break;
                members.Add(n);
            }
            zones.Add(new ZoneSlot(address, capacity, Text(data), members));
        }
        return zones;
    }

    private async Task<(ZoneSlot Slot, List<int> Members)> FindZoneAsync(int index, string name)
    {
        var zones = await ZonesAsync();
        if (index >= zones.Count || zones[index].Name != name)
            throw new Dm1701EditException("This zone can't be edited here. Make a zone on the radio first.");
        return (zones[index], zones[index].Members.ToList());
    }

    private async Task SetMembersAsync(ZoneSlot slot, List<int> members)
    {
        var data = new byte[slot.Capacity * 2];
        for (int i = 0; i < members.Count; i++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)members[i]);
        await WriteAsync(slot.Address + NameSize, data);
    }

    // ---------------------------------------------------------------- channel numbers

    private static int BankAddress(int number) =>
        (number - 1) / PerBank is var bank && bank == 0 ? Bank0 : Bank1 + (bank - 1) * BankSize;

    private static int RecordAddress(int number) => BankAddress(number) + 16 + (number - 1) % PerBank * RecordSize;

    private static (int Address, byte Bit) UsedBit(int number) =>
        (BankAddress(number) + (number - 1) % PerBank / 8, (byte)(1 << ((number - 1) % PerBank % 8)));

    private async Task<bool> IsUsedAsync(int number)
    {
        var (address, bit) = UsedBit(number);
        return ((await ReadAsync(address, 1))[0] & bit) != 0;
    }

    private async Task SetUsedAsync(int number, bool used)
    {
        var (address, bit) = UsedBit(number);
        var value = (await ReadAsync(address, 1))[0];
        await WriteAsync(address, new[] { (byte)(used ? value | bit : value & ~bit) });
    }

    private async Task<int> FreeChannelAsync()
    {
        for (int number = 1; number <= ChannelCount; number++)
            if (!await IsUsedAsync(number)) return number;
        throw new Dm1701EditException("The radio has no room for another channel.");
    }

    /// <summary>A channel's record, after checking that it still is the channel OpenScanner listed.</summary>
    private async Task<byte[]> RecordAsync(int number, Channel expected)
    {
        if (number is < 1 or > ChannelCount || !await IsUsedAsync(number)) throw Changed();
        var record = await ReadAsync(RecordAddress(number), RecordSize);
        var probe = new byte[RecordSize];
        SetFrequency(probe, expected.Frequency);
        if (Text(record) != expected.AlphaTag || !record.AsSpan(Rx, 4).SequenceEqual(probe.AsSpan(Rx, 4))) throw Changed();
        return record;
    }

    private static Dm1701EditException Changed() =>
        new("The radio's channels are not the ones listed here. Pick the zone again to read them, then retry.");

    private static string Text(byte[] data)
    {
        int length = data.AsSpan(0, NameSize).IndexOfAny((byte)0, (byte)0xFF);
        return Encoding.Latin1.GetString(data, 0, length < 0 ? NameSize : length);
    }

    // ---------------------------------------------------------------- blocks

    private async Task<byte[]> BlockAsync(int address)
    {
        if (_blocks.TryGetValue(address, out var block)) return block;
        _original[address] = await _client.ReadBlockAsync(address, _token);
        return _blocks[address] = _original[address].ToArray();
    }

    private async Task<byte[]> ReadAsync(int address, int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length;)
        {
            int at = (address + i) % BlockSize, n = Math.Min(length - i, BlockSize - at);
            var block = await BlockAsync(address + i - at);
            block.AsSpan(at, n).CopyTo(data.AsSpan(i));
            i += n;
        }
        return data;
    }

    private async Task WriteAsync(int address, byte[] data)
    {
        for (int i = 0; i < data.Length;)
        {
            int at = (address + i) % BlockSize, n = Math.Min(data.Length - i, BlockSize - at);
            var block = await BlockAsync(address + i - at);
            data.AsSpan(i, n).CopyTo(block.AsSpan(at));
            i += n;
        }
    }

    /// <summary>
    /// Sends the changed blocks, which the radio takes together or not at all, then the tag. If the tag fails, the
    /// blocks are put back.
    /// </summary>
    private async Task SaveAsync(int number, byte[]? oldTag, byte[]? tag)
    {
        var changed = _blocks.Where(b => !b.Value.AsSpan().SequenceEqual(_original[b.Key])).ToDictionary(b => b.Key, b => b.Value);
        if (changed.Count > 0) await _client.WriteBlocksAsync(changed, _token);
        if (oldTag == null ? tag == null : tag != null && oldTag.AsSpan().SequenceEqual(tag)) return;
        try
        {
            await _client.SetChannelTagAsync(number, tag, _token);
        }
        catch when (changed.Count > 0)
        {
            await _client.WriteBlocksAsync(changed.Keys.ToDictionary(a => a, a => _original[a]), CancellationToken.None);
            throw;
        }
    }
}
