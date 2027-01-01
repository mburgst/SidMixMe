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
    private int _phaseAt, _thinAt, _bassAt;
    private double _phaseMax, _thinMax, _bassMax;
    internal StereoCheck Copy() => (StereoCheck)MemberwiseClone();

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
                    issues.Add(new((frame - 1d) / Player.SampleRate, $"Possible click · {(left ? "left" : "right")} channel")
                        { Kind = MasterProblem.Click, Duration = 1d / Player.SampleRate, Magnitude = Math.Abs(left ? dl : dr) });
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
            if ((frame + 1) % Size == 0) Analyse(issues, Size, frame + 1);
        }
    }

    internal void Finish(long frames, List<MasterIssue> issues)
    {
        if (frames % Size != 0) Analyse(issues, (int)(frames % Size), frames);
    }

    private void Analyse(List<MasterIssue> issues, int frames, long endFrame)
    {
        if (_block - _lastPeak >= 40 && Math.Max(_maxL, _maxR) >= 0.88 && Math.Min(_maxL, _maxR) < 0.28)
        {
            _lastPeak = _block;
            issues.Add(new(_block / 20d, $"One-sided peak · {(_maxL > _maxR ? "left" : "right")} channel")
                { Kind = MasterProblem.Channel, Magnitude = 20 * Math.Log10(Math.Max(_maxL, _maxR)), Duration = (double)frames / Player.SampleRate });
        }
        bool active = _power > frames * 0.00001;
        bool cancel = active && _mono < 0.25 * _power;
        bool thin = active && _bottom > 0.05 * _power && _bassMono < 0.125 * _bottom;
        _monoRun = cancel ? _monoRun + 1 : 0;
        _bassRun = thin ? _bassRun + 1 : 0;
        double end = (double)endFrame / Player.SampleRate;
        // Cap the displayed loss of an exact null at the measurement floor.
        static double Difference(double high, double low) =>
            10 * Math.Log10(Math.Clamp(high / Math.Max(low, 1e-20), 1, 1e12));
        void Track(int count, int threshold, double value, MasterProblem kind, string message,
            ref double max, ref int index)
        {
            if (count == 0) return;
            if (count == 1) (max, index) = (value, -1);
            if (Math.Abs(value) > Math.Abs(max)) max = value;
            if (count == threshold)
            {
                if (kind is MasterProblem.BassRise or MasterProblem.BassDrop)
                {
                    if (_block - _lastBass <= 40) return;
                    _lastBass = _block;
                }
                index = issues.Count;
                issues.Add(new((_block - count + 1) / 20d, message) { Kind = kind });
            }
            if (index >= 0)
                issues[index] = issues[index] with { Duration = end - issues[index].At, Magnitude = max };
        }
        Track(_monoRun, 2, cancel ? Difference(_power, _mono) : 0, MasterProblem.Phase,
            "Phase cancellation · over 6 dB lost in mono", ref _phaseMax, ref _phaseAt);
        Track(_bassRun, 2, thin ? Difference(_bottom, _bassMono) : 0, MasterProblem.BassPhase,
            "Bass cancellation · over 9 dB lost in mono", ref _thinMax, ref _thinAt);

        // Suppress isolated kicks. Look for an abrupt, sustained departure
        // from the recent low end while the rest of the mix is still audible.
        double low = _bottom / frames;
        bool reference = active && _block >= 8 && _bed > 0.0001;
        _riseRun = reference && low > 16 * _bed && low > 0.006 ? _riseRun + 1 : 0;
        _dropRun = reference && low < 0.025 * _bed ? _dropRun + 1 : 0;
        Track(_riseRun, 3, _riseRun > 0 ? Difference(low, _bed) : 0, MasterProblem.BassRise,
            "Bass rises over 12 dB · check overlapping parts", ref _bassMax, ref _bassAt);
        Track(_dropRun, 5, _dropRun > 0 ? -Difference(_bed, low) : 0, MasterProblem.BassDrop,
            "Bass drops over 16 dB · check the handover", ref _bassMax, ref _bassAt);
        if (_riseRun is not (1 or 2) && _dropRun is not (>= 1 and <= 4))
            _bed += (low - _bed) * (_block == 0 ? 1 : 0.125);
        _block++;
        _power = _mono = _bottom = _bassMono = _maxL = _maxR = 0;
    }
}
