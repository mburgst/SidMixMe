using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Makes a finished mix of a setlist, and finds a good order for one.</summary>
public static partial class AutoMix
{
    private const int BeatsPerBar = 4;

    public static (List<Clip> Clips, int Blended) Build(IReadOnlyList<Clip> setlist, AutoMixOptions options, CancellationToken cancel = default)
        => Plan(setlist, options, null, 0, cancel);

    private static (List<Clip> Clips, int Blended) BuildOnce(IReadOnlyList<Clip> setlist, AutoMixOptions options,
        Blend.PlanCache? cache, CancellationToken cancel)
    {
        var result = Build(setlist, [.. setlist.Select(End)], options.MostSeconds, options.Blend, cache, cancel);
        Level(result.Clips, options);
        return result;
    }

    private static double End(Clip clip) => clip.Analysis is { MusicEnd: > 0 } known && known.MusicEnd > clip.In
        ? known.MusicEnd : clip.Length;

    /// <summary>One constant correction per tune. Leave room for two coinciding
    /// peaks and limit boosts on faint recordings. No automation is rewritten.</summary>
    public static void Level(IReadOnlyList<Clip> clips, AutoMixOptions options)
    {
        static double Headroom(Clip c) => 20 * Math.Log10(0.45 / c.Analysis!.Peak);
        static bool Measured(Clip c) => !c.SkipLeveling && !c.Locked && c.Analysis is { Loudness: not null, Peak: > 0 };
        double target = -18;
        if (options.LevelVolumes)
            foreach (Clip clip in clips.Where(Measured))
                target = Math.Clamp(clip.Analysis!.Loudness!.Value + Headroom(clip), -24, target);
        foreach (Clip clip in clips)
        {
            if (clip.Locked) continue;
            clip.LevelDb = options.LevelVolumes && Measured(clip)
                ? Math.Clamp(Math.Min(target - clip.Analysis!.Loudness!.Value, Headroom(clip)), -60, 9) : 0;
        }
    }

    /// <param name="setlist">With tempo and key, as far as they could be found.</param>
    /// <param name="ends">Where the music of each tune ends, see <see cref="MusicEnd"/>.</param>
    /// <param name="most">Seconds that a tune is played at most; null plays it whole.</param>
    /// <returns>The mix's tunes, and how many of the transitions could be blended.</returns>
    public static (List<Clip> Clips, int Blended) Build(IReadOnlyList<Clip> setlist, IReadOnlyList<double> ends, double? most, BlendOptions options)
    {
        var result = Build(setlist, ends, most, options, null, default);
        DjMix.ArrangeSamples(result.Clips, options);
        return result;
    }

    private static (List<Clip> Clips, int Blended) Build(IReadOnlyList<Clip> setlist, IReadOnlyList<double> ends,
        double? most, BlendOptions options, Blend.PlanCache? cache, CancellationToken cancel)
    {
        var mix = new Mix();
        double at = 0;
        for (int i = 0; i < setlist.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            Clip clip = setlist[i].Copy();
            clip.SourceId = setlist[i].Id;
            clip.Id = Guid.NewGuid().ToString("N");
            clip.In = Math.Min(clip.In, clip.FirstHighlight);
            double end = Math.Max(clip.LastHighlight, Math.Clamp(ends[i], Math.Min(10, clip.Length), clip.Length));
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
            clip.Out = Math.Max(clip.Out, clip.LastHighlight);
            (clip.Start, clip.Lane) = (at, i % 2);
            at = MixPlan.EndOf(clip);
            mix.Clips.Add(clip);
        }
        int blended = Blend.All(mix, options, cache, cancel);
        // A last tune that is cut short goes out softly.
        if (mix.Clips.LastOrDefault() is { } last && last.Out > last.LastHighlight && last.Out < Math.Min(ends[^1], last.Length) - 1)
        {
            double fade = Math.Min(Math.Min(last.Out - last.LastHighlight, 8), (last.Out - last.In) / 4);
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

    /// <summary>Keep the first tune and every pinned position.</summary>
    public static List<Clip> InBestOrder(IReadOnlyList<Clip> tunes) => InBestOrder(tunes, new AutoMixOptions());
}
