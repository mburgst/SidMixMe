using System.Numerics;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    internal sealed record Match(int Bars, double Leave, double Enter, double OutBpm, double InBpm)
    {
        internal double Merit { get; init; }
        internal double Growth { get; init; }
        internal double? Landmark { get; init; }
    }
    private readonly record struct Candidate(double At, double Score, ushort Notes, int Voice, double Period, double? Landmark, double Growth);

    // Stay on the original downbeats. The short section scan may have picked a
    // different subdivision, so verify the gates throughout each proposed overlap.
    internal static Match? FindPhrases(Clip old, Clip next, BlendOptions options, List<Match>? offers = null)
    {
        static bool Ready(Clip c) => c is { GridByHand: false, GridAnchors: null or { Length: 0 },
            Loop: null, SpeedByHand: false, RoleMap: not { Active: true } } &&
            c.Analysis is { Patterns: not null, Sections: not null, Bpm: > 0, Confidence: >= 0.6 } &&
            !c.Tracks.Any(t => t.Loop is not null);
        if (options.Bars < 4 || !Ready(old) || !Ready(next) ||
            old.TransitionCue(false, old.In, old.Out, (old.In + old.Out) / 2) != null ||
            next.TransitionCue(true, next.In, next.Out, (next.In + next.Out) / 2) != null) return null;
        double a = old.Analysis!.Bpm!.Value, b = next.Analysis!.Bpm!.Value;
        // For a near match, require two adjacent sections confirming the
        // alternative pulse in the tune itself before regrouping its beats.
        static bool Alternate(Clip c, double target)
        {
            int run = 0;
            foreach (var part in c.Analysis!.Sections!.Items)
            {
                if (!part.Stable || Math.Abs(part.Bpm!.Value / target - 1) > 0.005) run = 0;
                else if (++run >= 2) return true;
            }
            return false;
        }
        double grouping = Math.Abs(Math.Max(a, b) / Math.Min(a, b) * 0.75 - 1);
        bool measured = Measured(old) && Measured(next);
        bool regroup = grouping < 0.002 || grouping < 0.09 &&
            Alternate(a < b ? old : next, Math.Min(a, b) * 4 / 3);
        Match? best = null;
        double score = double.NegativeInfinity;
        if (regroup || measured && grouping < 0.09 && options.Bars >= 8)
        {
            Search(a < b ? a * 4 / 3 : a, a < b ? b : b * 4 / 3, regroup ? 0 : 0.32);
            // The same tempo ratio with longer bars can keep the slower
            // hook on its original downbeats. Check both measured passages.
            if (measured && options.Bars >= 8)
                Search(a < b ? a : a * 0.75, a < b ? b * 0.75 : b, regroup ? 0.12 : 0.44);
        }
        if (!regroup || measured) Search(a, b, regroup ? 0.30 : 0);
        return best;

        void Search(double a, double b, double penalty)
        {
            if (a is < Beats.MinBpm or > Beats.MaxBpm || b is < Beats.MinBpm or > Beats.MaxBpm) return;
            double ratio = Beats.Fold(a / b);
            var cap = old.TempoLimits(options.MaxTempoPercent);
            var other = next.TempoLimits(options.MaxTempoPercent);
            if (ratio * (1 - cap.Down) > 1 + other.Up || 1 - other.Down > ratio * (1 + cap.Up)) return;
            double gap = Math.Abs(Math.Log2(ratio));
            // Permit the wider double-time glide only with two well-supported
            // phrases and room for a gradual change. Respect per-tune protection.
            if (gap > 0.33 || gap > 0.24 && (options.Bars < 12 || a / b is >= 0.71 and <= 1.41)) return;
            for (int bars = options.Bars; bars >= (gap > 0.24 ? 12 : 4); bars -= 4)
            {
                options.Cancel.ThrowIfCancellationRequested();
                double span = bars * 240 / a;
                var leaving = Candidates(old, false, span).OrderByDescending(x => x.Score).Take(8).ToArray();
                if (leaving.Length == 0) continue;
                var entries = Candidates(next, true, span * ratio).ToArray();
                var entering = entries.OrderByDescending(x => x.Score).Take(8).Concat(entries.Take(2))
                    .Concat(entries.Where(c => c.Growth > 0).OrderByDescending(c => c.Growth).Take(2)).Distinct();
                foreach (var right in entering)
                foreach (var left in leaving)
                {
                    double? figure = FigureFit(old, left.Voice, left.At, left.Period, span / 2,
                        next, right.Voice, right.At, span * ratio / 2);
                    double fit = figure is double local ? 1.65 * local :
                        Math.Abs(old.Semitones - next.Semitones) < 0.1 && (left.Notes & right.Notes) != 0 ? 0.45 : 0;
                    double length = measured ? 0.055 : 0.13;
                    double value = left.Score + right.Score + fit + length * bars - 0.15 * Math.Max(0, span - 31) - penalty;
                    if (measured && options.Bars >= 12 && bars == 4) value -= 1.15;
                    if (offers == null && value <= score) continue;
                    var match = new Match(bars, left.At, right.At, a, b) { Merit = value, Landmark = right.Landmark, Growth = right.Growth };
                    offers?.Add(match);
                    if (value <= score) continue;
                    best = match;
                    score = value;
                }
            }
        }
    }

    // Locate the arrival of a recognisable two-bar phrase on the original
    // grid. A repeated backing gets no onset bonus just for playing loudly.
    internal static (int Bar, double Strength) Landmark(DjPatterns grid, int voice, int start, int count)
    {
        int bar = -1;
        double best = 0;
        for (int j = start; j < start + count - 1; j++)
        {
            var now = grid.Cell(j, voice);
            var next = grid.Cell(j + 1, voice);
            if (now.Notes == 0 || next.Notes == 0 || now.Hits < 2) continue;
            var prior = grid.Cell(j - 1, voice);
            int motion = BitOperations.PopCount((uint)(now.Notes | next.Notes));
            double contrast = prior.Notes == 0 ? 1 : 1 - now.Similarity(prior);
            double density = Math.Min(1, (now.Hits + next.Hits) / 14.0);
            double signature = grid.Part(j) switch { DjPart.Refrain => 0.26, DjPart.Motif => 0.20, _ => 0 };
            double strength = 0.34 * density + 0.27 * Math.Min(motion / 4.0, 1)
                + 0.26 * contrast + 0.13 * now.Similarity(next) + signature;
            if (strength > best) (bar, best) = (j, strength);
        }
        return (bar, best);
    }

    // Compare the opening, middle and ending in native bars. Extra bars
    // are valuable when a figure develops or resolves, not for extending
    // one constant pedal. Evaluate this once per cue, before pairing decks.
    internal static double Development(DjPatterns grid, int voice, int start, int count)
    {
        if (count < 4) return 0;
        int changes = 0, active = 0;
        bool ending = false;
        for (int j = 0; j < count; j++)
        {
            var cell = grid.Cell(start + j, voice);
            if (cell.Notes != 0) active++;
            if (j < 2) continue;
            var prior = grid.Cell(start + j - 2, voice);
            if (cell.Notes == prior.Notes && cell.BeatNotes == prior.BeatNotes &&
                cell.Similarity(prior) >= 0.75) continue;
            changes++;
            if (j >= count - 4 && cell.Notes != 0) ending = true;
        }
        if (active == 0) return 0;
        double motion = Math.Min(1, changes / 4.0);
        double value = motion * Math.Min(1, count / 10.0);
        if (count >= 8 && ending && active >= count / 2) value += 0.38;
        if (count >= 12 && !ending) value -= 0.36;
        if (count >= 8 && grid.Part(start + count - 1) != grid.Part(start + count - 2))
            value += 0.16;
        return value;
    }

    // A pickup can be quieter than the isolated hook. Evaluate how it
    // leads to that hook and whether the next two bars carry it forward.
    internal static double BuildUp(DjPatterns grid, int voice, int start, int count)
    {
        if (count < 6 || start < 0 || start + count > grid.Pulse.Length) return 0;
        double Activity(int j)
        {
            var c = grid.Cell(j, voice);
            return c.Notes == 0 ? 0 : Math.Min(1, (c.Hits + BitOperations.PopCount(c.Notes)) / 9.0);
        }
        double pickup = (Activity(start) + Activity(start + 1)) / 2;
        double high = 0;
        for (int j = start + 2; j < start + count - 1; j++)
            high = Math.Max(high, (Activity(j) + Activity(j + 1)) / 2);
        double value = pickup > 0 ? 0.48 * Math.Max(0, high - pickup) : 0;
        if (start + count + 1 < grid.Pulse.Length)
        {
            double after = (Activity(start + count) + Activity(start + count + 1)) / 2;
            if (high > 0.5 && after > 0.3) value += 0.16;
            if (after == 0 && high > 0.6) value -= 0.20;
        }
        if (start >= 2 && pickup > 0.75 && Activity(start - 1) > 0 &&
            Activity(start - 2) < 0.5 && grid.Part(start) == grid.Part(start - 1)) value -= 0.26;
        return value;
    }

    // Look ahead independently of the proposed overlap. Compare all
    // oscillators in pairs of native bars. A pickup must have a pulse,
    // a developing middle and a sustained destination, even after the fade.
    internal static double Growth(DjPatterns grid, int start, int available, Clip? source = null)
    {
        int count = Math.Min(16, Math.Min(grid.Pulse.Length - start, available)) / 2;
        if (start < 0 || count < 4) return 0;
        Span<double> density = stackalloc double[8];
        density.Clear();
        int changes = 0;
        for (int j = 0; j < count; j++)
        for (int v = 1; v <= grid.Voices; v++)
        {
            if (source != null && (TrackIndex(v) >= source.Tracks.Count ||
                source.Tracks[TrackIndex(v)] is not { Mute: false, Gain: > 0 })) continue;
            for (int k = 0; k < 2; k++)
            {
                int bar = start + j * 2 + k;
                var cell = grid.Cell(bar, v);
                if (cell.Hits == 0 && cell.Notes == 0) continue;
                density[j] += (0.32 + Math.Min(8, (int)cell.Hits) * 0.045 +
                    Math.Min(4, BitOperations.PopCount(cell.Notes)) * 0.08) / 2;
                if (j > 0 && cell.Similarity(grid.Cell(bar - 2, v)) < 0.72) changes++;
            }
        }
        if (density[0] < 0.2 || changes < 2) return 0;
        double high = 0;
        for (int j = 1; j < count - 1; j++)
            high = Math.Max(high, Math.Min(density[j], density[j + 1]));
        if (high <= density[0] || density[count - 1] < high * 0.65) return 0;
        return Math.Min(1, (high - density[0]) / high * 1.8) * Math.Min(1, changes / 6.0);
    }

    private static IEnumerable<Candidate> Candidates(Clip clip, bool incoming, double span)
    {
        var grid = clip.Analysis!.Patterns!;
        double period = 240 / clip.Analysis.Bpm!.Value;
        double origin = clip.Analysis.FirstBeat;
        double low = incoming ? clip.In : Math.Max(clip.LastHighlight,
            Math.Max((clip.In + clip.Out) / 2, clip.FadeIn?.Tempo?.To ?? clip.FadeIn?.To ?? clip.In));
        double high = incoming ? Math.Min(clip.FirstHighlight, clip.FadeOut?.Tempo?.From ?? clip.FadeOut?.From ?? clip.Out) : clip.Out;
        double margin = (clip.Out - clip.In) * (grid.MeasuredBeats
            ? incoming ? 0.27 : 0.32
            : incoming ? 0.20 : 0.15);
        int count = (int)Math.Ceiling(span / period - 1e-6);
        double earliest = incoming ? low : Math.Max(low, high - span - margin);
        int first = Math.Max(0, (int)Math.Ceiling((earliest - origin) / period - 1e-6));
        for (int index = first; index + count <= grid.Pulse.Length; index++)
        {
            double at = origin + index * period;
            double trim = incoming ? at - low : high - at - span;
            if (at + span > high + 1e-6 || incoming && (trim > margin || at + 2 * span > clip.Out)) break;
            if (trim < -1e-6 || trim > margin || at < low || count < 2) continue;
            int total = 0, weak = 0;
            for (int j = index; j < index + count; j++)
            {
                total += grid.Pulse[j];
                if (grid.Pulse[j] < 45) weak++;
            }
            if (weak * 5 > count || total < count * 56 || grid.Pulse[index] < 45) continue;
            var roles = Roles(clip, at + period / 2);
            if (roles is null) continue;
            roles = SeparateBass(clip, roles, at);
            var bass = grid.Cell(index, roles.Bass);
            var drums = grid.Cell(index, roles.Drums);
            var lead = grid.Cell(index, roles.Melody);
            var part = clip.Analysis.Sections?.At(at + period / 2);
            double? landmark = null;
            double growth = 0;
            double score = total / (100.0 * count) - trim / Math.Max(1, margin) * 0.55;
            if (index % 4 == 0) score += 0.35;
            if (part?.Kind is SectionKind.Intro or SectionKind.Outro or SectionKind.Break) score -= 0.75;
            if (incoming)
            {
                if (grid.Part(index) == DjPart.Motif) score += 0.35;
                if (grid.Part(index + count) == DjPart.Refrain) score += 0.6;
                if (grid.MeasuredBeats)
                {
                    // Work backwards from the figure. Prefer a pickup that puts
                    // its first attack just ahead of a possible bass exchange.
                    growth = Growth(grid, index, (int)Math.Floor((high - at) / period), clip);
                    score += 1.05 * growth;
                    score += Development(grid, roles.Melody, index, count) + BuildUp(grid, roles.Melody, index, count);
                    var (bar, strength) = Landmark(grid, roles.Melody, index, count);
                    if (bar >= 0 && strength >= 0.60)
                    {
                        landmark = (bar - index) * period / span;
                        score += strength * (1.25 - 2.4 * Math.Abs(landmark.Value - 0.34));
                    }
                }
                if (lead.Hits == 0 && lead.Notes == 0 && landmark == null) continue;
                // Give the new lead room, but ensure there is a rhythm at handover.
                int handover = index + count / 2;
                if (grid.MeasuredBeats && count >= 6)
                {
                    // A rest at the midpoint need not disqualify an otherwise
                    // strong entry. The final choice uses both decks' phases.
                    double Strength(int bar)
                    {
                        var cell = grid.Cell(bar, roles.Bass);
                        return Math.Min(cell.Hits, 6) + ((cell.Gates | cell.Noise) & 1)
                            + (cell.Notes != 0 ? 1 : 0) - (grid.Part(bar) == DjPart.Break ? 4 : 0);
                    }
                    for (int j = (int)Math.Ceiling(count * 0.33); j <= count * 0.75; j++)
                        if (Strength(index + j) > Strength(handover)) handover = index + j;
                }
                if (grid.Part(handover) == DjPart.Break) score -= 1.5;
                var takeover = grid.Cell(handover, roles.Bass);
                score += Math.Min(1, lead.Hits / 4.0) + Math.Min(1, takeover.Hits / 4.0);
                if (bass.Hits < 2 && takeover.Hits >= 4) score += 0.35;
                if (takeover.Hits == 0 && takeover.Notes == 0) continue;
                // A strong handover can still land directly in a breakdown.
                // Prefer a different entry if only one voice keeps playing.
                if (index + count + 1 < grid.Pulse.Length && at + span + 2 * period <= high)
                {
                    int moving = 0;
                    for (int v = 1; v <= grid.Voices; v++)
                        if (grid.Cell(index + count, v).Hits + grid.Cell(index + count + 1, v).Hits >= 2)
                            moving++;
                    if (moving < 2) score -= 2;
                }
            }
            else
            {
                if (drums.Hits < 2 && bass.Hits < 2) continue;
                if (grid.Part(index) == DjPart.Break) continue;
                if (grid.Part(index) == DjPart.Refrain && grid.Part(index - 1) == DjPart.Refrain) score -= 1;
                score += Math.Min(1, drums.Hits / 6.0) + Math.Min(1, bass.Hits / 4.0);
                score += drums.Similarity(grid.Cell(index + 1, roles.Drums));
                score += 0.5 * bass.Similarity(grid.Cell(index + 1, roles.Bass));
                if (BitOperations.PopCount(bass.Notes) == 1) score += 0.4;
            }
            double cycle = incoming ? 0 : Period(clip, roles.Bass, at, at + span, period);
            yield return new(at, score, incoming ? lead.Notes : bass.Notes,
                incoming ? roles.Melody : roles.Bass, cycle, landmark, growth);
        }
    }

    // A rapid noise part may have a low pitch register between attacks.
    // A separate low, articulated part should still carry the bass fader.
    private static VoiceRoles SeparateBass(Clip clip, VoiceRoles roles, double at)
    {
        if (roles.Bass != roles.Drums || clip.RoleMap is { Edited: true } || clip.GridByHand ||
            clip.GridAnchors is { Length: > 0 } || clip.Analysis is not { Patterns: { } grid, Bpm: > 0 } a) return roles;
        double position = (at - a.FirstBeat) * a.Bpm.Value / 240;
        int index = (int)Math.Round(position);
        if (Math.Abs(position - index) > 0.02 || BitOperations.PopCount(grid.Cell(index, roles.Drums).Noise) < 12)
            return roles;
        int lowest = 48;
        for (int v = 1; v <= grid.Voices; v++)
        {
            if (v == roles.Drums || v == roles.Melody || TrackIndex(v) >= clip.Tracks.Count ||
                clip.Tracks[TrackIndex(v)] is not { Mute: false, Gain: > 0, Loop: null }) continue;
            var part = grid.Cell(index, v);
            if (part.Height == 0 || part.Height >= lowest || part.Notes == 0 || part.Hits < 3) continue;
            lowest = part.Height;
            roles = roles with { Bass = v };
        }
        return roles;
    }

    // Keep an independent bass under drums, or let a recurring upper figure
    // answer the new lead when bass and drums share a channel.
    private static int CounterVoice(Clip clip, VoiceRoles roles, int rhythm, double start, double bar)
    {
        if (clip.GridByHand || clip.GridAnchors is { Length: > 0 } || clip.RoleMap is { Active: true } ||
            clip.Analysis is not { Patterns: { } grid, Bpm: > 0 } a) return 0;
        double period = 240 / a.Bpm.Value;
        double first = (start - a.FirstBeat) / period;
        int index = (int)Math.Round(first);
        if (Math.Abs(first - index) > 0.02 || Math.Abs(bar / period - 1) > 0.01 && Math.Abs(bar / period - 0.75) > 0.01)
            return 0;
        int best = 0;
        double score = 0;
        for (int i = 0; i < clip.Tracks.Count; i++)
        {
            int v = Voice(i);
            if (v == 0 || v == rhythm || rhythm != roles.Bass && v != roles.Bass ||
                clip.Tracks[i] is not { Mute: false, Gain: > 0, Loop: null }) continue;
            var cell = grid.Cell(index, v);
            double repeat = cell.Similarity(grid.Cell(index + 1, v));
            if (cell.Hits < 2 || repeat < 0.45 ||
                v != roles.Bass && cell.Height is > 0 and < 48) continue;
            double value = repeat + Math.Min(1, cell.Hits / 8.0) + (v != roles.Melody ? 0.25 : 0);
            if (value > score) (score, best) = (value, v);
        }
        return best;
    }
}
