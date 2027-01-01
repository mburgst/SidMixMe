using SidMixMe.Audio;
using SidMixMe.Sid;
using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>The part of a tempo curve that a blend has drawn.</summary>
/// <param name="Was">The points that were there before.</param>
public sealed record Glide(double From, double To, List<CurvePoint> Was);

/// <summary>Where a blend has drawn into a tune's curves, so that another one can take it back first.</summary>
/// <param name="WasOut">Where the tune ended before.</param>
public sealed record BlendMark(double From, double To, double? WasOut = null, Glide? Tempo = null, TimedFade? Timed = null,
    double? WasIn = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Echo = false,
    VoiceFade? Voice = null, TransitionSettings? Automatic = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool KeepBass = false)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal DjDecision? Dj { get; init; }
}

public enum MixTempo
{
    /// <summary>Every tune has its own tempo; it glides from one to the next where they meet.</summary>
    Own,
    /// <summary>All run at the median of their tempos.</summary>
    Median,
    /// <summary>The speeds stay as they are.</summary>
    Kept
}

public sealed record BlendOptions(int Bars = 8, bool SwapBass = true, MixTempo Tempo = MixTempo.Own, int MaxTempoPercent = 0,
    bool SmartTransitions = false, bool DjMix = false)
{
    internal SampleIntensity Intensity { get; init; }
    internal int SampleGap { get; init; }
    internal LibrarySample[]? LocalSamples { get; init; }

    // One edit only. Reset automatic tempo realigns the volume fades without drawing new glides.
    internal bool KeepCurves { get; init; }
    internal DjTrial? Trial { get; init; }
    internal DjReview? Review { get; init; }
    internal CancellationToken Cancel { get; init; }
    internal DjPreview? Preview { get; init; }
    internal DjMode Mode { get; init; }
    internal EnergyGoal? Energy { get; init; }
    internal string? Style { get; init; }
    internal IReadOnlyDictionary<string, string>? Route { get; init; }
    internal IReadOnlyDictionary<string, DjMix.Match[]>? Exits { get; init; }
}

/// <summary>
/// Lets one tune pass into the next, as at a mixer: bar on bar, the new one comes up, the
/// basses change over in the middle, the old one goes down. Meanwhile the tempo glides
/// from that of the old tune to that of the new. All of it is drawn as ordinary curves
/// and can be changed by hand afterwards.
/// </summary>
public static partial class Blend
{
    private const int BeatsPerBar = 4;
    /// <summary>The tempo changes by no more than this in a bar, if there is room; the glide is then longer than the blend.</summary>
    private const double ChangePerBar = 0.02;
    private const double Near = 1e-6;

    /// <summary>The tune a clip follows on: the one that starts last before it.</summary>
    public static Clip? Previous(Mix mix, Clip clip)
    {
        List<Clip> order = InOrder(mix);
        int index = order.FindIndex(c => c.Id == clip.Id);
        return index > 0 ? order[index - 1] : null;
    }

    private static List<Clip> InOrder(Mix mix) => [.. mix.Decks.OrderBy(c => c.Start)];

    /// <summary>The tune that was blended in from a clip.</summary>
    private static Clip? Following(Mix mix, Clip clip)
    {
        List<Clip> order = InOrder(mix);
        int index = order.FindIndex(c => c.Id == clip.Id) + 1;
        return clip.FadeOut is not null && index > 0 && index < order.Count && order[index].FadeIn is not null ? order[index] : null;
    }

    /// <summary>The middle one of all tempos, where double and half time count as the same.</summary>
    public static double? MedianTempo(IEnumerable<Clip> clips)
    {
        static double Middle(IEnumerable<double> values)
        {
            double[] sorted = [.. values.Order()];
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }
        double[] tempos = [.. clips.Select(c => c.Bpm).OfType<double>()];
        if (tempos.Length == 0)
            return null;
        double first = Middle(tempos);
        return Middle(tempos.Select(t => first / Beats.Fold(first / t)));
    }

    internal static void SetSpeed(Clip clip, BlendOptions options, double? median)
    {
        if (clip.ProtectTempo || clip.SpeedByHand || options.Tempo == MixTempo.Kept)
            return;
        double speed = median is double wanted && clip.Bpm is double own ? Beats.Fold(wanted / own) : 1;
        clip.Speed = LimitedSpeed(clip, speed, options);
        clip.SpeedFromLeader = false;
    }

    public static double LimitedSpeed(Clip clip, double speed, BlendOptions options)
    {
        var (down, up) = clip.TempoLimits(options.MaxTempoPercent);
        if ((double.IsFinite(down) || double.IsFinite(up)) && speed != 1)
        {
            // A hand-drawn ramp is still present. A median correction must not
            // amplify it past the limit, or flatten it to force a match.
            double low = 1 - down, high = 1 + up;
            Curve ownCurve = clip.FadeIn?.Tempo is null && clip.FadeOut?.Tempo is null ? clip.Tempo : OwnTempo(clip);
            foreach (CurvePoint point in ownCurve.Points)
            {
                if (point.Value < 1 - down || point.Value > 1 + up)
                {
                    speed = 1;
                    break;
                }
                low = Math.Max(low, (1 - down) / point.Value);
                high = Math.Min(high, (1 + up) / point.Value);
            }
            speed = Math.Clamp(speed, low, high);
        }
        return speed;
    }

    /// <summary>Blends every tune into the next. Returns how many could be; the others follow one after the other.</summary>
    public static int All(Mix mix, BlendOptions options)
    {
        int changed = All(mix, options, null, default);
        DjMix.ArrangeSamples(mix.Clips, options);
        return changed;
    }

    internal static int All(Mix mix, BlendOptions options, PlanCache? cache, CancellationToken cancel)
    {
        if (options.DjMix) options = options with { Cancel = cancel };
        List<Clip> order = InOrder(mix);
        // A locked pair is an anchor, including both starts and both sets of curves.
        // The pairwise path also retains the outer fade at each boundary.
        if (order.Any(c => c.Locked || c.LockTransition || options.DjMix && c.FadeIn?.Dj?.Locks != null))
        {
            // Held DJ parts belong to a specific pair of source phrases.
            // A whole-list rebuild has no editor draft to restore them from.
            var anchors = Protected(mix);
            if (options.DjMix)
                for (int i = 1; i < order.Count; i++)
                    if (order[i].FadeIn?.Dj?.Locks != null)
                    {
                        anchors.Add(order[i - 1]);
                        anchors.Add(order[i]);
                    }
            if (options.DjMix && order.Count >= 3)
                options = DjMix.WithSequence(order, options);
            int changed = 0;
            for (int i = 1; i < order.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                if (DrawPair(mix, order[i - 1], order[i], options, fixedPairs: anchors) is not null)
                    changed++;
            }
            return changed;
        }
        double? median = options.Tempo == MixTempo.Median ? MedianTempo(order) : null;
        foreach (Clip clip in order)
        {
            TakeBack(clip, clip);
            SetSpeed(clip, options, median);
        }
        if (options.DjMix && order.Count >= 3)
            options = DjMix.WithSequence(order, options);
        // In a complete rebuild we place each tune from its predecessor. No need
        // to snapshot two clips and shift every later tune for each transition.
        var laneEnds = new Dictionary<int, double>();
        int done = 0;
        for (int i = 1; i < order.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            Clip old = order[i - 1], next = order[i];
            bool blended = cache?.Apply(old, next, options) ?? Draw(old, next, options) is not null;
            laneEnds[old.Lane] = MixPlan.EndOf(old);
            if (blended)
                done++;
            else
                next.Start = laneEnds[old.Lane];
            if (laneEnds.GetValueOrDefault(next.Lane) > next.Start + Near)
            {
                int lane = 0;
                while (laneEnds.GetValueOrDefault(lane) > next.Start + Near)
                    lane++;
                next.Lane = lane;
            }
        }
        return done;
    }

    /// <summary>Draws the blends at both ends of a clip anew after its tempo has changed.</summary>
    public static void Again(Mix mix, Clip clip, BlendOptions options)
    {
        DrawEnds(mix, clip, options);
        DjMix.Follow(mix, options);
    }

    internal static void DrawEnds(Mix mix, Clip clip, BlendOptions options)
    {
        if (clip.FadeIn is not null && Previous(mix, clip) is { FadeOut: not null } old)
            DrawPair(mix, old, clip, options with { Bars = BarsOf(old, options), Tempo = MixTempo.Kept });
        if (Following(mix, clip) is { } next)
            DrawPair(mix, clip, next, options with { Bars = BarsOf(clip, options), Tempo = MixTempo.Kept });
    }

    private static int BarsOf(Clip old, BlendOptions options) =>
        old.FadeOut?.Timed?.Bars ?? (old is { FadeOut: { } fade, Bpm: double bpm }
            ? Math.Max(1, (int)Math.Round((fade.To - fade.From) * bpm / 60 / BeatsPerBar)) : options.Bars);

    /// <summary>Gives tunes their original tempo back. Their blends stay, and what lies behind moves along.</summary>
    public static void ResetTempo(Mix mix, IReadOnlyList<Clip> clips, BlendOptions options) =>
        ResetGroup(mix, clips, options, default);

    /// <summary>The tempo curve as it is without the blends.</summary>
    public static Curve OwnTempo(Clip clip)
    {
        var own = new Curve { Points = [.. clip.Tempo.Points] };
        TakeBack(own, clip.FadeOut?.Tempo);
        TakeBack(own, clip.FadeIn?.Tempo);
        return own;
    }

    private static double OwnOut(Clip clip) => clip.FadeOut is { WasOut: double was } fade && Math.Abs(clip.Out - fade.To) < Near ? was : clip.Out;

    /// <summary>How much faster a tune is at its end than at its start, apart from blends.</summary>
    public static double Drift(Clip clip) => OwnTempo(clip) is var own ? own.At(OwnOut(clip)) / own.At(clip.In) : 1;

    /// <summary>
    /// Lets a tune get steadily faster or slower from start to end; 1 takes every change of
    /// tempo out. Its blends have to be drawn again afterwards.
    /// </summary>
    public static void SetDrift(Clip clip, double drift)
    {
        if (clip.Locked || clip.LockTransition || clip.ProtectTempo && drift != 1) return;
        clip.Tempo.Points = Math.Abs(drift - 1) < Near ? [] : [new CurvePoint(clip.In, 1), new CurvePoint(OwnOut(clip), drift)];
        clip.FadeIn = clip.FadeIn is { } fadeIn ? fadeIn with { Tempo = null } : null;
        clip.FadeOut = clip.FadeOut is { } fadeOut ? fadeOut with { Tempo = null } : null;
    }

    /// <summary>For mixes of versions that did not note what a blend had drawn into the tempo.</summary>
    internal static void MarkTempo(Clip clip)
    {
        if (clip.FadeIn is not { Tempo: null } fade || clip.Bpm is not double bpm)
            return;
        double last = clip.Tempo.Points.Where(p => p.At <= fade.To + 8 * BeatsPerBar * 60 / bpm + Near).Select(p => p.At).DefaultIfEmpty(fade.From).Last();
        if (last > fade.From)
            clip.FadeIn = fade with { Tempo = new Glide(fade.From, last, []) };
    }

    /// <summary>
    /// A cue in the later half of the old tune says where the blend begins; without one
    /// it ends with the tune. A cue in the first half of the new tune says what comes in
    /// there; without one it is its first whole bar. Tunes behind the new one move along.
    /// </summary>
    /// <returns>What was done, or null when the tunes are too short.</returns>
    public static string? Between(Mix mix, Clip old, Clip next, BlendOptions options)
    {
        if (old.Sample is not null || next.Sample is not null) return null;
        string? result = DrawPair(mix, old, next, options);
        if (result is not null) DjMix.Follow(mix, options);
        return result;
    }

    private static string? DrawPair(Mix mix, Clip old, Clip next, BlendOptions options, TempoSweep? sweep = null,
        HashSet<Clip>? fixedPairs = null)
    {
        var anchors = sweep?.Anchors ?? fixedPairs ?? Protected(mix);
        if (anchors.Contains(old) || anchors.Contains(next)) return null;
        double wasStart = next.Start, wasEnd = MixPlan.EndOf(next), wasSpeed = next.Speed;
        double stop = anchors.Where(c => c.Start > next.Start).Select(c => c.Start).DefaultIfEmpty(double.PositiveInfinity).Min();
        Clip[] behind = sweep != null ? [] : [.. mix.Decks.Where(c => c != old && c != next && c.Start > next.Start && c.Start < stop)];
        Clip oldBefore = old.Copy(), nextBefore = next.Copy();
        TakeBack(old, next);
        SetSpeed(next, options, options.Tempo == MixTempo.Median ? MedianTempo(mix.Decks) : null);

        string? done = Draw(old, next, options);
        double moved = MixPlan.EndOf(next) - wasEnd;
        if (done is null || next.Start >= stop || (sweep != null
            ? !sweep.PlacePair(old, next, wasStart, moved, stop) : behind.Any(c => c.Start + moved >= stop)))
        {
            Restore(old, oldBefore);
            Restore(next, nextBefore);
            return null;
        }
        foreach (Clip clip in behind)
            clip.Start = Math.Max(0, clip.Start + moved);
        if (sweep == null) next.Lane = FreeLane(mix, next);
        // At another speed the tune no longer keeps step with the one behind it.
        if (Math.Abs(next.Speed - wasSpeed) > Near && Following(mix, next) is { } following)
            DrawPair(mix, next, following, options with { Bars = BarsOf(next, options), Tempo = MixTempo.Kept }, fixedPairs: fixedPairs);
        return done;
    }

    private static string? DrawCore(Clip old, Clip next, BlendOptions options, bool automatic = false)
    {
        if (options.KeepCurves && next.Transition?.Shape != TransitionShape.HardCut)
            return ByTime(old, next, options, FadeCause.ByChoice);
        if (next.Transition is null && (options.SmartTransitions || options.DjMix))
            return Smart(old, next, options);
        if (next.Transition is { } custom)
        {
            if (custom.MixOut is double leave && (leave < Math.Max(old.In, old.FadeIn?.Tempo?.To ?? old.FadeIn?.To ?? 0) || leave > old.Out)
                || custom.MixIn is double enter && (enter < next.In || enter >= (next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out)))
                return null;
            if (custom.Shape == TransitionShape.HardCut) return CutOnBeat(old, next);
            options = options with { Bars = custom.Bars, SwapBass = custom.SwapBass };
            if (custom.Tempo != TransitionTempo.Match)
                return ByTime(old, next, options, FadeCause.ByChoice);
        }
        return old.Bpm is not null && next.Bpm is not null
            ? OnBeat(old, next, automatic ? options : options with { DjMix = false })
            : ByTime(old, next, options, FadeCause.MissingBeat);
    }

    private static string? OnBeat(Clip old, Clip next, BlendOptions options)
    {
        TimeMap oldTime = new(old.Speed, old.Tempo), nextTime = new(next.Speed, next.Tempo);
        double oldBpm = old.Bpm!.Value, nextBpm = next.Bpm!.Value;
        double oldMiddle = (old.In + old.Out) / 2, nextMiddle = (next.In + next.Out) / 2;
        double? cueOut = next.Transition?.MixOut ?? old.TransitionCue(false,
            Math.Max(old.In, old.FadeIn?.Tempo?.To ?? old.FadeIn?.To ?? 0), old.Out, oldMiddle);
        double? cueIn = next.Transition?.MixIn ?? next.TransitionCue(true,
            next.In, next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out, nextMiddle);
        var fromLimits = old.TempoLimits(options.MaxTempoPercent);
        var toLimits = next.TempoLimits(options.MaxTempoPercent);
        bool limited = double.IsFinite(fromLimits.Down) || double.IsFinite(fromLimits.Up)
            || double.IsFinite(toLimits.Down) || double.IsFinite(toLimits.Up);

        (double At, long Number)[] beats = [.. Beats.Lines(old, old.In, old.Out + Near)];
        if (beats.Length <= BeatsPerBar)
            return null;
        // A dragged point may be deliberately off-grid. Preserve its exact phase,
        // while the following intervals still respect the two tempos.
        if (next.Transition?.MixOut is double manual)
        {
            double offset = manual - beats.MinBy(b => Math.Abs(b.At - manual)).At;
            beats = [.. beats.Select(b => (At: b.At + offset, b.Number)).Where(b => b.At <= old.Out + Near)];
        }
        double anchor = next.Transition?.MixIn ?? (cueIn is double cue ? Beats.Snap(next, cue)
            : Beats.Lines(next, Math.Max(next.In, 0), next.Out).Where(l => l.Number % BeatsPerBar == 0).Select(l => l.At).DefaultIfEmpty(next.In).First());

        // How far the new tune goes in a beat of the old one; half and double time fit too.
        int bars = options.Bars, first, count;
        double times, step;
        for (; ; bars /= 2)
        {
            if (bars < 1)
                return null;
            count = bars * BeatsPerBar;
            if (cueOut is double from)
            {
                first = Array.IndexOf(beats, beats.MinBy(b => Math.Abs(b.At - from)));
                if (first + count >= beats.Length)
                    continue;
            }
            else
            {
                first = beats.Length - count - 1;
                while (first >= 0 && beats[first].Number % BeatsPerBar != 0)
                    first--;
                if (first < 0 || beats[first].At < oldMiddle)
                    continue;
            }
            if (old.FadeIn is { } fade && beats[first].At < fade.To - Near)
                continue;
            // A reset inside the overlap needs a shorter fade. Don't extrapolate a
            // single beat interval over a second grid with a different phase.
            if (old.GridAnchors is { Length: > 0 })
            {
                var grid = Beats.Grid(old, old.ToTune(beats[first].At));
                oldBpm = grid.Bpm ?? oldBpm;
                if (Math.Abs(beats[first + count].At - beats[first].At - 60 * count / oldBpm) > Near) continue;
            }
            if (next.GridAnchors is { Length: > 0 })
                nextBpm = Beats.Grid(next, next.ToTune(anchor)).Bpm ?? nextBpm;
            double apart = limited ? oldBpm / nextBpm
                : oldBpm * oldTime.TempoAt(beats[first].At) / (nextBpm * nextTime.TempoAt(anchor));
            times = apart / Beats.Fold(apart);
            step = 60 / (times * nextBpm);
            if (next.GridAnchors is { Length: > 0 } && next.ToTune(anchor) + count * step > Beats.Grid(next, next.ToTune(anchor)).Until + Near) continue;
            if (count * step <= (next.Out - anchor) / 2 &&
                anchor + count * step <= (next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out) + Near)
                break;
        }

        double start = beats[first].At, end = beats[first + count].At, nextEnd = anchor + count * step;

        // From tempo to tempo in even steps. A large change begins before the blend, in the old
        // tune alone, and goes on behind it in the new one.
        double wanted = times * nextBpm * nextTime.TempoAt(nextEnd), change = Math.Abs(wanted / (oldBpm * oldTime.TempoAt(start)) - 1);
        int more = BeatsPerBar * Math.Max(0, ((int)Math.Ceiling(change / ChangePerBar) - bars + 1) / 2);
        double low = Math.Max(oldBpm * (1 - fromLimits.Down), times * nextBpm * (1 - toLimits.Down));
        double high = Math.Min(oldBpm * (1 + fromLimits.Up), times * nextBpm * (1 + toLimits.Up));
        if (limited)
        {
            if (low > high + Near)
                return ByTime(old, next, options, FadeCause.TempoLimit);
            high = Math.Max(low, high);
            // Leave room either side to enter and leave the shared BPM range.
            double initial = oldBpm * oldTime.TempoAt(start);
            if (wanted < low || wanted > high || initial < low || initial > high)
                more = Math.Max(more, BeatsPerBar);
        }
        double earliest = Math.Max(oldMiddle, old.FadeIn is { } was ? was.Tempo?.To ?? was.To : 0);
        int before = Math.Min(more, Math.Max(0, first - Array.FindIndex(beats, b => b.At >= earliest - Near)));
        double latest = ((cueIn is null ? next.In : anchor) + next.Out) / 2;
        if (next.FadeOut is { } ending)
            latest = Math.Min(latest, ending.Tempo?.From ?? ending.From);
        int after = Math.Min(more, Math.Max(0, (int)((latest - nextEnd) / step)));

        double? plateau = null;
        if (options.Trial is { Tempo: not DjTempo.Glide } trial && change > 0.002 &&
            !old.ProtectTempo && !next.ProtectTempo && !old.SpeedByHand && !next.SpeedByHand &&
            options.Tempo != MixTempo.Kept && low <= high)
        {
            double initial = oldBpm * oldTime.TempoAt(start);
            double target = Math.Clamp(trial.Tempo switch
            {
                DjTempo.Before => wanted, DjTempo.After => initial, _ => Math.Sqrt(initial * wanted)
            }, low, high);
            static int Room(double a, double b) =>
                BeatsPerBar * (int)Math.Ceiling(Math.Abs(b / a - 1) / ChangePerBar);
            int pre = Room(initial, target), post = Room(target, wanted);
            if (first >= pre && beats[first - pre].At >= earliest - Near && nextEnd + post * step <= latest + Near
                && !old.Tempo.Points.Any(p => p.At > beats[first - pre].At + Near)
                && !next.Tempo.Points.Any(p => p.At < nextEnd + post * step - Near))
                (before, after, plateau) = (pre, post, target);
        }
        if (options.Trial is { } take && plateau == null) take.Tempo = DjTempo.Glide;
        double glideFrom = beats[first - before].At, glideTo = nextEnd + after * step;
        double slow = oldBpm * oldTime.TempoAt(glideFrom), fast = times * nextBpm * nextTime.TempoAt(glideTo);
        double At(int beat) => slow + (fast - slow) * beat / (before + count + after);
        double enter = plateau ?? At(before), leave = plateau ?? At(before + count);
        if (limited)
        {
            double exitSpeed = slow / oldBpm, entrySpeed = fast / (times * nextBpm);
            if (exitSpeed < 1 - fromLimits.Down - Near || exitSpeed > 1 + fromLimits.Up + Near ||
                entrySpeed < 1 - toLimits.Down - Near || entrySpeed > 1 + toLimits.Up + Near)
                return ByTime(old, next, options, FadeCause.ManualTempo);
            enter = Math.Clamp(enter, low, high);
            leave = Math.Clamp(leave, low, high);
            if (before == 0 && Math.Abs(enter - slow) > Near || after == 0 && Math.Abs(leave - fast) > Near)
                return ByTime(old, next, options, FadeCause.NoGlideRoom);
        }
        Glide? oldGlide = null, nextGlide = null;
        if (Math.Abs(fast / slow - 1) > 1e-5 || !old.Tempo.IsEmpty || !next.Tempo.IsEmpty)
        {
            double level = next.Tempo.At(glideTo);
            if (!old.ProtectTempo)
            {
                oldGlide = Cut(old.Tempo, glideFrom, Math.Max(end, old.Out));
                old.Tempo.Add(glideFrom, slow / (oldBpm * old.Speed));
                if ((limited || plateau != null) && before > 0)
                    old.Tempo.Add(start, enter / (oldBpm * old.Speed));
                old.Tempo.Add(end, leave / (oldBpm * old.Speed));
            }
            if (!next.ProtectTempo)
            {
                nextGlide = Cut(next.Tempo, 0, glideTo);
                next.Tempo.Add(anchor, enter / (times * nextBpm * next.Speed));
                if ((limited || plateau != null) && after > 0)
                    next.Tempo.Add(nextEnd, leave / (times * nextBpm * next.Speed));
                next.Tempo.Add(glideTo, level);
            }
        }

        double wasIn = next.In;
        if (cueIn is not null)
            next.In = anchor;
        Place(old, next, start, anchor);
        Fade(old, next, start, end, anchor, nextEnd, 60 / oldBpm, 60 / nextBpm, options.SwapBass, options.DjMix ? bars : 0, options.Trial);
        (old.FadeOut, next.FadeIn) = (old.FadeOut! with { Tempo = oldGlide }, next.FadeIn! with { Tempo = nextGlide, WasIn = wasIn != next.In ? wasIn : null });
        string keys = MusicKey.OfClip(old) is { } a && MusicKey.OfClip(next) is { } b ? MusicKey.Fits(a, b) ? $", {a} and {b} fit" : $", but {a} and {b} do not fit" : "";
        string tempo = Math.Abs(fast / slow - 1) < 0.002 ? $"at {slow:F1} BPM" : $"from {slow:F1} to {fast:F1} BPM";
        return $"{bars} {(bars == 1 ? "bar" : "bars")} {tempo}{keys}";
    }

    /// <summary>Makes room for a glide and keeps what was there.</summary>
    private static Glide Cut(Curve curve, double from, double to)
    {
        bool Within(CurvePoint p) => p.At >= from - Near && p.At <= to + Near;
        var glide = new Glide(from, to, [.. curve.Points.Where(Within)]);
        curve.Points.RemoveAll(Within);
        return glide;
    }

    private static void TakeBack(Curve curve, Glide? glide)
    {
        if (glide is null)
            return;
        curve.Points.RemoveAll(p => p.At >= glide.From - Near && p.At <= glide.To + Near);
        curve.Points = [.. curve.Points.Concat(glide.Was).OrderBy(p => p.At)];
    }

    /// <summary>Keep the speeds when a match is impossible. Avoid a long overlap of conflicting rhythms.</summary>
    private static string? ByTime(Clip old, Clip next, BlendOptions options, FadeCause cause, bool clearHighlights = false)
    {
        bool original = !options.KeepCurves && next.Transition?.Tempo == TransitionTempo.Original;
        double wasIn = next.In, wasOut = old.Out;
        double? mixOut = next.Transition?.MixOut ?? (next.Transition is null
            ? old.TransitionCue(false, Math.Max(old.In, old.FadeIn?.To ?? 0), old.Out - 0.5 + Near, (old.In + old.Out) / 2) : null);
        double mixIn = next.Transition?.MixIn ?? (next.Transition is null
            ? next.TransitionCue(true, next.In, next.FadeOut?.From ?? next.Out, (next.In + next.Out) / 2) : null) ?? next.In;
        if (clearHighlights) (mixIn, mixOut) = (next.In, null);
        Glide? exit = null, entry = null;
        double bar = cause == FadeCause.ByChoice && old.Bpm is double bpm ? BeatsPerBar * 60 / bpm : 2;
        if (original)
        {
            double length = Math.Min(bar * options.Bars, Math.Min((old.Out - old.In) / 2, (next.Out - mixIn) / 2));
            length = Math.Min(length, old.Out - (old.FadeIn?.Tempo?.To ?? old.FadeIn?.To ?? old.In));
            length = Math.Min(length, (next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out) - mixIn);
            if (mixOut is double leave) length = Math.Min(length, old.Out - leave);
            if (length < 0.5) return null;
            next.In = mixIn;
            if (mixOut.HasValue) SetOut(old, mixOut.Value + length);
            exit = OriginalTempo(old, length, outgoing: true);
            entry = OriginalTempo(next, length, outgoing: false);
            bar = length / options.Bars;
        }
        else if (!options.KeepCurves && next.Transition?.Tempo == TransitionTempo.Staged &&
            TempoMatch.Between(old, next, options.MaxTempoPercent) is { } bands)
        {
            var rates = bands.Speeds();
            double overlap = Math.Min(bar * (bands.Shared ? options.Bars : 1),
                Math.Min((old.Out - old.In) / rates.Exit, (next.Out - mixIn) / rates.Entry) / 2);
            if (mixOut is double leave) overlap = Math.Min(overlap, (old.Out - leave) / rates.Exit);
            if (overlap < 0.5) return null;
            double begin = mixOut ?? old.Out - overlap * rates.Exit;
            exit = Stage(old, begin, mixOut == null ? old.Out : begin + overlap * rates.Exit, rates.Exit, true);
            entry = Stage(next, mixIn, mixIn + overlap * rates.Entry, rates.Entry, false);
            bar = overlap / options.Bars;
        }
        TimeMap oldTime = new(old.Speed, old.Tempo), nextTime = new(next.Speed, next.Tempo);
        double oldEnd = oldTime.ToHeard(old.Out), nextIn = nextTime.ToHeard(mixIn);
        double seconds = Math.Min(options.Bars * bar, Math.Min(oldEnd - oldTime.ToHeard(old.In), nextTime.ToHeard(next.Out) - nextIn) / 2);
        if (clearHighlights && old.HasHighlights)
            seconds = Math.Min(seconds, oldEnd - oldTime.ToHeard(old.LastHighlight));
        if (clearHighlights && next.HasHighlights)
            seconds = Math.Min(seconds, nextTime.ToHeard(next.FirstHighlight) - nextIn);
        if (cause is not (FadeCause.MissingBeat or FadeCause.ByChoice))
            seconds = Math.Min(3, seconds);
        if (old.FadeIn is { } incoming)
            seconds = Math.Min(seconds, oldEnd - oldTime.ToHeard(incoming.To));
        if (next.FadeOut is { } outgoing)
            seconds = Math.Min(seconds, nextTime.ToHeard(outgoing.From) - nextIn);
        if (mixOut is double boundary)
            seconds = Math.Min(seconds, oldEnd - oldTime.ToHeard(boundary));
        if (seconds < 0.5 - Near)
        {
            TakeBack(old.Tempo, exit);
            TakeBack(next.Tempo, entry);
            return null;
        }
        double start = mixOut ?? oldTime.ToArranged(oldEnd - seconds);
        double end = mixOut.HasValue ? oldTime.ToArranged(oldTime.ToHeard(start) + seconds) : old.Out;
        next.In = mixIn;
        Place(old, next, start, next.In);
        Fade(old, next, start, end, next.In, nextTime.ToArranged(nextIn + seconds), 0.5, 0.5, options.SwapBass);
        static int? Override(Clip clip) => clip.ProtectTempo ? 0 : clip.TempoLimit == 0 ? -1 : clip.TempoLimit;
        var timed = new TimedFade(cause, options.Bars, options.MaxTempoPercent, Override(old), Override(next))
        {
            ExitBounds = old.ProtectTempo ? null : old.Directional,
            EntryBounds = next.ProtectTempo ? null : next.Directional
        };
        old.FadeOut = old.FadeOut! with { Timed = timed, Tempo = exit, WasOut = wasOut };
        next.FadeIn = next.FadeIn! with { Timed = timed, Tempo = entry, WasIn = wasIn != next.In ? wasIn : null };
        if (cause == FadeCause.ByChoice)
        {
            if (!original && (exit != null || entry != null)) return $"{seconds:0.##} s with staged tempo";
            return $"{seconds:0.##} s at {(original ? "original" : "current")} speeds";
        }
        return $"{seconds:0.#} s, only faded: {Reason(old, next, timed)}";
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

    private static void Fade(Clip old, Clip next, double start, double end, double anchor, double nextEnd, double oldBeat, double nextBeat, bool swapBass, int djBars = 0, DjTrial? trial = null)
    {
        double middle = (start + end) / 2, nextMiddle = (anchor + nextEnd) / 2;
        // The new one is up when the old one begins to go.
        TransitionShape shape = next.Transition?.Shape ?? TransitionShape.Mixer;
        VoiceFade? leaving = VoiceFade.Resolve(old, next.Transition, false, middle);
        VoiceFade? entering = VoiceFade.Resolve(next, next.Transition, true, nextMiddle);
        // Per-voice envelopes run before the master curve and leave manual automation intact.
        DjMix.BassReturn? trade = null;
        if (djBars >= 2 && (trial == null
            ? DjMix.Draw(old, next, start, end, anchor, nextEnd, djBars, swapBass, out trade)
            : DjMix.Perform(old, next, start, end, anchor, nextEnd, djBars, swapBass, trial, out trade)))
        {
            if (trial != null)
            {
                middle = start + (end - start) * trial.Swap;
                nextMiddle = anchor + (nextEnd - anchor) * trial.Swap;
                trial.Applied = true;
            }
            // Only taper the outer edges. Voice faders carry the shared groove.
            Down(old.Volume, start, end - oldBeat, end);
            // Establish the guide on the first beat, with a short de-click
            // ramp even when the source starts on a sustained oscillator.
            double pickup = trial?.Applied == true ? Math.Min(0.018, nextBeat / 8) : nextBeat;
            Up(next.Volume, anchor, anchor + pickup, nextEnd);
        }
        else if (leaving is not { PerVoice: true } && shape == TransitionShape.Mixer)
        {
            Down(old.Volume, start, middle, end);
            Up(next.Volume, anchor, nextMiddle, nextEnd);
        }
        else if (leaving is not { PerVoice: true })
            Crossfade(old.Volume, next.Volume, start, end, anchor, nextEnd, shape);
        if (swapBass)
        {
            oldBeat = Math.Min(oldBeat, end - start);
            nextBeat = Math.Min(nextBeat, nextEnd - anchor);
            if (trial is { Applied: true, BassSeconds: > 0 })
            {
                // Both ramps end together on the attack, including through
                // a glide or a change between half and double time.
                static double Begin(Clip c, double at, double seconds)
                {
                    var clock = new TimeMap(c.Speed, c.Tempo);
                    return clock.ToArranged(clock.ToHeard(at) - seconds);
                }
                Down(old.Bass.Curve, start, Begin(old, middle, trial.BassSeconds), middle);
                Up(next.Bass.Curve, Begin(next, nextMiddle, trial.BassSeconds), nextMiddle, nextEnd);
            }
            else
            {
                Down(old.Bass.Curve, start, middle - oldBeat / 2, middle + oldBeat / 2);
                Up(next.Bass.Curve, nextMiddle - nextBeat / 2, nextMiddle + nextBeat / 2, nextEnd);
            }
            trade?.Exchange(old.Bass.Curve, next.Bass.Curve, start, end, anchor, nextEnd);
        }
        double wasOut = old.Out;
        old.FadeOut = new BlendMark(start, end, wasOut, Echo: shape == TransitionShape.EchoOut, Voice: leaving, KeepBass: !swapBass);
        next.FadeIn = new BlendMark(anchor, nextEnd, Voice: entering, KeepBass: !swapBass);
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
            DjMix.Clear(old, DjSide.Exit);
            Clear(old, fadeOut);
            TakeBack(old.Tempo, fadeOut.Tempo);
            // Unless it was trimmed since.
            if (fadeOut.WasOut is double wasOut && Math.Abs(old.Out - fadeOut.To) < Near)
                SetOut(old, wasOut);
            old.FadeOut = null;
        }
        if (next.FadeIn is { } fadeIn)
        {
            DjMix.Clear(next, DjSide.Entry);
            Clear(next, fadeIn);
            TakeBack(next.Tempo, fadeIn.Tempo);
            if (fadeIn.WasIn is double was && Math.Abs(next.In - fadeIn.From) < Near)
                next.In = was;
            next.FadeIn = null;
        }
    }

    private static void Clear(Clip clip, BlendMark mark)
    {
        if (mark.From == mark.To) return; // A hard cut draws no curves.
        foreach (Curve curve in new[] { clip.Volume, clip.Bass.Curve })
        {
            if (curve == clip.Volume && mark.Voice is { PerVoice: true }) continue;
            if (curve == clip.Bass.Curve && mark.KeepBass) continue;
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
        clip.Tracks = from.Tracks;
        clip.FilterCurve = from.FilterCurve;
        clip.SpeedFromLeader = from.SpeedFromLeader;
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
