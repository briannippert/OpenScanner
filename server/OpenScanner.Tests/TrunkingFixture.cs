using System.Numerics;

namespace OpenScanner.Tests;

/// <summary>
/// A small trunked system, as a 2.4 MS/s capture: a generated Phase 1 control channel, and the calls it
/// announces on other frequencies. The Phase 1 call is the off-air recording and the Phase 2 calls
/// are <see cref="Phase2Fixture"/>'s. The control channel follows TIA-102.AABB as dsd-fme reads it.
/// </summary>
internal static class TrunkingFixture
{
    public const int SampleRate = 2_400_000;
    public const double ControlMhz = 851.5, Phase1Mhz = 852.0, Phase2Mhz = 851.2, EncryptedMhz = 852.2, OutsideMhz = 856.0;
    public const int Phase1Talkgroup = OffAirFixtures.P25Talkgroup, Slot1Talkgroup = 100, Slot2Talkgroup = 200,
        EncryptedTalkgroup = 300, OutsideTalkgroup = 400;
    public const int Slot1Source = 1001, Slot2Source = 2002;

    // The Phase 2 calls are announced 0.2 s after their voice starts, as if the first message was lost.
    private const double Phase1Start = 2, Phase2Start = 3, Seconds = 9.5;

    // Channel plans: 1 is Phase 1 and 2 is Phase 2, both every 12.5 kHz from 851 MHz.
    private static int Channel(int plan, double mhz, int slot = 0)
    {
        int number = (int)Math.Round((mhz - 851) / 0.0125);
        return plan << 12 | (plan == 2 ? number * 2 + slot : number);
    }

    public static byte[] Generate(double centreMhz)
    {
        var sum = new Complex[(int)(Seconds * SampleRate)];
        Add(sum, SimulcastFixture.Modulate(ControlChannel(), 4800, echo: false), ControlMhz - centreMhz, 0);
        Add(sum, OffAirFixtures.ReadIq(OffAirFixtures.P25), Phase1Mhz - centreMhz, Phase1Start);
        Add(sum, Phase2Fixture.Generate(new(Slot1Talkgroup, Slot1Source), new(Slot2Talkgroup, Slot2Source)), Phase2Mhz - centreMhz, Phase2Start);

        var noise = new Random(5);
        var iq = new byte[sum.Length * 2];
        for (int n = 0; n < sum.Length; n++)
        {
            iq[2 * n] = (byte)Math.Clamp(127.5 + sum[n].Real + 4 * noise.NextDouble() - 2, 0, 255);
            iq[2 * n + 1] = (byte)Math.Clamp(127.5 + sum[n].Imaginary + 4 * noise.NextDouble() - 2, 0, 255);
        }
        return iq;
    }

    // Moves a fixture to its place in the capture, and up to its sample rate.
    private static void Add(Complex[] sum, byte[] iq, double offsetMhz, double startSeconds)
    {
        const int factor = SampleRate / OffAirFixtures.SampleRate;
        var samples = new Complex[iq.Length / 2];
        double power = 0;
        for (int n = 0; n < samples.Length; n++)
        {
            samples[n] = new Complex(iq[2 * n] - 127.5, iq[2 * n + 1] - 127.5)
                * Complex.FromPolarCoordinates(1, 2 * Math.PI * 25000 * n / OffAirFixtures.SampleRate);
            power += samples[n].Magnitude * samples[n].Magnitude;
        }
        double gain = 25 / Math.Sqrt(power / samples.Length);
        int start = (int)(startSeconds * SampleRate);
        var step = Complex.FromPolarCoordinates(gain, 0);
        var turn = Complex.FromPolarCoordinates(1, 2 * Math.PI * offsetMhz * 1e6 / SampleRate);
        for (int n = 0; n + 1 < samples.Length; n++)
            for (int i = 0; i < factor && start + n * factor + i < sum.Length; i++)
            {
                sum[start + n * factor + i] += (samples[n] + (samples[n + 1] - samples[n]) * ((double)i / factor)) * step;
                step *= turn;
            }
    }

    private static byte[] ControlChannel()
    {
        var dibits = new List<byte>();
        for (int n = 0; dibits.Count < Seconds * 4800; n++)
        {
            double t = dibits.Count / 4800.0;
            byte[] plan = (n % 3) switch
            {
                0 => Message(0x3D, 1 << 4, 0, 0, 100, 170_200_000),
                1 => Message(0x33, 2 << 4 | 3, 0, 0, 100, 170_200_000),
                _ => NetworkStatus(),
            };
            var calls = new List<byte[]>();
            if (t is > Phase1Start - 0.1 and < Phase1Start + 5) calls.Add(n % 2 == 0
                ? Grant(0, Channel(1, Phase1Mhz), Phase1Talkgroup, OffAirFixtures.SourceId) : Update(Channel(1, Phase1Mhz), Phase1Talkgroup));
            if (t is > Phase2Start + 0.9 and < Phase2Start + 5) calls.Add(
                Update(Channel(2, Phase2Mhz, 0), Slot1Talkgroup, Channel(2, Phase2Mhz, 1), Slot2Talkgroup));
            if (t is > 1 and < 1.8)
            {
                calls.Add(Grant(0x40, Channel(1, EncryptedMhz), EncryptedTalkgroup, 5));
                calls.Add(Update(Channel(1, EncryptedMhz), EncryptedTalkgroup, Channel(1, OutsideMhz), OutsideTalkgroup));
            }
            while (calls.Count < 2) calls.Add(NetworkStatus());
            AddFrame(dibits, [plan, calls[0], calls[1]]);
        }
        return [.. dibits];
    }

    private static byte[] Message(byte opcode, int b2, int b3, int b4, int b5, uint last) =>
        [opcode, 0, (byte)b2, (byte)b3, (byte)b4, (byte)b5, (byte)(last >> 24), (byte)(last >> 16), (byte)(last >> 8), (byte)last];

    private static byte[] NetworkStatus() => // WACN BEE00, system 2D1
        Message(0x3B, 0, 0xBE, 0xE0, 0x02, 0xD1_0000_70 | (uint)Channel(1, ControlMhz) << 8);

    private static byte[] Grant(byte service, int channel, int talkgroup, int source) =>
        [0x00, 0, service, (byte)(channel >> 8), (byte)channel, (byte)(talkgroup >> 8), (byte)talkgroup, (byte)(source >> 16), (byte)(source >> 8), (byte)source];

    private static byte[] Update(int channel1, int talkgroup1, int channel2 = 0, int talkgroup2 = 0)
    {
        if (channel2 == 0) (channel2, talkgroup2) = (channel1, talkgroup1);
        return [0x02, 0, (byte)(channel1 >> 8), (byte)channel1, (byte)(talkgroup1 >> 8), (byte)talkgroup1,
            (byte)(channel2 >> 8), (byte)channel2, (byte)(talkgroup2 >> 8), (byte)talkgroup2];
    }

    private static void AddFrame(List<byte> dibits, byte[][] messages)
    {
        const string sync = "111113113311333313133333";
        var frame = sync.Select(c => (byte)(c - '0')).ToList();
        ulong id = NetworkIdentifier(0x2D4, 0x7);
        for (int i = 62; i >= 0; i -= 2) frame.Add((byte)(id >> i & 3));
        for (int i = 0; i < 3; i++)
        {
            messages[i][0] |= (byte)(i == 2 ? 0x80 : 0); // the last block
            frame.AddRange(Trellis(messages[i]));
        }
        // A status symbol after every 35.
        for (int i = 0; i < frame.Count; i++)
        {
            dibits.Add(frame[i]);
            if (i % 35 == 34) dibits.Add(2);
        }
    }

    /// <summary>The NAC and data unit ID in their BCH(63,16) code, and a parity bit.</summary>
    private static ulong NetworkIdentifier(int nac, int unit)
    {
        ulong generator = Convert.ToUInt64("6331141367235453", 8);
        ulong word = (ulong)(nac << 4 | unit) << 47, rest = word;
        for (int bit = 62; bit >= 47; bit--)
            if ((rest >> bit & 1) != 0) rest ^= generator << (bit - 47);
        return (word | rest) << 1;
    }

    private static byte[] Trellis(byte[] message)
    {
        int crc = 0;
        foreach (byte b in message)
            for (int i = 7; i >= 0; i--)
                crc = ((crc >> 15 & 1) ^ (b >> i & 1)) != 0 ? (crc << 1 ^ 0x1021) & 0xFFFF : crc << 1 & 0xFFFF;
        crc ^= 0xFFFF;
        byte[] data = [.. message, (byte)(crc >> 8), (byte)crc];

        int[] next = [2, 12, 1, 15, 14, 0, 13, 3, 9, 7, 10, 4, 5, 11, 6, 8];
        var coded = new byte[98];
        int state = 0;
        for (int i = 0; i < 49; i++)
        {
            int input = i < 48 ? data[i / 4] >> (6 - i % 4 * 2) & 3 : 0;
            int pair = next[state * 4 + input];
            (coded[2 * i], coded[2 * i + 1]) = ((byte)(pair >> 2), (byte)(pair & 3));
            state = input;
        }

        // Pairs are sent four apart.
        var sent = new List<byte>();
        for (int first = 0; first < 4; first++)
            for (int pair = first; pair < 49; pair += 4) sent.AddRange([coded[2 * pair], coded[2 * pair + 1]]);
        return [.. sent];
    }
}
