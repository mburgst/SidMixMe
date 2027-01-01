using System.Numerics;
using System.Runtime.CompilerServices;

namespace SidMixMe.Sid;

internal enum DjPart { Main, Break, Motif, Refrain }

internal sealed partial record DjPatterns
{
    // Keep derived form out of the cache and of record equality. The measured
    // patterns are immutable after analysis and shared between candidate mixes.
    private static readonly ConditionalWeakTable<DjPatterns, DjPart[]> Forms = new();
    internal DjPart Part(int bar) => bar < 0 || bar >= Pulse.Length ? DjPart.Main :
        Forms.GetValue(this, static p => p.DetectForm())[bar];

    internal ushort NotesAt(int beat, int voice)
    {
        if (beat < 0) return 0;
        var cell = Cell(beat / 4, voice);
        return MeasuredBeats ? (ushort)((cell.BeatNotes >> (12 * (beat % 4))) & 4095) : cell.Notes;
    }

    private DjPart[] DetectForm()
    {
        var parts = new DjPart[Pulse.Length];
        if (parts.Length < 4) return parts;
        var activity = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            for (int v = 1; v <= Voices; v++)
            {
                var cell = Cell(i, v);
                activity[i] += Math.Min(8, cell.Hits) + (cell.Notes != 0 ? 3 : 0);
            }
        var sorted = activity.Order().ToArray();
        int full = sorted[sorted.Length * 3 / 4];
        if (full < 8) return parts;
        for (int i = 1; i + 2 < parts.Length; i++)
        {
            if (activity[i] + activity[i + 1] > full || Math.Max(activity[i], activity[i + 1]) > full * 0.65) continue;
            parts[i] = parts[i + 1] = DjPart.Break;
        }

        // A repeating kick alone is not a refrain. Compare pitched two-bar
        // figures, then look for four returning bars after a contrasting passage.
        var families = new Dictionary<(int Voice, int Start), List<int>>();
        for (int v = 1; v <= Voices; v++)
        {
            var first = new Dictionary<(ushort, ushort), int>();
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                var a = Cell(i, v);
                var b = Cell(i + 1, v);
                if (a.Height < 48 || b.Height < 48 || a.Notes == 0 || b.Notes == 0 ||
                    a.Hits + b.Hits < 3 || BitOperations.PopCount((uint)(a.Notes | b.Notes)) < 2) continue;
                var key = (a.Notes, b.Notes);
                if (first.TryAdd(key, i)) continue;
                int prior = first[key];
                if (i - prior < 2) continue;
                bool Similar(int x, int y)
                {
                    var p = Cell(x, v);
                    var q = Cell(y, v);
                    if ((p.Notes & q.Notes) == 0 || p.Similarity(q) < 0.6 || Math.Abs(p.Height - q.Height) > 5)
                        return false;
                    if (!MeasuredBeats) return true;
                    int shared = BitOperations.PopCount(p.BeatNotes & q.BeatNotes);
                    return shared >= 2 && shared >= 0.65 * BitOperations.PopCount(p.BeatNotes | q.BeatNotes);
                }
                if (!Similar(prior, i) || !Similar(prior + 1, i + 1)) continue;
                bool refrain = i - prior >= 8 && (i - prior) % 4 == 0 && i + 3 < parts.Length &&
                    Similar(prior + 2, i + 2) && Similar(prior + 3, i + 3) &&
                    !(Similar(prior, prior + 2) && Similar(prior + 1, prior + 3));
                if (refrain)
                {
                    // Reject an unchanging ostinato. Bound the look-back even
                    // in very long recordings with many equal signatures.
                    int different = 0;
                    for (int j = Math.Max(prior + 4, i - 16); j < i; j++)
                    {
                        different = Similar(prior + (j - prior) % 4, j) ? 0 : different + 1;
                        if (different >= 3) break;
                    }
                    refrain = different >= 3;
                }
                if (refrain)
                {
                    if (!families.TryGetValue((v, prior), out var returns))
                        families[(v, prior)] = returns = [prior];
                    if (i - returns[^1] >= 8) returns.Add(i);
                }
                for (int j = 0; j < 2; j++)
                {
                    if (parts[prior + j] == DjPart.Main) parts[prior + j] = DjPart.Motif;
                    if (parts[i + j] == DjPart.Main) parts[i + j] = DjPart.Motif;
                }
            }
        }
        // Sliding windows on three oscillators can otherwise cover nearly
        // the entire song. Reserve the label for the strongest recurring
        // phrase, using melodic variety to break ties between voices.
        int best = 0;
        List<int>? hook = null;
        foreach (var ((voice, start), bars) in families)
        {
            uint notes = 0;
            for (int k = 0; k < 4; k++) notes |= Cell(start + k, voice).Notes;
            int variety = BitOperations.PopCount(notes);
            int score = bars.Count * 12 + variety;
            if (variety >= 3 && score > best) (best, hook) = (score, bars);
        }
        if (hook != null)
            foreach (int start in hook)
                for (int k = 0; k < 4; k++)
                    if (parts[start + k] != DjPart.Break) parts[start + k] = DjPart.Refrain;
        return parts;
    }

    // Compare successive cycles on the original sixteenth grid. Count matching
    // gate and noise attacks separately, with pitch order as a second signal.
    internal int LoopBeats(int beat, int voice, int fallback, int available)
    {
        if (beat < 0 || voice < 1 || voice > Voices || available < 6) return fallback;
        double best = 0.58;
        int choice = fallback;
        foreach (int length in (ReadOnlySpan<int>)[4, 3, 6, 8])
        {
            if (length * 2 > available || beat + length * 2 > Pulse.Length * 4) continue;
            int both = 0, either = 0, same = 0, pitched = 0;
            int Mask(int t)
            {
                var cell = Cell(t / 4, voice);
                int shift = t % 4 * 4;
                return ((cell.Gates >> shift) & 15) | (((cell.Noise >> shift) & 15) << 4);
            }
            for (int j = beat; j < beat + length; j++)
            {
                int a = Mask(j), b = Mask(j + length);
                both += BitOperations.PopCount((uint)(a & b));
                either += BitOperations.PopCount((uint)(a | b));
                var x = NotesAt(j, voice);
                var y = NotesAt(j + length, voice);
                same += BitOperations.PopCount((uint)(x & y));
                pitched += BitOperations.PopCount((uint)(x | y));
            }
            if (both < 2) continue;
            double rhythm = (double)both / either;
            double score = pitched == 0 ? rhythm : 0.66 * rhythm + 0.34 * same / pitched;
            if (length == fallback) score += 0.05;
            if (length > 4) score -= 0.04;
            if (score > best) (choice, best) = (length, score);
        }
        return choice;
    }
}
