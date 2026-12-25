using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Where a blend has drawn into a tune's curves, so that another one can take it back first.</summary>
/// <param name="WasOut">Where the tune ended before.</param>
public sealed record BlendMark(double From, double To, double? WasOut = null);

public sealed record BlendOptions(int Bars = 8, bool SwapBass = true, bool OwnTempoAfter = false);

/// <summary>
/// Lets one tune pass into the next, as at a mixer: same tempo, bar on bar, the new one
/// comes up, the basses change over in the middle, the old one goes down. All of it is
/// drawn as ordinary curves and can be changed by hand afterwards.
/// </summary>
public static class Blend
{
    private const int BeatsPerBar = 4;
    /// <summary>How many bars the way back to a tune's own tempo takes.</summary>
    private const int ReturnBars = 8;
    private const double Near = 1e-6;

    /// <summary>The tune a clip follows on: the one that starts last before it.</summary>
    public static Clip? Previous(Mix mix, Clip clip)
    {
        List<Clip> order = InOrder(mix);
        int index = order.FindIndex(c => c.Id == clip.Id);
        return index > 0 ? order[index - 1] : null;
    }

    private static List<Clip> InOrder(Mix mix) => [.. mix.Clips.OrderBy(c => c.Start)];

    /// <summary>Blends every tune into the next. Returns how many could be.</summary>
    public static int All(Mix mix, BlendOptions options)
    {
        List<Clip> order = InOrder(mix);
        int done = 0;
        for (int i = 1; i < order.Count; i++)
            if (Between(mix, order[i - 1], order[i], options) is not null) done++;
        return done;
    }

    /// <summary>
    /// A cue in the later half of the old tune says where the blend begins; without one
    /// it ends with the tune. A cue in the first half of the new tune says what comes in
    /// there; without one it is its first whole bar. Tunes behind the new one move along.
    /// </summary>
    /// <returns>What was done, or null when the tunes are too short.</returns>
    public static string? Between(Mix mix, Clip old, Clip next, BlendOptions options)
    {
        double wasEnd = MixPlan.EndOf(next);
        Clip[] behind = [.. mix.Clips.Where(c => c != old && c != next && c.Start > next.Start)];
        Clip oldBefore = old.Copy(), nextBefore = next.Copy();
        double wasFaded = next.FadeIn?.To ?? 0;
        TakeBack(old, next);

        string? done = old.Bpm is not null && next.Bpm is not null ? OnBeat(old, next, options, wasFaded) : ByTime(old, next, options);
        if (done is null)
        {
            Restore(old, oldBefore);
            Restore(next, nextBefore);
            return null;
        }
        double moved = MixPlan.EndOf(next) - wasEnd;
        foreach (Clip clip in behind)
            clip.Start = Math.Max(0, clip.Start + moved);
        next.Lane = FreeLane(mix, next);
        return done;
    }

    private static string? OnBeat(Clip old, Clip next, BlendOptions options, double wasFaded)
    {
        var oldTime = new TimeMap(old.Speed, old.Tempo);
        double oldMiddle = (old.In + old.Out) / 2, nextMiddle = (next.In + next.Out) / 2;
        double? cueOut = old.Cues.Where(c => c >= oldMiddle && c < old.Out).Select(c => (double?)c).LastOrDefault();
        double? cueIn = next.Cues.Where(c => c >= next.In && c < nextMiddle).Select(c => (double?)c).FirstOrDefault();

        (double At, long Number)[] beats = [.. Beats.Lines(old, old.In, old.Out + 0.03)];
        double anchor = cueIn is double cue ? Beats.Snap(next, cue)
            : Beats.Lines(next, Math.Max(next.In, 0), next.Out).Where(l => l.Number % BeatsPerBar == 0).Select(l => l.At).DefaultIfEmpty(next.In).First();

        // The new tune at the tempo the old one has where the blend begins; half and double fit too.
        int bars = options.Bars, first;
        double speed;
        for (; ; bars /= 2)
        {
            if (bars < 1)
                return null;
            int count = bars * BeatsPerBar;
            if (cueOut is double from)
            {
                first = Array.IndexOf(beats, beats.MinBy(b => Math.Abs(b.At - from)));
                if (first + count >= beats.Length)
                    continue;
            }
            else
            {
                first = Array.FindLastIndex(beats, b => b.Number % BeatsPerBar == 0 && Array.IndexOf(beats, b) + count < beats.Length);
                if (first < 0 || beats[first].At < oldMiddle)
                    continue;
            }
            if (old.FadeIn is { } fade && beats[first].At < fade.To - Near)
                continue;
            speed = Beats.Fold(old.Bpm!.Value * oldTime.TempoAt(beats[first].At) / next.Bpm!.Value);
            if ((beats[first + count].At - beats[first].At) * speed / oldTime.TempoAt(beats[first].At) <= (next.Out - anchor) / 2)
                break;
        }

        double start = beats[first].At, end = beats[first + bars * BeatsPerBar].At, tempo = oldTime.TempoAt(start);
        // Both run through their own time in this proportion as long as they keep step.
        double ratio = speed / tempo, nextEnd = anchor + (end - start) * ratio;
        double beatIn = 60 / next.Bpm!.Value;

        // Whatever tempo the old tune changes to meanwhile, the new one goes along.
        double wasSpeed = next.Speed, returned = nextEnd + ReturnBars * BeatsPerBar * beatIn;
        double drawn = Math.Max(nextEnd, wasFaded) + ReturnBars * BeatsPerBar * beatIn + Near;
        List<CurvePoint> later = [.. next.Tempo.Points.Where(p => p.At > drawn).Select(p => p with { Value = p.Value * wasSpeed / speed })];
        next.Speed = speed;
        next.Tempo.Points.Clear();
        double last = oldTime.TempoAt(end) / tempo;
        CurvePoint[] bends = [.. old.Tempo.Points.Where(p => p.At > start && p.At < end)];
        if (bends.Length > 0 || Math.Abs(last - 1) > Near)
        {
            next.Tempo.Add(anchor, 1);
            foreach (CurvePoint bend in bends)
                next.Tempo.Add(anchor + (bend.At - start) * ratio, oldTime.TempoAt(bend.At) / tempo);
            next.Tempo.Add(nextEnd, last);
        }
        if (options.OwnTempoAfter && Math.Abs(speed * last - 1) > 0.001)
        {
            if (next.Tempo.IsEmpty) next.Tempo.Add(nextEnd, last);
            next.Tempo.Add(Math.Min(returned, next.Out), 1 / speed);
        }
        else if (later.Count > 0 && next.Tempo.IsEmpty)
            next.Tempo.Add(nextEnd, 1);
        next.Tempo.Points.AddRange(later);

        if (cueIn is not null)
            next.In = anchor;
        Place(old, next, start, anchor);
        Fade(old, next, start, end, anchor, nextEnd, 60 / old.Bpm!.Value, beatIn, options.SwapBass);
        string keys = MusicKey.OfClip(old) is { } a && MusicKey.OfClip(next) is { } b ? MusicKey.Fits(a, b) ? $", {a} and {b} fit" : $", but {a} and {b} do not fit" : "";
        return $"{bars} {(bars == 1 ? "bar" : "bars")} at {old.Bpm.Value * tempo:F1} BPM{keys}";
    }

    /// <summary>Without a beat in both there is still a crossfade.</summary>
    private static string? ByTime(Clip old, Clip next, BlendOptions options)
    {
        TimeMap oldTime = new(old.Speed, old.Tempo), nextTime = new(next.Speed, next.Tempo);
        double oldEnd = oldTime.ToHeard(old.Out), nextIn = nextTime.ToHeard(next.In);
        double seconds = Math.Min(options.Bars * 2, Math.Min(oldEnd - oldTime.ToHeard(old.In), nextTime.ToHeard(next.Out) - nextIn) / 2);
        if (seconds < 0.5)
            return null;
        double start = oldTime.ToArranged(oldEnd - seconds);
        Place(old, next, start, next.In);
        Fade(old, next, start, old.Out, next.In, nextTime.ToArranged(nextIn + seconds), 0.5, 0.5, options.SwapBass);
        return $"{seconds:F0} s, only faded: no steady beat is known in \"{(old.Bpm is null ? old : next).Title}\"";
    }

    /// <summary>Puts a position of the new tune onto one of the old.</summary>
    private static void Place(Clip old, Clip next, double start, double anchor)
    {
        TimeMap oldTime = new(old.Speed, old.Tempo), nextTime = new(next.Speed, next.Tempo);
        double at = old.Start + oldTime.ToHeard(start) - oldTime.ToHeard(old.In);
        next.Start = at - (nextTime.ToHeard(anchor) - nextTime.ToHeard(next.In));
        if (next.Start < 0)
            (next.In, next.Start) = (nextTime.ToArranged(nextTime.ToHeard(next.In) - next.Start), 0);
    }

    private static void Fade(Clip old, Clip next, double start, double end, double anchor, double nextEnd, double oldBeat, double nextBeat, bool swapBass)
    {
        double middle = (start + end) / 2, nextMiddle = (anchor + nextEnd) / 2;
        // The new one is up when the old one begins to go.
        Down(old.Volume, start, middle, end);
        Up(next.Volume, anchor, nextMiddle, nextEnd);
        if (swapBass)
        {
            Down(old.Bass.Curve, start, middle - oldBeat / 2, middle + oldBeat / 2);
            Up(next.Bass.Curve, nextMiddle - nextBeat / 2, nextMiddle + nextBeat / 2, nextEnd);
        }
        double wasOut = old.Out;
        old.FadeOut = new BlendMark(start, end, wasOut);
        next.FadeIn = new BlendMark(anchor, nextEnd);
        SetOut(old, end);
    }

    /// <summary>As it was until <paramref name="from"/>, then level, and from the middle on down to nothing.</summary>
    private static void Down(Curve curve, double from, double middle, double end)
    {
        double level = curve.At(from);
        curve.Points.RemoveAll(p => p.At >= from);
        if (!curve.IsEmpty)
            curve.Add(from, level);
        curve.Add(middle, level);
        curve.Add(end, 0);
    }

    private static void Up(Curve curve, double from, double middle, double end)
    {
        double level = curve.At(end);
        curve.Points.RemoveAll(p => p.At <= end);
        bool goesOn = !curve.IsEmpty;
        curve.Add(from, 0);
        curve.Add(middle, level);
        if (goesOn)
            curve.Add(end, level);
    }

    /// <summary>Removes what an earlier blend of these two has drawn.</summary>
    private static void TakeBack(Clip old, Clip next)
    {
        if (old.FadeOut is { } fadeOut)
        {
            Clear(old, fadeOut);
            // Unless it was trimmed since.
            if (fadeOut.WasOut is double wasOut && Math.Abs(old.Out - fadeOut.To) < Near)
                SetOut(old, wasOut);
            old.FadeOut = null;
        }
        if (next.FadeIn is { } fadeIn)
        {
            Clear(next, fadeIn);
            next.FadeIn = null;
        }
    }

    private static void Clear(Clip clip, BlendMark mark)
    {
        foreach (Curve curve in new[] { clip.Volume, clip.Bass.Curve })
        {
            curve.Points.RemoveAll(p => p.At >= mark.From - Near && p.At <= mark.To + Near);
            if (curve.Points.All(p => p.Value == 1))
                curve.Points.Clear();
        }
    }

    private static void SetOut(Clip clip, double value)
    {
        double old = clip.Out;
        clip.Out = value;
        foreach (Track track in clip.Tracks.Where(t => t.Loop?.Until == old))
            track.Loop = track.Loop! with { Until = Math.Max(value, track.Loop.To) };
    }

    private static void Restore(Clip clip, Clip from)
    {
        (clip.Start, clip.In, clip.Speed, clip.Tempo, clip.Volume, clip.Bass) = (from.Start, from.In, from.Speed, from.Tempo, from.Volume, from.Bass);
        (clip.FadeIn, clip.FadeOut) = (from.FadeIn, from.FadeOut);
        SetOut(clip, from.Out);
    }

    /// <summary>Its own lane when it has room there, else the first that has.</summary>
    private static int FreeLane(Mix mix, Clip clip)
    {
        double end = MixPlan.EndOf(clip);
        bool IsFree(int lane) => mix.Clips.All(c => c == clip || c.Lane != lane || MixPlan.EndOf(c) <= clip.Start || c.Start >= end);
        int lane = clip.Lane;
        if (!IsFree(lane))
            for (lane = 0; !IsFree(lane); lane++) { }
        return lane;
    }
}
