namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>LZ4 blocks of a known size, as RadioFoundry sends and takes its codeplug.</summary>
public static class Lz4Block
{
    /// <summary>Wraps data as literals, without compressing: valid LZ4, and the blocks are only 4 KB.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        var stream = new List<byte>(data.Length + data.Length / 255 + 2) { (byte)(Math.Min(data.Length, 15) << 4) };
        if (data.Length >= 15)
        {
            int rest = data.Length - 15;
            for (; rest >= 255; rest -= 255) stream.Add(255);
            stream.Add((byte)rest);
        }
        stream.AddRange(data);
        return stream.ToArray();
    }

    /// <summary>Decodes a block that must come out at exactly <paramref name="size"/> bytes.</summary>
    /// <exception cref="InvalidDataException">The stream is corrupt.</exception>
    public static byte[] Decode(ReadOnlySpan<byte> stream, int size)
    {
        var data = new byte[size];
        int i = 0, o = 0;
        try
        {
            while (i < stream.Length)
            {
                int token = stream[i++];
                int literals = Length(stream, ref i, token >> 4);
                stream.Slice(i, literals).CopyTo(data.AsSpan(o));
                i += literals;
                o += literals;
                if (i == stream.Length) break;

                int distance = stream[i] | stream[i + 1] << 8;
                i += 2;
                int match = Length(stream, ref i, token & 15) + 4;
                if (distance == 0) throw new InvalidDataException("Corrupt LZ4 block.");
                for (; match > 0; match--, o++) data[o] = data[o - distance];       // may overlap: byte by byte
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException)
        {
            throw new InvalidDataException("Corrupt LZ4 block.", ex);
        }
        return o == size ? data : throw new InvalidDataException("Corrupt LZ4 block.");
    }

    private static int Length(ReadOnlySpan<byte> stream, ref int i, int length)
    {
        if (length < 15) return length;
        byte more;
        do length += more = stream[i++]; while (more == 255);
        return length;
    }
}
