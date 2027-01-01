using System.Numerics;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

public sealed record MasterIssue(double At, string Message);

/// <summary>Measurements of the final stereo signal, after the look-ahead limiter and before lossy encoding.</summary>
public sealed record MasterReport(double? Lufs, double TruePeakDb, double ReductionDb, IReadOnlyList<MasterIssue> Issues)
{
    public const double CeilingDb = -1;
    public double GainDb(double target)
    {
        if (!double.IsFinite(target) || target is < -35 or > -8)
            throw new ArgumentOutOfRangeException(nameof(target), "Choose a target between -35 and -8 LUFS.");
        return Lufs is double level ? Math.Min(target - level, CeilingDb - TruePeakDb) : 0;
    }
}

/// <summary>Stream 100 ms K-weighted energies and 4x oversampled peaks. No hour-long PCM allocation.</summary>
internal sealed class MasterCheck
{
    private const int Step = LoudnessMeter.Rate / 10;
    private readonly List<MasterIssue> _issues = [];
    private readonly List<double> _energies = [];
    private readonly Intersample _leftPeak = new(), _rightPeak = new();
    private LoudnessMeter.Weight _left, _right;
    private readonly StereoCheck _stereo = new();
    private long _frames;
    private int _silence, _lastJump = -20, _lastReduction = -20;
    private double _power, _peak, _samplePeak, _reduction;
    private long _peakAt;

    public static MasterReport Measure(MixPlan plan, Action<double>? progress, CancellationToken token, MixRange? range = null,
        ExportReuse? reuse = null)
    {
        var window = ExportWindow.Of(plan.Length, range);
        var inspector = new MasterCheck();
        var renderer = new MixRenderer(Player.SampleRate);
        var block = new float[ExportWindow.Block * 2];
        long begin = reuse?.Resume(window.Start, ref renderer) ?? 0;
        for (long at = begin; at < window.End; at += ExportWindow.Block)
        {
            token.ThrowIfCancellationRequested();
            reuse?.Remember(at, window.Start, renderer);
            Span<float> stereo = window.Read(plan, renderer, block, at);
            float gain = renderer.TakeMinimumGain();
            if (!stereo.IsEmpty) inspector.Add(stereo, gain);
            if ((at - begin) % (ExportWindow.Block * 4) == 0) progress?.Invoke((double)(at - begin) / (window.End - begin));
        }
        progress?.Invoke(1);
        MasterReport report = inspector.Finish();
        if (window.Start == 0) return report;
        double from = (double)window.Start / Player.SampleRate;
        return report with { Issues = [.. report.Issues.Select(i => i with { At = i.At + from })] };
    }

    private static double Db(double amplitude) => 20 * Math.Log10(amplitude);

    private void Peak(float left, float right, long frame)
    {
        double value = Math.Max(_leftPeak.Next(left), _rightPeak.Next(right));
        if (value > _peak)
            (_peak, _peakAt) = (value, Math.Max(0, frame - Intersample.Delay));
    }

    internal void Add(ReadOnlySpan<float> stereo, float minimumGain)
    {
        _stereo.Add(stereo, _frames, _issues);
        double reduction = -Db(minimumGain);
        _reduction = Math.Max(reduction, _reduction);
        if (reduction > 3 && _energies.Count - _lastReduction >= 20)
        {
            _lastReduction = _energies.Count;
            _issues.Add(new((double)_frames / Player.SampleRate, $"Limiter reduction {reduction:F1} dB"));
        }
        for (int i = 0; i < stereo.Length; i += 2)
        {
            float left = stereo[i], right = stereo[i + 1];
            Peak(left, right, _frames);
            _power += _left.Energy(left) + _right.Energy(right);
            _samplePeak = Math.Max(_samplePeak, Math.Max(Math.Abs(left), Math.Abs(right)));
            if (++_frames % Step != 0) continue;
            _energies.Add(_power / Step);
            _silence = _samplePeak < 0.00056234 ? _silence + 1 : 0; // -65 dBFS
            if (_silence == 10) _issues.Add(new((_energies.Count - 10) / 10.0, "At least 1 s of silence"));
            _power = _samplePeak = 0;
            if (_energies.Count < 8 || _energies.Count - _lastJump < 20) continue;
            double before = Four(4), after = Four(0);
            if (Math.Min(before, after) > -48 && Math.Abs(before - after) >= 9)
            {
                _lastJump = _energies.Count;
                _issues.Add(new((_energies.Count - 4) / 10.0, $"Level change {after - before:+0.0;-0.0} LU in 0.4 s"));
            }
        }

        double Four(int back)
        {
            int end = _energies.Count - back;
            return LoudnessMeter.ToLufs((_energies[end - 1] + _energies[end - 2] + _energies[end - 3] + _energies[end - 4]) / 4);
        }
    }

    internal MasterReport Finish()
    {
        _stereo.Finish(_frames, _issues);
        for (int i = 0; i < Intersample.Taps; i++) Peak(0, 0, _frames + i);
        if (_frames % Step != 0) _energies.Add(_power / (_frames % Step));
        double integrated = _frames == 0 ? 0 : LoudnessMeter.IntegratedPower([.. _energies], _frames);
        if (Db(_peak) > MasterReport.CeilingDb)
            _issues.Add(new((double)_peakAt / Player.SampleRate, $"True peak {Db(_peak):F1} dBTP"));
        return new(integrated > 0 ? LoudnessMeter.ToLufs(integrated) : null,
            Db(_peak), _reduction, Array.AsReadOnly(_issues.OrderBy(i => i.At).ToArray()));
    }

    // One integral phase plus three fractional delays. Blackman-windowed sinc,
    // normalised separately for each phase. Double the ring for contiguous SIMD reads.
    private sealed class Intersample
    {
        public const int Taps = 32, Delay = Taps / 2;
        private static readonly float[] A = Coefficients(0.25), B = Coefficients(0.5), C = Coefficients(0.75);
        private readonly float[] _ring = new float[Taps * 2];
        private int _index;

        internal float Next(float sample)
        {
            _ring[_index] = _ring[_index + Taps] = sample;
            _index = (_index + 1) & (Taps - 1);
            float a = 0, b = 0, c = 0;
            for (int i = 0; i < Taps; i += Vector<float>.Count)
            {
                var chunk = new Vector<float>(_ring, _index + i);
                a += Vector.Dot(chunk, new Vector<float>(A, i));
                b += Vector.Dot(chunk, new Vector<float>(B, i));
                c += Vector.Dot(chunk, new Vector<float>(C, i));
            }
            return Math.Max(Math.Max(Math.Abs(a), Math.Abs(b)), Math.Max(Math.Abs(c), Math.Abs(_ring[_index + Delay - 1])));
        }

        private static float[] Coefficients(double phase)
        {
            float[] coefficients = new float[Taps];
            for (int i = 0; i < Taps; i++)
            {
                double d = Math.PI * (i - (Delay - 1 + phase));
                double window = 0.42 + 0.5 * Math.Cos(d / Delay) + 0.08 * Math.Cos(2 * d / Delay);
                coefficients[i] = (float)(Math.Sin(d) / d * window);
            }
            float sum = coefficients.Sum();
            for (int i = 0; i < Taps; i++) coefficients[i] /= sum;
            return coefficients;
        }
    }
}
