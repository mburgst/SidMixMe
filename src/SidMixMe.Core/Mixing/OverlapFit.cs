using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal enum HandoverRisk { Clear, Timing, Bass, Melody, Clash, Uncertain }
internal readonly record struct HandoverSpan(double From, double To, HandoverRisk Risk);

/// <summary>Musical estimates sampled in playback time. Look up both sets of
/// source sections through the actual tempo curves and loop boundaries.</summary>
internal static class OverlapFit
{
    private static double Activity(Clip clip, int? number, double at)
    {
        if (clip.Mute || number is not int voice || voice <= 0) return 0;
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

    internal static IReadOnlyList<HandoverSpan> Inspect(Clip outgoing, Clip incoming)
    {
        static double End(Clip c)
        {
            var map = new TimeMap(c.Speed, c.Tempo);
            return c.Start + map.ToHeard(c.Out) - map.ToHeard(c.In);
        }
        double duration = Math.Min(End(outgoing), End(incoming)) - incoming.Start;
        var spans = new List<HandoverSpan>();
        if (duration > 0 && !outgoing.Mute && !incoming.Mute && outgoing.Solo == incoming.Solo)
            Cost(outgoing, incoming, duration, 0, false, out _, spans);
        return spans;
    }

    internal static double Cost(Clip a, Clip b, double seconds, double globalHarmony, bool explain, out string details,
        List<HandoverSpan>? spans = null)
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
        int steps = spans == null ? (int)Math.Clamp(Math.Ceiling(seconds * 2), 9, 48)
            : (int)Math.Clamp(Math.Ceiling(seconds * 8), 9, 512);
        for (int i = 0; i < steps; i++)
        {
            double elapsed = seconds * (i + 0.5) / steps;
            double p = ta.ToArranged(startA + elapsed), q = tb.ToArranged(startB + elapsed);
            double u = a.ToTune(p), v = b.ToTune(q);
            if (left.At(u) is not { } x || right.At(v) is not { } y) continue;
            found++;
            double ra = ta.TempoAt(p), rb = tb.TempoAt(q);
            int? Role(Clip clip, double source, VoiceRole role, int? fallback) => clip.RoleMap is { } map
                ? map.Regions[map.IndexAt(source)].Number(role) : fallback;
            double lead = Math.Min(x.LeadActivity * Activity(a, Role(a, u, VoiceRole.Melody, x.Roles?.Melody), p),
                y.LeadActivity * Activity(b, Role(b, v, VoiceRole.Melody, y.Roles?.Melody), q));
            double low = Math.Min(x.BassActivity * Activity(a, Role(a, u, VoiceRole.Bass, x.Roles?.Bass), p) * a.Bass.At(p),
                y.BassActivity * Activity(b, Role(b, v, VoiceRole.Bass, y.Roles?.Bass), q) * b.Bass.At(q));
            leads += lead;
            bass += low;
            energy += Math.Abs((x.Energy - y.Energy) ?? 0);
            double mismatch = 0;
            if (x.Stable && y.Stable)
            {
                stable++;
                mismatch = Math.Min(1, 10 * Math.Abs(Beats.Fold(x.Bpm!.Value * ra / (y.Bpm!.Value * rb)) - 1));
                rhythm += mismatch;
            }
            double shift = Math.Max(Drift(a, u, x), Drift(b, v, y));
            drift += shift;
            bool clash = false;
            if ((x.Key != null || y.Key != null) && Key(a, x, ra) is string first && Key(b, y, rb) is string second)
            {
                local++;
                if (MusicKey.Distance(first, second) is int d) harmony += 2 * d;
                else { clashes++; harmony += 26; clash = true; }
            }
            else harmony += globalHarmony;
            if (spans == null) continue;

            // Use the same thresholds as the aggregate explanation. Gaps in
            // the local analysis remain unpainted instead of implying a fit.
            bool sounding = a.Volume.At(p) * a.Gain > 0.06 && b.Volume.At(q) * b.Gain > 0.06;
            bool melody = lead * 44 >= 6, bassLine = low * 38 >= 5;
            var risk = sounding && (clash || mismatch > 0.6 || melody && bassLine) ? HandoverRisk.Clash :
                melody ? HandoverRisk.Melody : bassLine ? HandoverRisk.Bass :
                sounding && (mismatch > 0.2 || shift > 0.2) ? HandoverRisk.Timing :
                !x.Stable || !y.Stable ? HandoverRisk.Uncertain : HandoverRisk.Clear;
            double from = b.Start + seconds * i / steps, to = b.Start + seconds * (i + 1) / steps;
            if (spans.Count != 0 && spans[^1].Risk == risk && spans[^1].To == from)
                spans[^1] = spans[^1] with { To = to };
            else spans.Add(new(from, to, risk));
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
