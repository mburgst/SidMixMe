namespace SidMixMe.Mixing;

// Times are in the arranged source. A reset covers the complete handover
// where one exists, or one third of an unblended tune.
internal static class TempoOverview
{
    internal static (double From, double To) Section(Clip clip, int section)
    {
        double third = (clip.Out - clip.In) / 3;
        double a = clip.FadeIn?.To ?? clip.In + third;
        double b = clip.FadeOut?.From ?? clip.Out - third;
        if (a <= clip.In || b >= clip.Out || a >= b)
            (a, b) = (clip.In + third, clip.Out - third);
        return section switch { 0 => (clip.In, a), 1 => (a, b), _ => (b, clip.Out) };
    }

    internal static double Position(Clip clip, int section)
    {
        var (a, b) = Section(clip, section);
        return section == 0 ? clip.In : section == 2 ? clip.Out : (a + b) / 2;
    }

    internal static bool Set(Mix mix, Clip clip, int section, double? bpm, BlendOptions options)
    {
        if (section is < 0 or > 2 || clip.ProtectTempo || clip.Sample != null ||
            !mix.Clips.Contains(clip) || Blend.Protected(mix).Contains(clip)) return false;
        double at = Position(clip, section);
        var original = Beats.Tempo(clip, at);
        if (bpm != null && (!(original > 0) || !double.IsFinite(bpm.Value) ||
            bpm / original is < 0.5 or > 2)) return false;

        // Leave the opposite handover intact. Manual ownership prevents
        // a future automatic rollback from overwriting this section.
        var (a, b) = Section(clip, section);
        var curve = clip.Tempo;
        if (bpm.HasValue)
        {
            double from = curve.At(a), to = curve.At(b);
            Blend.TakeTempoPoint(clip, at);
            void Point(double pos, double value)
            {
                curve.Points.RemoveAll(p => Math.Abs(p.At - pos) <= 1e-7);
                curve.Add(pos, value);
            }
            if (at != a) Point(a, from);
            if (at != b) Point(b, to);
            Point(at, bpm.Value / (original!.Value * clip.Speed));
        }
        else
        {
            // Join the restored section to the surrounding automation over
            // at most half a second on either side.
            double before = Math.Max(clip.In, a - 0.5), after = Math.Min(clip.Out, b + 0.5);
            double left = curve.At(before), right = curve.At(after);
            foreach (var mark in new[] { clip.FadeIn, clip.FadeOut })
                if (mark?.Tempo is { } glide && glide.From <= after && glide.To >= before)
                    Blend.TakeTempoPoint(clip, Math.Max(before, glide.From));
            curve.Points.RemoveAll(p => p.At >= before && p.At <= after);
            if (before < a) curve.Add(before, left);
            curve.Add(a, 1 / clip.Speed);
            curve.Add(b, 1 / clip.Speed);
            if (after > b) curve.Add(after, right);
        }
        // Realign adjacent volume handovers without drawing over manual points.
        if (clip.FadeIn is { } entry) clip.FadeIn = entry with { Tempo = null };
        if (clip.FadeOut is { } exit) clip.FadeOut = exit with { Tempo = null };
        Blend.Again(mix, clip, options with { KeepCurves = true });
        return true;
    }
}
