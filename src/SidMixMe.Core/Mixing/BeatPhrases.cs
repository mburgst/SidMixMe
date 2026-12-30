namespace SidMixMe.Mixing;

internal readonly record struct BeatPhrase(double At, int Bars, double Confidence)
{
    // At most one extra bar may be sacrificed. A cue or a hand-dragged
    // position bypasses this preference in the transition planner.
    internal static double Prefer(double at, Sid.TuneSection section, int bars, bool incoming, double low, double high)
    {
        if (!section.Stable || section.Bpm is not double bpm || bars < 4 || section.Kind == Sid.SectionKind.Break)
            return at;
        double period = 240 / bpm;
        for (int group = 16; group >= 4; group /= 2)
        {
            double ratio = (at - section.FirstBeat) / (group * period);
            double count = incoming ? Math.Ceiling(ratio - 1e-6) : Math.Floor(ratio + 1e-6);
            double start = section.FirstBeat + count * group * period;
            if (start >= low && start + bars * period <= high + 1e-6 && Math.Abs(start - at) <= period + 1e-6)
                return start;
        }
        return at;
    }

    internal static IEnumerable<BeatPhrase> In(Clip clip)
    {
        foreach (var (at, number) in Beats.Lines(clip, 0, clip.Length))
        {
            if (number < 0 || number % 16 != 0 || at < 0 || at >= clip.Length) continue;
            var grid = Beats.Grid(clip, at);
            if (grid.Bpm is not double bpm) continue;
            var section = clip.Analysis?.Sections?.At(at);
            bool manual = clip.GridByHand || clip.GridAnchors?.Any(a => a.At <= at) == true;
            double quality = manual ? 1 : section?.Confidence ?? clip.Analysis?.Confidence ?? 0;
            if (!manual && section?.Drift(bpm, grid.Origin) is double drift)
                quality *= Math.Max(0, 1 - Math.Abs(drift * bpm / 30));
            // Report the longest complete grouping beginning at this boundary.
            for (int bars = 16; bars >= 4; bars /= 2)
                if ((number / 4) % bars == 0 && at + bars * 240 / bpm <= Math.Min(clip.Length, grid.Until) + 1e-6)
                {
                    yield return new(at, bars, quality);
                    break;
                }
        }
    }
}
