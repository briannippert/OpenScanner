namespace OpenScanner.Tests;

/// <summary>
/// Builds P25 Phase 2 (TDMA) calls bit by bit, because there is no Phase 2 system to record. The
/// voice is real: it comes from the DMR recording, whose vocoder frames are the same as Phase 2's.
/// Follows TIA-102.BBAC as dsd-fme reads it, so it proves OpenScanner's handling of what dsd-fme
/// decodes. It can't prove that dsd-fme is right about the standard.
/// </summary>
internal static class Phase2Fixture
{
    public const string Wacn = "BEE00", SystemId = "2D1", Nac = "2D4";
    private const ulong ScramblerSeed = 0xBEE002D12D4;

    private const int SlotBits = 360, TimeSlots = 12, SuperframeBits = SlotBits * TimeSlots;
    private const int IschBits = 40;
    private const ulong SyncIsch = 0x575D57F7FF;
    // The informational ISCH for channel 0 and 1 at each of the three places in a superframe.
    private static readonly ulong[,] Isch =
    {
        { 0x184229d461, 0x1146a44f13, 0x1a4a2e239e },
        { 0x1442f705ef, 0x1d467a9e9d, 0x164af0f210 },
    };

    // Data unit IDs with their (8,4) code.
    private const byte Voice4 = 0x00, Voice2 = 0x65, Sacch = 0x39, Facch = 0x9A;

    /// <summary>One slot's call.</summary>
    /// <param name="Algorithm">0x80 is clear. The voice itself is never encrypted.</param>
    public sealed record Call(int Talkgroup, int Source, bool Emergency = false, byte Algorithm = 0x80, int KeyId = 0);

    /// <summary>
    /// IQ in the off-air fixtures' format: 0.7 s of call set-up, 4.3 s of voice (or
    /// <paramref name="superframes"/> times 360 ms) and 0.7 s of hang time. A null call is an idle slot.
    /// </summary>
    public static byte[] Generate(Call? slot1, Call? slot2, int superframes = 12, bool echo = false, double bitErrorRate = 0)
    {
        var bits = new List<byte>();
        var voice = ReadVoice();
        for (int s = -2; s < superframes + 2; s++)
            bits.AddRange(Superframe([slot1, slot2], s < 0 ? Part.Start : s < superframes ? Part.Talk : Part.End, voice, Math.Max(s, 0)));

        var random = new Random(7);
        if (bitErrorRate > 0)
            for (int i = 0; i < bits.Count; i++)
                if (random.NextDouble() < bitErrorRate) bits[i] ^= 1;

        var dibits = new byte[bits.Count / 2];
        for (int i = 0; i < dibits.Length; i++) dibits[i] = (byte)(bits[2 * i] << 1 | bits[2 * i + 1]);
        return SimulcastFixture.Modulate(dibits, 6000, echo);
    }

    /// <summary>The optional public recording; see TestData/OffAir/README.md.</summary>
    public static string ControlChannelPath => OffAirFixtures.PathOf("P25_Phase_2_TDMA_CC.wav");

    /// <summary>
    /// That recording as IQ. It holds the FM discriminator's output at the fixtures' sample rate, so
    /// the frequency it describes is turned back into a constant-amplitude carrier.
    /// </summary>
    public static byte[] ReadControlChannel()
    {
        // Found by fitting its symbols to steps of 45 and 135 degrees.
        const double hzPerUnit = 0.348;
        var wav = File.ReadAllBytes(ControlChannelPath).AsSpan();
        int at = wav.IndexOf("data"u8) + 8;
        var iq = new byte[(wav.Length - at) / 2 * 2];
        double phase = 0;
        for (int n = 0; n + 1 < iq.Length; n += 2)
        {
            double hz = BitConverter.ToInt16(wav[(at + n)..]) * hzPerUnit;
            phase = Math.IEEERemainder(phase + 2 * Math.PI * (hz - 25000) / OffAirFixtures.SampleRate, 2 * Math.PI);
            iq[n] = (byte)Math.Round(127.5 + 90 * Math.Cos(phase));
            iq[n + 1] = (byte)Math.Round(127.5 + 90 * Math.Sin(phase));
        }
        return iq;
    }

    private enum Part { Start, Talk, End }

    private static byte[] Superframe(Call?[] calls, Part part, byte[][] voice, int index)
    {
        var bits = new byte[SuperframeBits];
        var scrambler = Scrambler();
        for (int t = 0; t < TimeSlots; t++)
        {
            // Slots alternate, except that the last two, the SACCHs, are swapped.
            int slot = t < 10 ? t % 2 : 1 - t % 2;
            var call = calls[slot];
            var isch = t % 4 < 2 ? Isch[t % 4, t / 4] : SyncIsch;
            var frame = bits.AsSpan(t * SlotBits, SlotBits);
            for (int i = 0; i < IschBits; i++) frame[i] = (byte)(isch >> (IschBits - 1 - i) & 1);

            var body = frame[IschBits..];
            byte id;
            if (t >= 10)
            {
                id = Sacch;
                ControlMessage(body, call, part, sacch: true);
            }
            else if (call == null || part != Part.Talk)
            {
                id = Facch;
                ControlMessage(body, call, part, sacch: false);
            }
            else
            {
                int n = t / 2; // 4V, 4V, 4V, 4V, 2V
                id = n < 4 ? Voice4 : Voice2;
                int[] at = n < 4 ? [2, 76, 172, 246] : [2, 76];
                for (int f = 0; f < at.Length; f++)
                    voice[(index * 18 + n * 4 + f) % voice.Length].CopyTo(body[at[f]..]);

                // The encryption sync: 96 bits spread over the 4Vs, its parity in the 2V.
                var sync = new byte[96];
                Put(sync, 0, 8, call.Algorithm);
                Put(sync, 8, 16, call.KeyId);
                if (call.Algorithm != 0x80) Put(sync, 24, 32, 0x12345678);
                if (n < 4) sync.AsSpan(n * 24, 24).CopyTo(body[148..]);
                else
                {
                    var parity = Parity([.. new byte[35 - 16], .. Symbols(sync)]);
                    Bits(parity[..16]).CopyTo(body[148..]);
                    Bits(parity[16..]).CopyTo(body[246..]);
                }
            }

            for (int i = 0; i < body.Length; i++) body[i] ^= scrambler[(i + 20 + SlotBits * t) % SuperframeBits];
            // The data unit ID isn't scrambled.
            int[] idAt = [0, 1, 74, 75, 244, 245, 318, 319];
            for (int i = 0; i < 8; i++) body[idAt[i]] = (byte)(id >> (7 - i) & 1);
        }
        return bits;
    }

    private static void ControlMessage(Span<byte> body, Call? call, Part part, bool sacch)
    {
        // 30 six-bit symbols in a SACCH, 26 in a FACCH.
        var message = new byte[sacch ? 180 : 156];
        int opcode = call == null ? 3 : part switch { Part.Start => 1, Part.Talk => 4, _ => 2 };
        Put(message, 0, 3, opcode);
        if (opcode is 1 or 2)
        {
            if (call!.Algorithm != 0x80) Put(message, 8, 32, 0x12345678);
            Put(message, 80, 8, call.Algorithm);
            Put(message, 88, 16, call.KeyId);
            Put(message, 104, 24, call.Source);
            Put(message, 128, 16, call.Talkgroup);
        }
        else if (opcode == 4)
        {
            Put(message, 8, 8, 1); // Group Voice Channel User
            Put(message, 16, 8, (call!.Emergency ? 0x80 : 0) | (call.Algorithm != 0x80 ? 0x40 : 0));
            Put(message, 24, 16, call.Talkgroup);
            Put(message, 40, 24, call.Source);
        }
        Put(message, message.Length - 12, 12, Crc12(message.AsSpan(0, message.Length - 12)));

        // A shortened and punctured RS(63,35,29): unsent data symbols are zero, unsent parity is dropped.
        var data = Symbols(message);
        var parity = Bits(Parity([.. new byte[35 - data.Length], .. data]));
        (int At, int Length)[] messageAt = sacch ? [(2, 72), (76, 108)] : [(2, 72), (76, 62), (180, 22)];
        (int At, int Length)[] parityAt = sacch ? [(184, 60), (246, 72)] : [(202, 42), (246, 72)];
        Spread(message, messageAt, body);
        Spread(parity, parityAt, body);
    }

    private static void Spread(byte[] source, (int At, int Length)[] places, Span<byte> body)
    {
        int from = 0;
        foreach (var (at, length) in places)
        {
            source.AsSpan(from, length).CopyTo(body[at..]);
            from += length;
        }
    }

    private static void Put(byte[] bits, int at, int length, long value)
    {
        for (int i = 0; i < length; i++) bits[at + i] = (byte)(value >> (length - 1 - i) & 1);
    }

    private static int Crc12(ReadOnlySpan<byte> bits)
    {
        // x12 + x11 + x7 + x4 + x2 + x + 1, inverted
        int crc = 0;
        foreach (var bit in bits)
        {
            int feedback = (crc >> 11 & 1) ^ bit;
            crc = (crc << 1 & 0xFFF) ^ (feedback == 1 ? 0x897 : 0);
        }
        return crc ^ 0xFFF;
    }

    private static byte[] Scrambler()
    {
        var bits = new byte[SuperframeBits];
        ulong state = ScramblerSeed;
        for (int i = 0; i < bits.Length; i++)
        {
            bits[i] = (byte)(state >> 43 & 1);
            ulong next = (state >> 33 ^ state >> 19 ^ state >> 14 ^ state >> 8 ^ state >> 3 ^ state >> 43) & 1;
            state = state << 1 | next;
        }
        return bits;
    }

    private static byte[][] ReadVoice() =>
        [.. File.ReadAllBytes(OffAirFixtures.PathOf(OffAirFixtures.Dmr + ".p25p2.ambe")).Chunk(9)
            .Select(frame => frame.SelectMany(b => Enumerable.Range(0, 8).Select(i => (byte)(b >> (7 - i) & 1))).ToArray())];

    private static byte[] Symbols(byte[] bits) => [.. bits.Chunk(6).Select(c => (byte)c.Aggregate(0, (v, b) => v << 1 | b))];

    private static byte[] Bits(byte[] symbols) =>
        [.. symbols.SelectMany(s => Enumerable.Range(0, 6).Select(i => (byte)(s >> (5 - i) & 1)))];

    /// <summary>The 28 parity symbols of 35 data symbols, over GF(64) with x^6 + x + 1 and roots a^1 to a^28.</summary>
    private static byte[] Parity(byte[] data)
    {
        var exp = new int[126];
        var log = new int[64];
        for (int i = 0, x = 1; i < 63; i++)
        {
            exp[i] = exp[i + 63] = x;
            log[x] = i;
            x <<= 1;
            if ((x & 64) != 0) x ^= 0x43;
        }
        int Multiply(int a, int b) => a == 0 || b == 0 ? 0 : exp[log[a] + log[b]];

        var generator = new int[29]; // highest power first
        generator[0] = 1;
        for (int root = 1; root <= 28; root++)
            for (int i = root; i > 0; i--) generator[i] ^= Multiply(generator[i - 1], exp[root]);

        var remainder = new int[28];
        foreach (var symbol in data)
        {
            int feedback = symbol ^ remainder[0];
            for (int i = 0; i < 27; i++) remainder[i] = remainder[i + 1] ^ Multiply(feedback, generator[i + 1]);
            remainder[27] = Multiply(feedback, generator[28]);
        }
        return [.. remainder.Select(r => (byte)r)];
    }
}
