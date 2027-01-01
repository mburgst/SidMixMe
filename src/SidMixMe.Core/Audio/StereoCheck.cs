namespace SidMixMe.Audio;

/// <summary>Monitor the post-limiter output without changing the PCM. Use
/// the mean energy of the two channels as the stereo reference. A centred
/// signal keeps its level in (L+R)/2, a hard pan alone loses only 3 dB.</summary>
internal sealed class StereoCheck
{
    private const int Size = Player.SampleRate / 20;
    private static readonly double Alpha = 1 - Math.Exp(-Math.Tau * 155 / Player.SampleRate);
    private double _leftLow, _rightLow, _leftBass, _rightBass;
    private double _power, _mono, _bottom, _bassMono, _maxL, _maxR;
    private double _lastLeft, _lastRight, _changeL, _changeR;
    private int _monoRun, _bassRun, _dropRun, _riseRun;
    private long _block, _lastPeak = -60, _lastClick = -60, _lastBass = -60;
    private double _bed;

    internal void Add(ReadOnlySpan<float> samples, long frame, List<MasterIssue> issues)
    {
        for (int i = 0; i < samples.Length; i += 2, frame++)
        {
            double l = samples[i], r = samples[i + 1];
            // A large step followed by an immediate reverse step on the
            // same channel is more specific than a steep SID attack alone.
            double dl = l - _lastLeft, dr = r - _lastRight;
            if (frame >= 2 && _block - _lastClick >= 40)
            {
                bool left = dl * _changeL < -0.22 && Math.Abs(dl + _changeL) < 0.12;
                bool right = dr * _changeR < -0.22 && Math.Abs(dr + _changeR) < 0.12;
                if (left != right)
                {
                    _lastClick = _block;
                    issues.Add(new((frame - 1d) / Player.SampleRate, $"Possible click · {(left ? "left" : "right")} channel"));
                }
            }
            (_lastLeft, _lastRight, _changeL, _changeR) = (l, r, dl, dr);
            _maxL = Math.Max(_maxL, Math.Abs(l));
            _maxR = Math.Max(_maxR, Math.Abs(r));
            _leftLow += Alpha * (l - _leftLow);
            _rightLow += Alpha * (r - _rightLow);
            _leftBass += Alpha * (_leftLow - _leftBass);
            _rightBass += Alpha * (_rightLow - _rightBass);
            _power += (l * l + r * r) * 0.5;
            _mono += (l + r) * (l + r) * 0.25;
            _bottom += (_leftBass * _leftBass + _rightBass * _rightBass) * 0.5;
            _bassMono += (_leftBass + _rightBass) * (_leftBass + _rightBass) * 0.25;
            if ((frame + 1) % Size == 0) Analyse(issues, Size);
        }
    }

    internal void Finish(long frames, List<MasterIssue> issues)
    {
        if (frames % Size != 0) Analyse(issues, (int)(frames % Size));
    }

    private void Analyse(List<MasterIssue> issues, int frames)
    {
        if (_block - _lastPeak >= 40 && Math.Max(_maxL, _maxR) >= 0.88 && Math.Min(_maxL, _maxR) < 0.28)
        {
            _lastPeak = _block;
            issues.Add(new(_block / 20d, $"One-sided peak · {(_maxL > _maxR ? "left" : "right")} channel"));
        }
        bool active = _power > frames * 0.00001;
        bool cancel = active && _mono < 0.25 * _power;
        bool thin = active && _bottom > 0.05 * _power && _bassMono < 0.125 * _bottom;
        _monoRun = cancel ? _monoRun + 1 : 0;
        _bassRun = thin ? _bassRun + 1 : 0;
        double onset = (_block - 1) / 20d;
        if (_monoRun == 2) issues.Add(new(onset, "Phase cancellation · over 6 dB lost in mono"));
        if (_bassRun == 2) issues.Add(new(onset, "Bass cancellation · over 9 dB lost in mono"));

        // Suppress isolated kicks. Look for an abrupt, sustained departure
        // from the recent low end while the rest of the mix is still audible.
        double low = _bottom / frames;
        bool reference = active && _block >= 8 && _bed > 0.0001;
        _riseRun = reference && low > 16 * _bed && low > 0.006 ? _riseRun + 1 : 0;
        _dropRun = reference && low < 0.025 * _bed ? _dropRun + 1 : 0;
        if ((_riseRun == 3 || _dropRun == 5) && _block - _lastBass > 40)
        {
            _lastBass = _block;
            issues.Add(new((_block - (_riseRun == 3 ? 2 : 4)) / 20d,
                _riseRun == 3 ? "Bass rises over 12 dB · check overlapping parts" : "Bass drops over 16 dB · check the handover"));
        }
        if (_riseRun is not (1 or 2) && _dropRun is not (>= 1 and <= 4))
            _bed += (low - _bed) * (_block == 0 ? 1 : 0.125);
        _block++;
        _power = _mono = _bottom = _bassMono = _maxL = _maxR = 0;
    }
}
