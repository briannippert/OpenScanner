namespace OpenScanner.Server.DSP;

/// <summary>
/// P25 pi/4 DQPSK at 48 kHz: 4800 symbols/s in Phase 1, 6000 in Phase 2. Compare complex
/// samples one symbol apart, before FM discrimination. Emit held deviation levels so DSD-FME still owns framing,
/// error correction and voice. One block of latency lets us acquire on the sync word.
/// </summary>
internal sealed class P25Simulcast
{
    internal const int Phase1SymbolRate = 4800, Phase2SymbolRate = 6000;
    private const int SampleRate = 48000;
    private const int Symbols = 48;
    private readonly int _period, _size; // samples per symbol and per block
    private readonly double _innerLevel; // the output for a 45 degree step
    private readonly double[] _i, _q, _angles, _pcm;

    // Phase 2 symbols are shorter, and picking the sampling phase afresh in every block made it
    // jump between neighbours and lose symbols: a tenth of the messages of a real control channel.
    // Holding it over about ten blocks and averaging three samples lost no more than FM does.
    private const double TimingMemory = 0.9;
    private readonly double[]? _timing;
    private double _re1, _im1, _re2, _im2;
    private int _index;
    private double _power, _powerSquared, _held;

    internal P25AutoSelector? Selector { get; }
    private int _blocks, _decoded;
    private double _squaredError;

    internal P25Simulcast(bool automatic, double deviationHz, int symbolRate = Phase1SymbolRate)
    {
        _period = SampleRate / symbolRate;
        _size = Symbols * _period;
        // An eighth of a turn per symbol: 600 Hz in Phase 1, 750 Hz in Phase 2. Outer dibits are three times that.
        _innerLevel = symbolRate / 8.0 * 0.8 / deviationHz;
        _i = new double[_period];
        _q = new double[_period];
        _angles = new double[_size];
        _pcm = new double[_size];
        if (symbolRate == Phase2SymbolRate) _timing = new double[_period];
        Selector = automatic ? new() : null;
    }

    // Read by the pipeline on the same thread after each IQ batch.
    public bool TryReadQuality(out int cqpskBlocks, out double phaseError)
    {
        cqpskBlocks = _decoded;
        phaseError = 0;
        if (_blocks < 100) return false;
        if (_decoded > 0)
            phaseError = Math.Sqrt(_squaredError / (_decoded * Symbols)) * 180 / Math.PI;
        _blocks = _decoded = 0;
        _squaredError = 0;
        return true;
    }

    public void Reset()
    {
        Selector?.Reset();
        Array.Clear(_i);
        Array.Clear(_q);
        Array.Clear(_pcm);
        if (_timing != null) Array.Clear(_timing);
        _re1 = _im1 = _re2 = _im2 = 0;
        _index = _blocks = _decoded = 0;
        _squaredError = 0;
        _power = _powerSquared = _held = 0;
    }

    public double Process(double i, double q, double fm)
    {
        int p = _index % _period;
        double re = i * _i[p] + q * _q[p], im = q * _i[p] - i * _q[p];
        if (_timing != null) (re, im) = Average(re, im);
        _angles[_index] = Math.Atan2(im, re);
        _i[p] = i;
        _q[p] = q;
        double power = i * i + q * q;
        _power += power;
        _powerSquared += power * power;
        double output = _pcm[_index];
        _pcm[_index++] = fm;
        if (_index == _size)
        {
            DecodeBlock();
            _power = _powerSquared = 0;
            _index = 0;
        }
        return output;
    }

    /// <summary>The mean direction of the last three steps.</summary>
    private (double, double) Average(double re, double im)
    {
        double length = Math.Sqrt(re * re + im * im);
        if (length > 0) { re /= length; im /= length; }
        var sum = (re + _re1 + _re2, im + _im1 + _im2);
        (_re2, _im2, _re1, _im1) = (_re1, _im1, re, im);
        return sum;
    }

    private void DecodeBlock()
    {
        _blocks++;
        if (_power == 0)
        {
            Selector?.Choose(false);
            return;
        }

        // Preserve the cheap discriminator path for constant-envelope signals
        // and locked C4FM. An error-triggered trial may still need the phase.
        bool assessPhase = Selector != null && Selector.NeedsPhaseSearch
            && _size * _powerSquared >= 1.04 * _power * _power;
        if (Selector != null && !assessPhase && !Selector.Choose(false)) return;

        // All four ideal transitions (+/-45, +/-135 degrees) have the same
        // fourth power. Its concentration selects the most open sampling phase,
        // and its argument gives residual tuning error modulo a quarter of the symbol rate.
        double best = 0, offset = 0, steadiest = -1;
        int phase = 0;
        for (int p = 0; p < _period; p++)
        {
            double x = 0, y = 0;
            for (int n = p; n < _size; n += _period)
            {
                var (sin, cos) = Math.SinCos(4 * _angles[n]);
                x -= cos;
                y -= sin;
            }
            double score = x * x + y * y;
            best = Math.Max(best, score);
            double rank = _timing == null ? score : _timing[p] = TimingMemory * _timing[p] + score;
            if (rank <= steadiest) continue;
            steadiest = rank;
            phase = p;
            offset = Math.Atan2(y, x) / 4;
        }
        if (assessPhase && !Selector!.Choose(best >= 0.25 * Symbols * Symbols)) return;

        _decoded++;
        for (int n = 0; n < _size; n++)
        {
            if (n % _period == phase)
            {
                double angle = Math.IEEERemainder(_angles[n] - offset, 2 * Math.PI);
                int level = Math.Abs(angle) < Math.PI / 2 ? 1 : 3;
                double error = Math.Abs(angle) - level * Math.PI / 4;
                _squaredError += error * error;
                _held = Math.CopySign(level * _innerLevel, angle);
            }
            _pcm[n] = _held;
        }
    }
}
