using System.Numerics;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

public enum MasterProblem { Other, Silence, Level, Limiter, Peak, Click, Channel, Phase, BassPhase, BassRise, BassDrop }

public sealed record MasterIssue(double At, string Message)
{
    public MasterProblem Kind { get; init; }
    public double Duration { get; init; }
    public double? Magnitude { get; init; }
    internal string Description
    {
        get
        {
            string extent = Duration >= 0.001 ? $"   ·   {Duration:0.###} s" : "";
            string value = Magnitude is not double db ? "" : Kind switch
            {
                MasterProblem.BassPhase or MasterProblem.Phase => $"   ·   worst loss {db:0.0} dB",
                MasterProblem.Channel => $"   ·   {db:0.0} dBFS",
                MasterProblem.BassRise or MasterProblem.BassDrop => $"   ·   {db:+0.0;-0.0;0} dB",
                _ => ""
            };
            return Message + value + extent;
        }
    }
}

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
internal sealed partial class MasterCheck
{
    private const int Step = LoudnessMeter.Rate / 10;
    private List<MasterIssue> _issues = [];
    private List<double> _energies = [];
    private Intersample _leftPeak = new(), _rightPeak = new();
    private LoudnessMeter.Weight _left, _right;
    private StereoCheck _stereo = new();
    private long _frames;
    private int _silence, _lastJump = -20, _lastReduction = -20;
    private double _power, _peak, _samplePeak, _reduction;
    private long _peakAt;
    private int _silenceIndex = -1, _limiterIndex = -1;
    internal int HistorySize => _energies.Count * sizeof(double) + _issues.Count * 160 + 2048;

    public static MasterReport Measure(MixPlan plan, Action<double>? progress, CancellationToken token, MixRange? range = null,
        ExportReuse? reuse = null, bool store = true, LevelTrialPrefix? trial = null)
    {
        var window = ExportWindow.Of(plan.Length, range);
        var inspector = new MasterCheck();
        var renderer = new MixRenderer(Player.SampleRate);
        var block = new float[ExportWindow.Block * 2];
        long nextYield = 0;
        long begin;
        if (trial is { Ready: true })
            begin = trial.Restore(renderer, out inspector);
        else
        {
            begin = reuse?.Resume(window.Start, ref renderer) ?? 0;
            if (reuse != null && window.Start == 0)
                begin = reuse.ResumeScan(window.End, ref renderer, ref inspector);
        }
        for (long at = begin; at < window.End; at += ExportWindow.Block)
        {
            token.ThrowIfCancellationRequested();
            reuse?.Budget.YieldForPlayback(token, ref nextYield);
            if (store)
            {
                trial?.Remember(at, renderer, inspector);
                reuse?.Remember(at, window.Start, renderer);
                if (window.Start == 0) reuse?.SaveScan(at, window.End, renderer, inspector);
            }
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
        if (reduction <= 3) _limiterIndex = -1;
        else if (_limiterIndex >= 0)
        {
            var first = _issues[_limiterIndex];
            double worst = Math.Max(first.Magnitude ?? 0, reduction);
            _issues[_limiterIndex] = first with
            {
                Magnitude = worst,
                Message = $"Limiter reduction {worst:F1} dB",
                Duration = (double)(_frames + stereo.Length / 2) / Player.SampleRate - first.At
            };
        }
        else if (_energies.Count - _lastReduction >= 20)
        {
            _lastReduction = _energies.Count;
            _limiterIndex = _issues.Count;
            _issues.Add(new((double)_frames / Player.SampleRate, $"Limiter reduction {reduction:F1} dB")
            {
                Kind = MasterProblem.Limiter, Magnitude = reduction,
                Duration = (double)(stereo.Length / 2) / Player.SampleRate
            });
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
            if (_silence == 10)
            {
                _silenceIndex = _issues.Count;
                _issues.Add(new((_energies.Count - 10) / 10.0, "At least 1 s of silence")
                    { Kind = MasterProblem.Silence, Duration = 1 });
            }
            else if (_silence > 10)
                _issues[_silenceIndex] = _issues[_silenceIndex] with { Duration = _silence / 10.0 };
            _power = _samplePeak = 0;
            if (_energies.Count < 8 || _energies.Count - _lastJump < 20) continue;
            double before = Four(4), after = Four(0);
            if (Math.Min(before, after) > -48 && Math.Abs(before - after) >= 9)
            {
                _lastJump = _energies.Count;
                _issues.Add(new((_energies.Count - 4) / 10.0, $"Level change {after - before:+0.0;-0.0} LU in 0.4 s")
                    { Kind = MasterProblem.Level, Duration = 0.4, Magnitude = after - before });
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
            _issues.Add(new((double)_peakAt / Player.SampleRate, $"True peak {Db(_peak):F1} dBTP")
                { Kind = MasterProblem.Peak, Magnitude = Db(_peak) });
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
        internal void SaveState(BinaryWriter writer)
        {
            writer.Write(_index);
            for (int i = 0; i < Taps; i++) writer.Write(_ring[i]);
        }

        internal void LoadState(BinaryReader reader)
        {
            _index = reader.ReadInt32();
            if ((uint)_index >= Taps) throw new InvalidDataException("Invalid true-peak cursor.");
            for (int i = 0; i < Taps; i++)
            {
                float value = reader.ReadSingle();
                if (!float.IsFinite(value)) throw new InvalidDataException("Invalid true-peak sample.");
                _ring[i] = _ring[i + Taps] = value;
            }
        }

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
