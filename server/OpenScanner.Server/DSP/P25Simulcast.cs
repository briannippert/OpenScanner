namespace OpenScanner.Server.DSP;

/// <summary>
/// Phase 1 pi/4 DQPSK at 48 kHz. Compare complex samples one symbol apart, before
/// FM discrimination. Emit held deviation levels so DSD-FME still owns framing,
/// error correction and voice. One block of latency lets us acquire on the sync word.
/// </summary>
internal sealed class P25Simulcast(bool automatic, double deviationHz)
{
    private const int Period = 10; // 48000 / 4800
    private const int Symbols = 48;
    private const int Size = Symbols * Period;
    private readonly double[] _i = new double[Period], _q = new double[Period];
    private readonly double[] _angles = new double[Size], _pcm = new double[Size];
    private int _index;
    private double _power, _powerSquared, _held;

    internal P25AutoSelector? Selector { get; } = automatic ? new() : null;
    private int _blocks, _decoded;
    private double _squaredError;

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
        _index = _blocks = _decoded = 0;
        _squaredError = 0;
        _power = _powerSquared = _held = 0;
    }

    public double Process(double i, double q, double fm)
    {
        int p = _index % Period;
        _angles[_index] = Math.Atan2(q * _i[p] - i * _q[p], i * _i[p] + q * _q[p]);
        _i[p] = i;
        _q[p] = q;
        double power = i * i + q * q;
        _power += power;
        _powerSquared += power * power;
        double output = _pcm[_index];
        _pcm[_index++] = fm;
        if (_index == Size)
        {
            DecodeBlock();
            _power = _powerSquared = 0;
            _index = 0;
        }
        return output;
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
            && Size * _powerSquared >= 1.04 * _power * _power;
        if (Selector != null && !assessPhase && !Selector.Choose(false)) return;

        // All four ideal transitions (+/-45, +/-135 degrees) have the same
        // fourth power. Its concentration selects the most open sampling phase,
        // and its argument gives residual tuning error modulo 1200 Hz.
        double best = 0, offset = 0;
        int phase = 0;
        for (int p = 0; p < Period; p++)
        {
            double x = 0, y = 0;
            for (int n = p; n < Size; n += Period)
            {
                var (sin, cos) = Math.SinCos(4 * _angles[n]);
                x -= cos;
                y -= sin;
            }
            double score = x * x + y * y;
            if (score <= best) continue;
            best = score;
            phase = p;
            offset = Math.Atan2(y, x) / 4;
        }
        if (assessPhase && !Selector!.Choose(best >= 0.25 * Symbols * Symbols)) return;

        _decoded++;
        for (int n = 0; n < Size; n++)
        {
            if (n % Period == phase)
            {
                double angle = Math.IEEERemainder(_angles[n] - offset, 2 * Math.PI);
                // Inner and outer dibits correspond to 600 and 1800 Hz.
                int level = Math.Abs(angle) < Math.PI / 2 ? 1 : 3;
                double error = Math.Abs(angle) - level * Math.PI / 4;
                _squaredError += error * error;
                _held = Math.CopySign(level * 600, angle) * 0.8 / deviationHz;
            }
            _pcm[n] = _held;
        }
    }
}
