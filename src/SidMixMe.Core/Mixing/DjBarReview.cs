namespace SidMixMe.Mixing;

internal sealed record DjBar(int Number, int Score, int Beat, int Outgoing, int Incoming,
    double Masking, double Rhythm, double Activity, double Change, string Reason)
{
    internal bool Conflict { get; init; }
    internal string Label => $"Bar {Number}   ·   {Score}/100   ·   {Reason}   ·   Activity {Activity:P0}";
}

internal static partial class DjMix
{
    // One beat at a time on the shared grid. Check the first and last bar
    // against their neighbours outside the handover when they are present.
    // These are estimates based on musical data, independent of the stereo test.
    internal static DjBar[] RateBars(Clip left, Clip right, int bars, int guide, double swap, int breakBeats)
    {
        if (bars is < 1 or > 32 || left.FadeOut is not { } exit || right.FadeIn is not { } entry ||
            left.Analysis?.Patterns == null || right.Analysis?.Patterns == null) return [];
        int beats = bars * 4;
        double step = 1.0 / beats;
        if (Roles(left, exit.From + 2 * step * (exit.To - exit.From)) is not { } old ||
            Roles(right, entry.From + 2 * step * (entry.To - entry.From)) is not { } next) return [];
        var a = new Deck(left, SeparateBass(left, old, exit.From), exit.From, exit.To - exit.From);
        var b = new Deck(right, SeparateBass(right, next, entry.From), entry.From, entry.To - entry.From);
        if (guide <= 0 || guide > b.Grid.Voices || TrackIndex(guide) >= right.Tracks.Count) guide = b.Roles.Melody;

        static double Level(Deck d, int v, double t)
        {
            var c = d.Clip;
            var track = c.Tracks[TrackIndex(v)];
            return track.Mute ? 0 : d.Gain(v, t) * track.Gain * c.Gain * c.LevelFactor * c.Volume.At(d.At(t));
        }
        double Activity(Deck d, double t)
        {
            double total = 0;
            for (int v = 1; v <= d.Grid.Voices && TrackIndex(v) < d.Clip.Tracks.Count; v++)
            {
                bool pulse = d.Mask(v, t - step / 2, step) != 0;
                if (pulse || d.Notes(v, t) != 0) total += Math.Min(1, Level(d, v, t)) * (pulse ? 1 : 0.6);
            }
            return total;
        }
        double[] activity = new double[bars + 2];
        for (int i = -4; i < beats + 4; i++)
        {
            double t = (i + 0.5) * step;
            double x = i < beats && a.At(t) >= left.In ? Activity(a, t) : 0;
            double y = i >= 0 && b.At(t) < right.Out ? Activity(b, t) : 0;
            activity[(i + 4) / 4] += Math.Min(1, (x + y) / 3) / 4;
        }
        if (a.At(-4 * step) < left.In) activity[0] = activity[1];
        if (b.At(1 + 4 * step) > right.Out) activity[^1] = activity[^2];

        var result = new DjBar[bars];
        for (int bar = 0; bar < bars; bar++)
        {
            double worst = 0, rhythm = 0;
            int conflict = 0, beat = 0, missing = 0;
            bool dissonance = false, intentional = false;
            for (int j = 0; j < 4; j++)
            {
                double at = (bar * 4 + j) * step;
                double t = at + step / 2;
                if (t >= swap - breakBeats * step && t < swap) { intentional = true; continue; }
                int x = a.Mask(a.Roles.Drums, at, step), y = b.Mask(b.Roles.Drums, at, step);
                double l = x == 0 ? 0 : Level(a, a.Roles.Drums, t);
                double r = y == 0 ? 0 : Level(b, b.Roles.Drums, t);
                if (l + r < 0.12) missing++;
                else if ((x & y) == 0) rhythm += Math.Min(l, r) / 4;

                if (b.Notes(guide, t) == 0 || Level(b, guide, t) < 0.15) continue;
                for (int v = 1; v <= a.Grid.Voices && TrackIndex(v) < left.Tracks.Count; v++)
                {
                    if (v == a.Roles.Bass || a.Notes(v, t) == 0) continue;
                    double distance = Math.Abs(a.Cell(v, t).Height + left.Semitones - b.Cell(guide, t).Height - right.Semitones);
                    double near = Math.Max(0, 1 - distance / 16);
                    double harmony = Compatibility(a, v, b, guide, t);
                    double attack = (a.Attacks(v, t) & b.Attacks(guide, t)) != 0 ? 0.25 : 0;
                    double risk = Level(a, v, t) / Math.Max(0.35, Level(b, guide, t)) *
                        (near * (0.5 + attack) + Math.Max(0, 0.35 - harmony));
                    if (risk > worst) (worst, conflict, beat, dissonance) = (risk, v, j + 1, harmony < -0.15);
                }
            }
            double change = activity[bar + 1] - activity[bar];
            double cliff = Math.Abs(change);
            if (bar == bars - 1) cliff = Math.Max(cliff, Math.Abs(activity[^1] - activity[bar + 1]));
            double cost = 32 * Math.Min(worst, 1.5) + 32 * Math.Min(rhythm, 1) + 5 * missing +
                (intentional ? 0 : 30 * Math.Max(0, cliff - 0.20));
            string reason = worst >= 0.24
                ? $"Beat {beat} · Out V{conflict} {(dissonance ? "clashes with" : "may mask")} In V{guide}"
                : rhythm > 0.14 ? "Drums off phase"
                : missing > 0 ? "Weak pulse"
                : intentional ? "Planned break"
                : cliff > 0.28 ? "Abrupt activity change" : "Clear handover";
            result[bar] = new(bar + 1, (int)Math.Clamp(Math.Round(100 - cost), 0, 100), beat,
                worst >= 0.24 ? conflict : 0, guide, worst, rhythm, activity[bar + 1], change, reason)
            {
                Conflict = worst >= 0.24 || rhythm > 0.14 || missing > 0 || !intentional && cliff > 0.28
            };
        }
        return result;
    }
}

internal sealed partial class DjAlternative
{
    internal DjBar[] Bars() => DjMix.RateBars(Left, Right, Beats / 4, Choice.Guide, Choice.BassAt ?? 0.5, Choice.BreakBeats);

    internal bool CanSoften(DjBar bar)
    {
        if (bar.Outgoing <= 0) return false;
        int track = bar.Outgoing - 1 + (bar.Outgoing - 1) / 3;
        return track != _outBass && !Held(false, track);
    }

    // Keep existing fader nodes, including short replies within this bar.
    // Evaluate the draft copies first. Reject a gain change if it hurts a
    // neighbouring bar, loses the pulse or cannot improve the chosen bar.
    internal Action? Soften(int index)
    {
        var before = Bars();
        if ((uint)index >= before.Length || !CanSoften(before[index])) return null;
        int voice = before[index].Outgoing;
        int track = voice - 1 + (voice - 1) / 3;
        var target = Left.Tracks[track];
        var original = target.Volume;
        double length = (Exit.To - Exit.From) / before.Length;
        double from = Exit.From + length * index, to = from + length;
        double ramp = Math.Min(0.035, length / 8);
        var trial = Left.Copy();
        Curve? best = null;
        int score = before[index].Score;
        foreach (double factor in new[] { 0.8, 0.6, 0.4 })
        {
            var curve = original.Copy();
            foreach (double at in new[] { from, from + ramp, to - ramp, to })
            {
                if (curve.Points.All(p => p.At != at))
                    curve.Points.Insert(curve.UpperBound(at), new CurvePoint(at, original.At(at)) { Dj = DjSide.Exit });
            }
            for (int i = 0; i < curve.Points.Count; i++)
            {
                var point = curve.Points[i];
                if (point.Dj != DjSide.Exit || point.At <= from || point.At >= to) continue;
                double strength = Math.Min(1, Math.Min(point.At - from, to - point.At) / ramp);
                curve.Points[i] = point with { Value = point.Value * (1 - (1 - factor) * strength) };
            }
            trial.Tracks[track].Volume = curve;
            var after = DjMix.RateBars(trial, Right, Beats / 4, Choice.Guide, Choice.BassAt ?? 0.5, Choice.BreakBeats);
            if (after[index].Score <= score || after[index].Masking >= before[index].Masking ||
                after.Where((p, i) => p.Score < before[i].Score).Any()) continue;
            best = curve;
            score = after[index].Score;
        }
        if (best == null) return null;
        target.Volume = best;
        return () => target.Volume = original;
    }
}
