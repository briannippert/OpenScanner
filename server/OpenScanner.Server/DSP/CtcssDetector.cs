namespace OpenScanner.Server.DSP;

/// <summary>Detect a continuous receive tone in the FM discriminator before voice filtering.</summary>
internal sealed class CtcssDetector
{
    private readonly Biquad _hp, _lp1, _lp2;
    private readonly int _length;
    private readonly double _cos, _sin;
    private double _x = 1, _y, _i, _q, _energy, _lastI, _lastQ;
    private int _count;
    private bool _candidate;

    public bool Present { get; private set; }

    public CtcssDetector(int sampleRate, double hz)
    {
        _hp = Biquad.HighPass(sampleRate, 45, 0.707);
        _lp1 = Biquad.LowPass(sampleRate, 270, 0.5411961);
        _lp2 = Biquad.LowPass(sampleRate, 270, 1.306563);
        _length = sampleRate / 10;
        (_sin, _cos) = Math.SinCos(2 * Math.PI * hz / sampleRate);
    }

    public void Push(double sample)
    {
        double v = _lp2.Process(_lp1.Process(_hp.Process(sample)));
        _energy += v * v;
        _i += v * _x;
        _q += v * _y;
        (_x, _y) = (_x * _cos - _y * _sin, _y * _cos + _x * _sin);
        if (++_count < _length) return;

        // Require a dominant component across two 100 ms windows. Adjacent PL tones can
        // pass the energy test but drift in phase by more than 1.25 Hz relative to target.
        bool strong = _energy > _length * 0.000004 &&
            2 * (_i * _i + _q * _q) > 0.40 * _energy * _length;
        double dot = _lastI * _i + _lastQ * _q;
        double cross = _lastI * _q - _lastQ * _i;
        Present = strong && _candidate && dot > Math.Abs(cross);
        _candidate = strong;
        _lastI = _i;
        _lastQ = _q;
        _count = 0;
        _i = _q = _energy = 0;
    }
}
