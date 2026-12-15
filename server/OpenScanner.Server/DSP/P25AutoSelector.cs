namespace OpenScanner.Server.DSP;

/// <summary>One selector per Auto channel. Frame results arrive on the decoder
/// thread. Only the IQ thread changes the output mode, at 10 ms boundaries.</summary>
internal sealed class P25AutoSelector
{
    private const int ValidFrameHold = 60;
    private const int TrialHold = 40;
    private int _feedback, _hold, _opposite, _failures, _failureAge;
    private bool _simulcast;

    // A confirmed C4FM block needs no phase search.
    internal bool NeedsPhaseSearch => _simulcast || _hold == 0;

    internal void Report(bool valid) => Interlocked.Exchange(ref _feedback, valid ? 1 : -1);

    internal void Reset()
    {
        _simulcast = false;
        _hold = _opposite = _failures = _failureAge = 0;
        Interlocked.Exchange(ref _feedback, 0);
    }

    internal bool Choose(bool cqpsk)
    {
        // LDU1 and LDU2 alternate every 180 ms. Bridge missed checks and short
        // fades, but let a quiet channel acquire a different signal again.
        int result = Interlocked.Exchange(ref _feedback, 0);
        if (result > 0)
        {
            _failures = 0;
            _hold = ValidFrameHold;
        }
        else if (result < 0)
        {
            _failureAge = 0;
            if (++_failures >= 3) Switch();
        }
        else if (_failures > 0 && ++_failureAge >= ValidFrameHold)
        {
            _failures = 0;
        }

        if (_hold > 0)
        {
            _hold--;
            _opposite = 0;
        }
        // Acquire on two consecutive phase matches. Require 150 ms of
        // contrary evidence before abandoning a simulcast signal.
        else if (cqpsk == _simulcast) _opposite = 0;
        else if (++_opposite >= (_simulcast ? 15 : 2)) Switch();

        return _simulcast;
    }

    private void Switch()
    {
        _simulcast = !_simulcast;
        _failures = _opposite = 0;
        _hold = TrialHold;
    }
}
