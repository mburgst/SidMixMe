using SidMixMe.Audio;
using SidMixMe.Interop;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Makes a finished mix of a setlist, and finds a good order for one.</summary>
public static class AutoMix
{
    private const int BeatsPerBar = 4;

    /// <param name="setlist">With tempo and key, as far as they could be found.</param>
    /// <param name="ends">Where the music of each tune ends, see <see cref="MusicEnd"/>.</param>
    /// <param name="most">Seconds that a tune is played at most; null plays it whole.</param>
    /// <returns>The mix's tunes, and how many of the transitions could be blended.</returns>
    public static (List<Clip> Clips, int Blended) Build(IReadOnlyList<Clip> setlist, IReadOnlyList<double> ends, double? most, BlendOptions options)
    {
        var mix = new Mix();
        double at = 0;
        for (int i = 0; i < setlist.Count; i++)
        {
            Clip clip = setlist[i].Copy();
            clip.Id = Guid.NewGuid().ToString("N");
            double end = Math.Clamp(ends[i], Math.Min(10, clip.Length), clip.Length);
            double limit = clip.MaxSeconds switch { null => most is > 0 ? most.Value : end, 0 => end, int own => own };
            double wanted = Math.Min(end, clip.In + limit);
            (clip.Pinned, clip.MaxSeconds) = (false, null);
            clip.Out = wanted;
            // Align an outgoing transition or a deliberate cut to a phrase. Leave
            // the natural ending of the final tune intact, including a short coda.
            if (i < setlist.Count - 1 || wanted < end)
            {
                clip.Out = PhraseEnd(clip, wanted, 8);
                if (clip.Out < wanted - 0.1 * (wanted - clip.In))
                    clip.Out = PhraseEnd(clip, wanted, 4);
            }
            (clip.Start, clip.Lane) = (at, i % 2);
            at = MixPlan.EndOf(clip);
            mix.Clips.Add(clip);
        }
        int blended = Blend.All(mix, options);
        // A last tune that is cut short goes out softly.
        if (mix.Clips.LastOrDefault() is { } last && last.Out < Math.Min(ends[^1], last.Length) - 1)
        {
            double fade = Math.Min(8, (last.Out - last.In) / 4);
            last.Volume.Add(last.Out - fade, last.Volume.At(last.Out));
            last.Volume.Add(last.Out, 0);
        }
        return (mix.Clips, blended);
    }

    private static double PhraseEnd(Clip clip, double end, int bars)
    {
        if (clip.Bpm is not double bpm)
            return end;
        double phrase = bars * BeatsPerBar * 60 / bpm, cut = clip.FirstBeat + Math.Floor((end - clip.FirstBeat) / phrase + 0.02) * phrase;
        return cut >= clip.In + 2 * phrase ? Math.Min(cut, end) : end;
    }

    /// <summary>Where a tune falls silent for good: nothing on its chips changes any more.</summary>
    public static double MusicEnd(SidRecording recording)
    {
        var now = new int[Math.Max(1, recording.Chips.Count) * 32];
        Array.Fill(now, -1);
        long last = recording.StartCycle;
        foreach (SidWrite write in recording.Writes)
        {
            int place = write.Chip * 32 + (write.Register & 31);
            if (now[place] == write.Value)
                continue;
            now[place] = write.Value;
            last = write.Cycle;
        }
        // The last note may still sound for a moment.
        return Math.Min(recording.Seconds, (last - recording.StartCycle) / recording.CpuHz + 2);
    }

    /// <summary>Keep the first tune and pinned slots. Minimise changes of tempo and key between the rest.</summary>
    public static List<Clip> InBestOrder(IReadOnlyList<Clip> tunes)
    {
        if (tunes.Count < 3 || tunes.Skip(1).Count(c => !c.Pinned) < 2)
            return [.. tunes];
        // Parse each key once. This table has at most 24 keys and "unknown",
        // regardless of the number of tunes in the setlist.
        var keys = new List<string?>();
        int KeyOf(Clip clip)
        {
            string? name = MusicKey.OfClip(clip);
            if (MusicKey.Distance(name, name) is null)
                name = null;
            int index = keys.IndexOf(name);
            if (index >= 0)
                return index;
            keys.Add(name);
            return keys.Count - 1;
        }
        int[] key = [.. tunes.Select(KeyOf)];
        var byKey = new double[keys.Count, keys.Count];
        for (int i = 0; i < keys.Count; i++)
            for (int j = 0; j < keys.Count; j++)
                byKey[i, j] = MusicKey.Distance(keys[i], keys[j]) is int distance ? distance * 0.1 : 1;
        double Cost(int from, int to)
        {
            // A tenth of tempo weighs about as much as a clash of keys.
            double tempo = tunes[from].Bpm is double a && tunes[to].Bpm is double b ? Math.Abs(Math.Log2(Beats.Fold(a / b))) / Math.Log2(1.1) : 1;
            return tempo + byKey[key[from], key[to]];
        }

        // From each to the one that follows best, then improved by turning parts around and moving single tunes.
        // Work by position throughout: several entries may name the very same SID.
        List<int> order = [0], left = [];
        int[] pins = new int[tunes.Count];
        for (int i = 1; i < tunes.Count; i++)
        {
            pins[i] = pins[i - 1] + (tunes[i].Pinned ? 1 : 0);
            if (!tunes[i].Pinned)
                left.Add(i);
        }
        while (order.Count < tunes.Count)
        {
            if (tunes[order.Count].Pinned)
            {
                order.Add(order.Count);
                continue;
            }
            int next = left.MinBy(t => Cost(order[^1], t));
            left.Remove(next);
            order.Add(next);
        }
        // The cost is symmetric. Reversing a run only changes its two outside
        // transitions. Moving one tune affects at most three transitions.
        double Edge(int from, int to) => to == order.Count ? 0 : Cost(order[from], order[to]);
        for (bool better = true; better;)
        {
            better = false;
            for (int i = 1; i < order.Count; i++)
                for (int j = 1; j < order.Count; j++)
                {
                    if (i == j || tunes[i].Pinned || tunes[j].Pinned) continue;
                    if (pins[i] != pins[j])
                    {
                        // Across a pin we may exchange the two entries, but never shift the run.
                        if (i > j) continue;
                        double before = Edge(i - 1, i) + Edge(i, i + 1) + Edge(j - 1, j) + Edge(j, j + 1);
                        double after = Edge(i - 1, j) + Edge(j, i + 1) + Edge(j - 1, i) + Edge(i, j + 1);
                        if (after >= before - 1e-9) continue;
                        (order[i], order[j]) = (order[j], order[i]);
                    }
                    else if (i < j)
                    {
                        double before = Edge(i - 1, i) + Edge(j, j + 1);
                        double after = Edge(i - 1, j) + Edge(i, j + 1);
                        if (after >= before - 1e-9) continue;
                        order.Reverse(i, j - i + 1);
                    }
                    else
                    {
                        double before = Edge(j - 1, j) + Edge(i - 1, i) + Edge(i, i + 1);
                        double after = Edge(j - 1, i) + Edge(i, j) + Edge(i - 1, i + 1);
                        if (after >= before - 1e-9) continue;
                        int one = order[i];
                        order.RemoveAt(i);
                        order.Insert(j, one);
                    }
                    better = true;
                }
        }
        return [.. order.Select(i => tunes[i])];
    }
}
