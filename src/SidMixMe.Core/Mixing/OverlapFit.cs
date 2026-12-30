using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Musical estimates sampled in playback time. Look up both sets of
/// source sections through the actual tempo curves and loop boundaries.</summary>
internal static class OverlapFit
{
    private static double Activity(Clip clip, int? number, double at)
    {
        if (clip.Mute || number is not int voice) return 0;
        int index = voice - 1 + (voice - 1) / 3;
        double gain = clip.Gain * clip.Volume.At(at) * VoiceFade.Gain(clip, index, at);
        if (index < clip.Tracks.Count)
        {
            var track = clip.Tracks[index];
            if (track.Mute || !track.Solo && clip.Tracks.Exists(t => t.Solo)) return 0;
            gain *= track.Gain * track.Volume.At(at);
        }
        return Math.Clamp(gain, 0, 1);
    }

    private static double Drift(Clip c, double source, TuneSection section)
    {
        var (origin, bpm, _) = Beats.Grid(c, source);
        if (section.Drift(bpm, origin) is not double shift || bpm is null) return 0;
        return Math.Min(1, Math.Abs(shift) * bpm.Value / 15 + Math.Abs(Beats.Fold(section.Bpm!.Value / bpm.Value) - 1) * 10);
    }

    private static string? Key(Clip c, TuneSection section, double rate) =>
        MusicKey.Shift(section.Key ?? c.Key, c.Semitones + (c.KeepPitch ? 0 : 12 * Math.Log2(rate)));

    internal static double Cost(Clip a, Clip b, double seconds, double globalHarmony, bool explain, out string details)
    {
        details = "";
        if (seconds < 0.05) return globalHarmony;
        if (a.Analysis?.Sections is not { } left || b.Analysis?.Sections is not { } right)
        {
            if (explain) details = " Tune estimates only. No local analysis.";
            return globalHarmony;
        }
        var ta = new TimeMap(a.Speed, a.Tempo);
        var tb = new TimeMap(b.Speed, b.Tempo);
        double startA = ta.ToHeard(a.In) + b.Start - a.Start, startB = tb.ToHeard(b.In);
        double leads = 0, bass = 0, rhythm = 0, energy = 0, drift = 0, harmony = 0;
        int found = 0, stable = 0, local = 0, clashes = 0;
        // Keep long overlaps bounded, and still sample the narrow handover
        // in a two-bar voice swap. Never infer pitch from a noisy section.
        int steps = (int)Math.Clamp(Math.Ceiling(seconds * 2), 9, 48);
        for (int i = 0; i < steps; i++)
        {
            double elapsed = seconds * (i + 0.5) / steps;
            double p = ta.ToArranged(startA + elapsed), q = tb.ToArranged(startB + elapsed);
            double u = a.ToTune(p), v = b.ToTune(q);
            if (left.At(u) is not { } x || right.At(v) is not { } y) continue;
            found++;
            double ra = ta.TempoAt(p), rb = tb.TempoAt(q);
            leads += Math.Min(x.LeadActivity * Activity(a, x.Roles?.Melody, p),
                y.LeadActivity * Activity(b, y.Roles?.Melody, q));
            bass += Math.Min(x.BassActivity * Activity(a, x.Roles?.Bass, p) * a.Bass.At(p),
                y.BassActivity * Activity(b, y.Roles?.Bass, q) * b.Bass.At(q));
            energy += Math.Abs((x.Energy - y.Energy) ?? 0);
            if (x.Stable && y.Stable)
            {
                stable++;
                rhythm += Math.Min(1, 10 * Math.Abs(Beats.Fold(x.Bpm!.Value * ra / (y.Bpm!.Value * rb)) - 1));
            }
            drift += Math.Max(Drift(a, u, x), Drift(b, v, y));
            if (x.Key == null && y.Key == null) { harmony += globalHarmony; continue; }
            var first = Key(a, x, ra);
            var second = Key(b, y, rb);
            if (first == null || second == null) { harmony += globalHarmony; continue; }
            local++;
            if (MusicKey.Distance(first, second) is int d) harmony += 2 * d;
            else { clashes++; harmony += 26; }
        }
        if (found == 0) return globalHarmony;
        double leadCost = Math.Min(19, leads / found * 44);
        double bassCost = Math.Min(15, bass / found * 38);
        if (explain)
        {
            var notes = new List<string>();
            if (leadCost >= 6) notes.Add("competing leads");
            else if (b.FadeIn?.Voice?.Mode == VoiceTransition.MelodySwap) notes.Add("leads separated");
            if (bassCost >= 5) notes.Add("overlapping bass lines");
            else if (b.FadeIn?.KeepBass == false) notes.Add("bass swap");
            notes.Add(stable * 2 < found ? "uncertain rhythm" : rhythm / stable > 0.2 ? "rhythm mismatch" : "steady rhythm");
            if (drift / found > 0.2) notes.Add("grid drift");
            if (local > 0) notes.Add(clashes > 0 ? "local key clash" : "local keys fit");
            notes.Add($"energy gap {energy / found:P0}");
            details = " Overlap estimate · " + string.Join(", ", notes) + ".";
        }
        return leadCost + bassCost + (harmony + 12 * rhythm + 10 * drift + 15 * energy + 4 * (found - stable)) / found;
    }
}
