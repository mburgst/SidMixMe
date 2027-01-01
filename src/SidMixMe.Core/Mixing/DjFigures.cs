using System.Numerics;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    private static bool Measured(Clip c) => !c.GridByHand && c.GridAnchors is not { Length: > 0 } &&
        c.Loop is null && c.Analysis is { Patterns.MeasuredBeats: true, Bpm: > 0 };

    private static double BeatAt(Clip c, double at) => (at - c.Analysis!.FirstBeat) * c.Analysis.Bpm!.Value / 60;

    private static double Period(Clip clip, int voice, double from, double until, double fallback)
    {
        if (!Measured(clip)) return fallback;
        double beat = 60 / clip.Analysis!.Bpm!.Value;
        double first = BeatAt(clip, from);
        int start = (int)Math.Round(first), count = (int)Math.Round(fallback / beat);
        if (Math.Abs(first - start) > 0.06 || count is not (3 or 4 or 6 or 8) ||
            Math.Abs(count - fallback / beat) > 0.02) return fallback;
        int available = (int)Math.Floor((until - from) / beat + 1e-6);
        int beats = clip.Analysis.Patterns!.LoopBeats(start, voice, count, available);
        return beats == count ? fallback : beats * beat;
    }

    // Score each pair of simultaneous pitch classes, including close clashes
    // inside an arpeggio. Ignore octaves and give a fifth nearly unison weight.
    private static double Harmony(int notes, int lead, int shift)
    {
        ReadOnlySpan<double> weight = [1, -1, -0.15, 0.6, 0.6, 0.8, -0.8, 0.8, 0.6, 0.6, -0.15, -1];
        double sum = 0;
        int n = 0;
        for (int a = notes; a != 0; a &= a - 1)
        for (int b = lead; b != 0; b &= b - 1)
        {
            int interval = BitOperations.TrailingZeroCount(a) - BitOperations.TrailingZeroCount(b);
            sum += weight[(interval + shift % 12 + 24) % 12];
            n++;
        }
        return sum / n;
    }

    // Walk the actual loop against the host grid. The two spans can differ
    // (double time, three against four or a speed correction on the insert).
    internal static double? FigureFit(Clip source, int voice, double from, double period, double span,
        Clip host, int lead, double at, double duration, double offset = 0)
    {
        if (!Measured(source) || !Measured(host) || period <= 0 || duration <= 0 || span <= 0 || lead <= 0) return null;
        double pitch = source.Semitones - host.Semitones;
        if (Math.Abs(pitch - Math.Round(pitch)) > 0.1) return null;
        int steps = Math.Clamp((int)Math.Round(duration * host.Analysis!.Bpm!.Value / 60), 2, 64);
        double total = 0;
        int heard = 0;
        for (int i = 0; i < steps; i++)
        {
            double t = (i + 0.5) / steps;
            int a = (int)Math.Floor(BeatAt(source, from + (offset + span * t) % period));
            int b = (int)Math.Floor(BeatAt(host, at + duration * t));
            var x = source.Analysis!.Patterns!.NotesAt(a, voice);
            var y = host.Analysis.Patterns!.NotesAt(b, lead);
            if (x == 0 || y == 0) continue;
            total += Harmony(x, y, (int)Math.Round(pitch));
            heard++;
        }
        return heard < Math.Max(2, steps / 4) ? null : total / heard;
    }

    internal readonly record struct BassReturn(double From, double To)
    {
        internal void Exchange(Curve old, Curve next, double start, double end, double anchor, double nextEnd)
        {
            var exit = new Phrase(start, end, DjSide.Exit);
            var entry = new Phrase(anchor, nextEnd, DjSide.Entry);
            exit.Pulse(old, From, To, 1);
            entry.Switch(next, From, 1, 0);
            entry.Switch(next, To, 0, 1);
        }
    }

    private static BassReturn? FindReturn(Clip old, int bass, double start, double bar, Clip next,
        VoiceRoles incoming, double anchor, double entryBar, int bars)
    {
        if (bars < 8 || !Measured(old) || !Measured(next) ||
            old.Tracks[TrackIndex(bass)].Loop is not { Dj: true } loop ||
            old.Bass.Curve.Points.Any(p => p.At >= start) || next.Bass.Curve.Points.Any(p => p.At <= anchor + bars * entryBar))
            return null;
        double period = loop.To - loop.From;
        var donor = Signature(old, start, bass);
        if (donor.Notes == 0 || donor.Height > 58 || donor.Hits < 2) return null;
        BassReturn? best = null;
        double score = 0.5;
        int length = bars >= 12 ? 2 : 1;
        for (int i = (int)Math.Ceiling(bars * 0.625); i + length <= bars - 1; i++)
        {
            // Open the fader on the first beat of the actual loop. A three-
            // beat figure can be mid-cycle on the host's downbeat.
            double phase = i * bar / period;
            if (Math.Abs(phase - Math.Round(phase)) > 0.01) continue;
            double at = anchor + entryBar * i;
            var grid = next.Analysis!.Patterns!;
            int index = (int)Math.Floor(BeatAt(next, at) / 4 + 1e-6);
            if (grid.Part(index) == DjPart.Refrain ||
                length > 1 && grid.Part(index + 1) == DjPart.Refrain) continue;
            var bed = grid.Cell(index, incoming.Bass);
            double? fit = FigureFit(old, bass, start, period, bar * length, next,
                incoming.Melody, at, entryBar * length, i * bar);
            if (fit is null or < 0.05) continue;
            double value = fit.Value + (bed.Hits < 3 ? 0.3 : 0) + (i % 2 == 0 ? 0.04 : 0);
            if (value <= score) continue;
            score = value;
            best = new((double)i / bars, (double)(i + length) / bars);
        }
        return best;
    }
}
