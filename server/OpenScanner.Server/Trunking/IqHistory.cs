namespace OpenScanner.Server.Trunking;

/// <summary>
/// The last moments of a capture. A call has already started by the time its announcement has been
/// decoded, so its decoder is given what it missed. Used only on the capture thread.
/// </summary>
internal sealed class IqHistory(int sampleRate)
{
    private const double Seconds = 0.4;
    // Whole I/Q pairs.
    private readonly byte[] _ring = new byte[(int)(sampleRate * Seconds) * 2];
    private int _next;
    private bool _full;

    public void Append(ReadOnlySpan<byte> iq)
    {
        if (iq.Length > _ring.Length) iq = iq[^_ring.Length..];
        int first = Math.Min(iq.Length, _ring.Length - _next);
        iq[..first].CopyTo(_ring.AsSpan(_next));
        iq[first..].CopyTo(_ring);
        _full |= _next + iq.Length >= _ring.Length;
        _next = (_next + iq.Length) % _ring.Length;
    }

    /// <summary>Everything kept, oldest first.</summary>
    public byte[] ToArray() => _full ? [.. _ring.AsSpan(_next), .. _ring.AsSpan(0, _next)] : _ring[.._next];
}
