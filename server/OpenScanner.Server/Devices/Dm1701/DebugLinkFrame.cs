using System.Buffers.Binary;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>
/// Framing of RadioFoundry's debug link: <c>A5 5A</c>, command, sequence, length, payload, CRC-16/CCITT-FALSE over
/// everything from the command on. Replies set the command's top bit and start their payload with a status byte.
/// </summary>
public static class DebugLinkFrame
{
    /// <summary>Status byte of a request that was accepted.</summary>
    public const byte StatusOk = 0;

    /// <summary>Status byte of a request that should be sent again shortly.</summary>
    public const byte StatusBusy = 3;

    /// <summary>Status byte of something the radio doesn't have.</summary>
    public const byte StatusUnavailable = 4;

    private const int HeaderLength = 6;
    private const int CrcLength = 2;

    /// <summary>Builds a request or reply frame.</summary>
    public static byte[] Build(byte command, byte sequence, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[HeaderLength + payload.Length + CrcLength];
        frame[0] = 0xA5;
        frame[1] = 0x5A;
        frame[2] = command;
        frame[3] = sequence;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(HeaderLength));
        BinaryPrimitives.WriteUInt16LittleEndian(
            frame.AsSpan(HeaderLength + payload.Length), Crc(frame.AsSpan(2, 4 + payload.Length)));
        return frame;
    }

    /// <summary>Reads a frame that fills the datagram. False when it is malformed or its CRC is wrong.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out byte command, out byte sequence, out byte[] payload)
    {
        command = sequence = 0;
        payload = Array.Empty<byte>();
        if (data.Length < HeaderLength + CrcLength || data[0] != 0xA5 || data[1] != 0x5A) return false;

        int length = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (data.Length < HeaderLength + length + CrcLength) return false;
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[(HeaderLength + length)..]) != Crc(data.Slice(2, 4 + length))) return false;

        command = data[2];
        sequence = data[3];
        payload = data.Slice(HeaderLength, length).ToArray();
        return true;
    }

    /// <summary>
    /// Takes the first whole frame off the front of what has arrived, with anything before it; null while there is none.
    /// </summary>
    public static byte[]? TakeFrame(List<byte> received)
    {
        int start = 0;
        while (start < received.Count && (received[start] != 0xA5 || (start + 1 < received.Count && received[start + 1] != 0x5A))) start++;
        received.RemoveRange(0, start);
        if (received.Count < HeaderLength) return null;
        int length = HeaderLength + (received[4] | received[5] << 8) + CrcLength;
        if (received.Count < length) return null;
        var frame = received.GetRange(0, length).ToArray();
        received.RemoveRange(0, length);
        return frame;
    }

    /// <summary>CRC-16/CCITT-FALSE.</summary>
    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (ushort)((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    /// <summary>CRC-32 as zlib computes it, which the radio uses for blocks of its flash.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
