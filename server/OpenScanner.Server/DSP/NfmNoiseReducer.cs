using System.Numerics;
using System.Runtime.InteropServices;

namespace OpenScanner.Server.DSP;

/// <summary>Streaming spectral subtraction for one 48 kHz mono channel. One frame of latency.</summary>
internal sealed class NfmNoiseReducer
{
    private const int Size = 1024;
    private const int Hop = Size / 4;
    private static readonly double[] Window = Enumerable.Range(0, Size)
        .Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size)).ToArray();
    private readonly double[] _input = new double[Size], _output = new double[Size];
    private readonly Complex[] _bins = new Complex[Size];
    private readonly double[] _power = new double[Size / 2 + 1];
    private readonly double[] _gain = new double[Size / 2 + 1];
    private int _offset;
    private double _noise;
    private long _lastChunk;

    public byte[] Process(byte[] pcm, string level)
    {
        var (amount, floor) = level switch
        {
            "light" => (1.0, 0.35),
            "moderate" => (2.2, 0.12),
            "aggressive" => (3.0, 0.06),
            _ => (0.0, 1.0)
        };
        if (amount == 0)
        {
            _lastChunk = 0;
            return pcm;
        }

        // A closed squelch stops delivering samples. Never play an old overlap on a new call.
        long now = Environment.TickCount64;
        if (_lastChunk == 0 || now - _lastChunk > 500)
        {
            Array.Clear(_input);
            Array.Clear(_output);
            Array.Clear(_gain);
            _offset = 0;
            _noise = 0;
        }
        _lastChunk = now;

        // The pipeline still needs its original samples for signaling.
        var result = new byte[pcm.Length];
        var samples = MemoryMarshal.Cast<byte, short>(result.AsSpan());
        foreach (short sample in MemoryMarshal.Cast<byte, short>(pcm))
        {
            _input[Size - Hop + _offset] = sample;
            samples[0] = (short)Math.Clamp(Math.Round(_output[_offset]), short.MinValue, short.MaxValue);
            samples = samples[1..];
            if (++_offset == Hop)
            {
                Frame(amount, floor);
                _offset = 0;
            }
        }
        return result;
    }

    private void Frame(double amount, double floor)
    {
        for (int i = 0; i < Size; i++) _bins[i] = _input[i] * Window[i];
        FftSharp.FFT.Forward(_bins);
        for (int i = 0; i < _power.Length; i++)
            _power[i] = _bins[i].Real * _bins[i].Real + _bins[i].Imaginary * _bins[i].Imaginary;

        // Estimate broadband hiss from the lower quartile of 375–3328 Hz bins.
        // For Gaussian noise the 25th percentile is -ln(.75) times mean power.
        Span<double> band = stackalloc double[64];
        _power.AsSpan(8, band.Length).CopyTo(band);
        band.Sort();
        double estimate = band[16] / 0.288;
        // Follow quieter pauses quickly, louder speech slowly.
        _noise += (estimate - _noise) * (_noise == 0 ? 1 : estimate < _noise ? 0.25 : 0.025);
        for (int i = 0; i < _gain.Length; i++)
        {
            double local = (_power[Math.Max(0, i - 1)] + 2 * _power[i]
                + _power[Math.Min(Size / 2, i + 1)]) / 4;
            double target = Math.Max(floor, 1 - amount * _noise / (local + 1e-9));
            _gain[i] += (target - _gain[i]) * (target > _gain[i] ? 0.7 : 0.55);
            _bins[i] *= _gain[i];
            if (i > 0 && i < Size / 2) _bins[Size - i] *= _gain[i];
        }
        FftSharp.FFT.Inverse(_bins);
        Array.Copy(_input, Hop, _input, 0, Size - Hop);
        Array.Copy(_output, Hop, _output, 0, Size - Hop);
        Array.Clear(_output, Size - Hop, Hop);
        // Four overlapping squared Hann windows sum to 1.5.
        for (int i = 0; i < Size; i++) _output[i] += _bins[i].Real * Window[i] / 1.5;
    }
}
