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
            bool shortened = most is double limit && end > limit;
            // The way out begins with a phrase: these mostly have eight bars.
            double wanted = shortened ? most!.Value : end;
            clip.Out = PhraseEnd(clip, wanted, 8);
            // Eight bars of a slow tune are a lot to lose of a short time.
            if (clip.Out < wanted - 0.1 * (wanted - clip.In))
                clip.Out = PhraseEnd(clip, wanted, 4);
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
        return cut >= clip.In + 2 * phrase ? Math.Min(cut, clip.Length) : end;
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

    /// <summary>How badly one tune follows another: a tenth of tempo weighs about as much as a clash of keys.</summary>
    private static double Cost(Clip from, Clip to)
    {
        double tempo = from.Bpm is double a && to.Bpm is double b ? Math.Abs(Math.Log2(Beats.Fold(a / b))) / Math.Log2(1.1) : 1;
        double key = MusicKey.Distance(MusicKey.OfClip(from), MusicKey.OfClip(to)) is int distance ? distance * 0.1 : 1;
        return tempo + key;
    }

    /// <summary>The order in which tempo and key change least. The first tune stays the first.</summary>
    public static List<Clip> InBestOrder(IReadOnlyList<Clip> tunes)
    {
        if (tunes.Count < 3)
            return [.. tunes];
        // From each to the one that follows best, then improved by turning parts around and moving single tunes.
        List<Clip> order = [tunes[0]], left = [.. tunes.Skip(1)];
        while (left.Count > 0)
        {
            Clip next = left.MinBy(t => Cost(order[^1], t))!;
            left.Remove(next);
            order.Add(next);
        }
        double Sum(List<Clip> list) => list.Zip(list.Skip(1), Cost).Sum();
        double best = Sum(order);
        for (bool better = true; better;)
        {
            better = false;
            for (int i = 1; i < order.Count; i++)
                for (int j = 1; j < order.Count; j++)
                {
                    if (i == j) continue;
                    List<Clip> moved = [.. order];
                    if (i < j)
                        moved.Reverse(i, j - i + 1);
                    else
                    {
                        Clip one = moved[i];
                        moved.RemoveAt(i);
                        moved.Insert(j, one);
                    }
                    if (Sum(moved) is var sum && sum < best - 1e-9)
                        (order, best, better) = (moved, sum, true);
                }
        }
        return order;
    }
}
