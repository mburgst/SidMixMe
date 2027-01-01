using System.Text.Json;
using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>One point of a curve; At is in seconds of the arranged tune, see <see cref="Clip"/>.</summary>
public sealed record CurvePoint(double At, double Value)
{
    // Rebuilding one boundary must leave the opposite side and manual points alone.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal DjSide Dj { get; init; }
}

/// <summary>Straight lines between points, level before the first and after the last.</summary>
public sealed class Curve
{
    public List<CurvePoint> Points { get; set; } = [];

    internal Curve Copy() => new() { Points = [.. Points] };

    [JsonIgnore]
    public bool IsEmpty => Points.Count == 0;

    // The cursor is only a hint. A seek, an echo tap, a point edit or another
    // reader may have moved it. Always verify both bounds in local variables.
    private int _next;

    internal int UpperBound(double at)
    {
        int hi = Points.Count;
        if (hi == 0 || !(Points[0].At <= at)) return 0;
        if (Points[^1].At <= at) return hi;
        int next = _next;
        if ((uint)next < (uint)hi && next > 0 && Points[next - 1].At <= at)
        {
            if (Points[next].At > at) return next;
            if (next + 1 < hi && Points[next + 1].At > at) return _next = next + 1;
        }
        int lo = 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (Points[mid].At <= at) lo = mid + 1;
            else hi = mid;
        }
        return _next = lo;
    }

    public double At(double position, double whenEmpty = 1)
    {
        if (Points.Count == 0)
            return whenEmpty;
        int next = UpperBound(position);
        if (next == 0)
            return Points[0].Value;
        if (next == Points.Count)
            return Points[^1].Value;
        CurvePoint a = Points[next - 1], b = Points[next];
        return a.Value + (b.Value - a.Value) * (position - a.At) / (b.At - a.At);
    }

    public CurvePoint Add(double at, double value)
    {
        var point = new CurvePoint(at, value);
        Points.Insert(UpperBound(at), point);
        return point;
    }
}

/// <summary>The part of the whole tune between From and To is played Times times.</summary>
public sealed record TuneLoop(double From, double To, int Times)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CrossfadeMs { get; init; }
}

/// <summary>
/// One voice repeats From to To until Until, and is then where it would have been
/// without the loop: in step with the others again.
/// </summary>
public sealed record VoiceLoop(double From, double To, double Until)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool Dj { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CrossfadeMs { get; init; }
}

/// <summary>One band of a clip's equaliser: 1 leaves it alone, 0 takes it out.</summary>
public sealed class Band
{
    public double Gain { get; set; } = 1;
    public Curve Curve { get; set; } = new();

    internal Band Copy() => new() { Gain = Gain, Curve = Curve.Copy() };

    [JsonIgnore]
    public bool IsNeutral => Gain == 1 && Curve.Points.All(p => p.Value == 1);

    public double At(double position) => Gain * Curve.At(position);
}

public sealed class Track
{
    public bool Mute { get; set; }
    public bool Solo { get; set; }
    public double Gain { get; set; } = 1;
    public Curve Volume { get; set; } = new();
    public VoiceLoop? Loop { get; set; }

    internal Track Copy()
    {
        var copy = (Track)MemberwiseClone();
        copy.Volume = Volume.Copy();
        return copy;
    }
}

/// <summary>
/// A tune on the timeline. There are three times. The timeline is what the listener
/// hears. The arranged time runs through the tune at its original tempo with the
/// repetitions of <see cref="Loop"/> written out; In, Out, curves and voice loops are
/// in it, so they stay on their note when the tempo changes. The tune time is the
/// position in the original tune; the tune's own loop is given in it.
/// </summary>
public sealed partial class Clip
{
    /// <summary>Four for each chip: voices 1 to 3 and the rest, which holds the samples.</summary>
    public const int TracksPerChip = 4;
    [JsonIgnore] internal int SourceDefault { get; set; } = 1;
    [JsonInclude] internal PatternTake[]? PatternTakes { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Identity of the setlist entry, independent of title, subtune or filename.</summary>
    public string? SourceId { get; set; }
    /// <summary>Last automatic layout, used to recognise later hand edits without storing a second mix.</summary>
    public string? BuiltStamp { get; set; }
    public double? BuiltStart { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Locked { get; set; }
    /// <summary>Protect the incoming transition and both sides of the overlap.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LockTransition { get; set; }
    public string File { get; set; } = "";

    /// <summary>Fingerprint of the expected SID, including files outside the HVSC. See <see cref="MixFile"/>.</summary>
    public string? Md5 { get; set; }

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public int Song { get; set; }

    /// <summary>Seconds of the tune that are recorded.</summary>
    public double Length { get; set; }

    /// <summary>Setlist override. Null follows the project, zero means the whole tune.</summary>
    public int? MaxSeconds { get; set; }

    /// <summary>Keep this setlist entry in its slot when choosing the best order.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Pinned { get; set; }

    /// <summary>Leave the level alone when building a mix from the setlist.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SkipLeveling { get; set; }

    /// <summary>Fixed loudness correction in dB, independent of all manual gains and curves.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double LevelDb { get; set; }

    [JsonIgnore]
    public double LevelFactor => LevelDb == 0 || SkipLeveling ? 1 : Math.Pow(10, LevelDb / 20);

    /// <summary>Reattached from the local cache. The mix plays the same without it.</summary>
    [JsonIgnore]
    public Sid.TuneAnalysis? Analysis { get; set; }

    public double Start { get; set; }
    public int Lane { get; set; }
    public double In { get; set; }
    public double Out { get; set; }
    /// <summary>The number of its colour in the timeline.</summary>
    public int? Colour { get; set; }

    /// <summary>How its chips sound; null is the normal way.</summary>
    public ChipSound? Sound { get; set; }

    public bool Mute { get; set; }
    public bool Solo { get; set; }
    public double Gain { get; set; } = 1;
    public Curve Volume { get; set; } = new();

    /// <summary>1 is the original tempo. The curve multiplies it.</summary>
    public double Speed { get; set; } = 1;

    /// <summary>Somebody has chosen the speed; blending leaves it alone then.</summary>
    public bool SpeedByHand { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SpeedFromLeader { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProtectTempo { get; set; }

    /// <summary>Maximum automatic deviation in percent. Null follows the project, zero removes the limit.</summary>
    public int? TempoLimit { get; set; }

    // A blank side inherits the ordinary limit. Zero forbids that direction.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TempoBounds? Directional { get; set; }
    public (double Down, double Up) TempoLimits(int project)
    {
        if (ProtectTempo) return (0, 0);
        double inherited = EffectiveTempoLimit(project);
        return (Directional?.Down / 100.0 ?? inherited, Directional?.Up / 100.0 ?? inherited);
    }

    internal double LimitFor(int project, double speed)
    {
        var limits = TempoLimits(project);
        return speed < 1 ? limits.Down : limits.Up;
    }

    public double EffectiveTempoLimit(int projectPercent) => ProtectTempo ? 0
        : (TempoLimit ?? projectPercent) == 0 ? double.PositiveInfinity : (TempoLimit ?? projectPercent) / 100.0;

    public Curve Tempo { get; set; } = new();
    public bool KeepPitch { get; set; } = true;
    public double Semitones { get; set; }
    public TuneLoop? Loop { get; set; }
    public List<Track> Tracks { get; set; } = [];

    public Band Bass { get; set; } = new();
    public Band Mid { get; set; } = new();
    public Band Treble { get; set; } = new();

    /// <summary>0 is open. Towards -1 only the bass is left, towards 1 only the treble. The curve is added.</summary>
    public double Filter { get; set; }
    public Curve FilterCurve { get; set; } = new();

    [JsonIgnore]
    public bool UsesEqualiser => !(Bass.IsNeutral && Mid.IsNeutral && Treble.IsNeutral);

    [JsonIgnore]
    public bool UsesFilter => Filter != 0 || FilterCurve.Points.Any(p => p.Value != 0)
        || FadeIn?.Voice?.Mode == VoiceTransition.FilterSweep || FadeOut?.Voice?.Mode == VoiceTransition.FilterSweep;

    /// <summary>Every curve that belongs to the whole tune.</summary>
    [JsonIgnore]
    public IEnumerable<Curve> Curves => [Volume, Tempo, Bass.Curve, Mid.Curve, Treble.Curve, FilterCurve];

    public double? Bpm { get; set; }
    public double FirstBeat { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GridByHand { get; set; }
    public BeatAnchor[]? GridAnchors { get; set; }
    public HotCue[]? HotCues { get; set; }
    public string? Key { get; set; }

    /// <summary>How far the tune's notes lie from concert pitch, in semitones.</summary>
    public double Tuning { get; set; }

    /// <summary>Places worth finding again, in arranged time and in order.</summary>
    public List<double> Cues { get; set; } = [];

    // A hot cue inside a repeated section refers to its first remaining occurrence.
    internal double ArrangedCue(HotCue cue)
    {
        if (Loop is not { } loop || cue.At < loop.From) return cue.At;
        double span = loop.To - loop.From;
        double passes = cue.At >= loop.To ? loop.Times - 1 : Math.Clamp(Math.Ceiling((In - cue.At) / span), 0, loop.Times - 1);
        return cue.At + passes * span;
    }

    internal IEnumerable<double> CuePoints => HotCues is { Length: > 0 }
        ? Cues.Concat(HotCues.Where(c => c.At < Length).Select(ArrangedCue)).Distinct().Order() : Cues;

    /// <summary>Prefer a named entry or exit over a generic cue. Musical landmarks and jumps are personal.</summary>
    public double? TransitionCue(bool incoming, double low, double high, double? genericBoundary = null)
    {
        if (Cues.Count == 0 && HotCues is not { Length: > 0 }) return null;
        double? Pick(IEnumerable<double> points) => incoming
            ? points.Where(t => t >= low && t < high).Min(t => (double?)t)
            : points.Where(t => t >= low && t < high).Max(t => (double?)t);
        IEnumerable<double> Of(HotCueKind kind) => (HotCues ?? []).Where(c => c.Kind == kind && c.At < Length).Select(ArrangedCue);
        if (Pick(Of(incoming ? HotCueKind.MixIn : HotCueKind.MixOut)) is double preferred) return preferred;
        // Only generic cues rely on which half of the tune they are in.
        if (genericBoundary is double split)
        {
            if (incoming) high = Math.Min(high, split);
            else low = Math.Max(low, split);
        }
        return Pick(Cues.Concat(Of(HotCueKind.Auto)));
    }

    public BlendMark? FadeIn { get; set; }
    public BlendMark? FadeOut { get; set; }

    /// <summary>Individual settings for the incoming transition. Null follows the project.</summary>
    public TransitionSettings? Transition { get; set; }

    [JsonIgnore]
    public double ArrangedLength => Length + (Loop is null ? 0 : (Loop.Times - 1) * (Loop.To - Loop.From));

    [JsonIgnore]
    public bool ChangesTempo => Speed != 1 || Tempo.Points.Any(p => p.Value != 1);

    /// <summary>The tune position heard at an arranged position.</summary>
    public double ToTune(double arranged)
    {
        if (Loop is null || arranged < Loop.From)
            return arranged;
        double length = Loop.To - Loop.From, inside = arranged - Loop.From;
        return inside < length * Loop.Times ? Loop.From + inside % length : arranged - (Loop.Times - 1) * length;
    }

    /// <summary>
    /// Sets or removes the loop of the whole tune. What lies behind it, curves and
    /// voice loops, moves along and stays on its note.
    /// </summary>
    public void SetLoop(TuneLoop? loop)
    {
        TuneLoop? old = Loop;
        double oldExtra = old is null ? 0 : (old.Times - 1) * (old.To - old.From);
        double extra = loop is null ? 0 : (loop.Times - 1) * (loop.To - loop.From);
        double Move(double at)
        {
            double tune = old is null || at <= old.To ? at : Math.Max(old.To, at - oldExtra);
            return loop is null || tune < loop.To ? tune : tune + extra;
        }

        In = Move(In);
        Out = Math.Max(In + 0.1, Move(Out));
        foreach (Curve curve in Tracks.Select(t => t.Volume).Concat(Curves))
            curve.Points = [.. curve.Points.Select(p => p with { At = Move(p.At) })];
        if (LevelCuts != null) LevelCuts = [.. LevelCuts.Select(cut => cut.Move(Move)).Where(cut => cut.To > cut.From)];
        foreach (Track track in Tracks.Where(t => t.Loop is not null))
            track.Loop = track.Loop! with { From = Move(track.Loop.From), To = Move(track.Loop.To), Until = Move(track.Loop.Until) };
        Cues = [.. Cues.Select(Move)];
        BlendMark? Moved(BlendMark? mark) => mark is null ? null : mark with
        {
            From = Move(mark.From), To = Move(mark.To), WasOut = mark.WasOut is double was ? Move(was) : null,
            Tempo = mark.Tempo is null ? null : new Glide(Move(mark.Tempo.From), Move(mark.Tempo.To), [.. mark.Tempo.Was.Select(p => p with { At = Move(p.At) })])
        };
        (FadeIn, FadeOut) = (Moved(FadeIn), Moved(FadeOut));
        Loop = loop;
    }

    /// <summary>A snapshot for editing or playback. Only immutable records and strings are shared.</summary>
    public Clip Copy()
    {
        static BlendMark? CloneMark(BlendMark? mark) => mark?.Tempo is { } glide
            ? mark with { Tempo = glide with { Was = [.. glide.Was] } } : mark;

        var copy = (Clip)MemberwiseClone();
        copy.Volume = Volume.Copy();
        if (LevelCuts != null) copy.LevelCuts = [.. LevelCuts];
        copy.Tempo = Tempo.Copy();
        copy.Tracks = [.. Tracks.Select(t => t.Copy())];
        copy.Bass = Bass.Copy();
        copy.Mid = Mid.Copy();
        copy.Treble = Treble.Copy();
        copy.FilterCurve = FilterCurve.Copy();
        copy.Cues = [.. Cues];
        copy.GridAnchors = GridAnchors is null ? null : [.. GridAnchors];
        copy.HotCues = HotCues is null ? null : [.. HotCues];
        copy.MustPlay = MustPlay is null ? null : [.. MustPlay];
        copy.FadeIn = CloneMark(FadeIn);
        copy.FadeOut = CloneMark(FadeOut);
        return copy;
    }
}

public sealed partial class Mix
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, RespectNullableAnnotations = true
    };

    private const int Newest = 2;

    public int Version { get; set; } = Newest;
    public double Gain { get; set; } = 1;
    /// <summary>Choices for rebuilding this setlist. Older projects use the local defaults.</summary>
    public AutoMixOptions? Options { get; set; }
    public List<Clip> Clips { get; set; } = [];
    public List<MixMarker> Markers { get; set; } = [];
    public MixRange? Range { get; set; }

    /// <summary>Tunes chosen for the mix, in their order. They need not be in it yet.</summary>
    public List<Clip> Setlist { get; set; } = [];

    /// <summary>Every tune the file names, in the mix and in the setlist.</summary>
    [JsonIgnore]
    public IEnumerable<Clip> Tunes => Clips.Concat(Setlist);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static Mix FromJson(string json)
    {
        Mix mix = JsonSerializer.Deserialize<Mix>(json, Json) ?? throw new InvalidDataException("The file holds no mix.");
        mix.ValidateVariants();
        Validate(mix);
        return mix;
    }

    private static void Validate(Mix mix)
    {
        if (mix.Version is < 1 or > Newest)
            throw new InvalidDataException("The mix was saved by a newer version of SidMixMe.");
        if (mix.Options is { IsValid: false })
            throw new InvalidDataException("The mix has unknown transition or length settings.");
        if (mix.Range is { IsValid: false } || mix.Markers.Exists(m => m is null || !m.IsValid))
            throw new InvalidDataException("The mix has an invalid time range or marker.");
        mix.ValidateSetlists();
        foreach (Clip clip in mix.Tunes.Concat(mix.ParkedTunes))
        {
            if (clip is null || clip.Tracks.Exists(t => t is null))
                throw new InvalidDataException("The project has an empty tune or voice entry.");
            if (!clip.ValidHighlights() || !HotCue.Valid(clip.HotCues) || !BeatAnchor.Valid(clip.GridAnchors))
                throw new InvalidDataException("The project has an invalid hot cue or grid anchor.");
            if (clip.PatternTakes?.Any(t => t is null || !t.Valid(clip)) == true)
                throw new InvalidDataException("A saved automation edit is invalid.");
            if (clip.Sample is { Valid: false } || clip.MaxSeconds is < 0 || !(clip.Length > 0) || !double.IsFinite(clip.Length) || !(clip.Out > clip.In) || !double.IsFinite(clip.Out)
                || !double.IsFinite(clip.Start) || !double.IsFinite(clip.In) || !(clip.Speed > 0) || !double.IsFinite(clip.Speed)
                || clip.Bpm is < Beats.MinBpm or > Beats.MaxBpm || !double.IsFinite(clip.FirstBeat)
                || clip.TempoLimit is < 0 or >= 100 || clip.Directional is { Valid: false } || clip.ProtectTempo && clip.ChangesTempo
                || clip.LevelDb is < -60 or > 12 || !double.IsFinite(clip.LevelDb)
                || clip.Loop is { } loop && (!(loop.To - loop.From > 0.001) || loop.Times < 1 || loop.CrossfadeMs is < 0 or > 20)
                || clip.Sound is { IsValid: false }
                || clip.RoleMap is { } map && !map.Valid(clip)
                || clip.FadeIn?.Timed is { IsValid: false } || clip.FadeOut?.Timed is { IsValid: false }
                || clip.Transition is { IsValid: false }
                || clip.FadeIn?.Automatic is { IsValid: false }
                || clip.FadeIn?.Voice?.Valid(clip) == false || clip.FadeOut?.Voice?.Valid(clip) == false
                || clip.Curves.Concat(clip.Tracks.Select(t => t.Volume)).Any(c => c.Points.Exists(InvalidPoint))
                || clip.LevelCuts?.Any(cut => !cut.Valid) == true
                || clip.FadeIn?.Tempo?.Was.Exists(InvalidPoint) == true || clip.FadeOut?.Tempo?.Was.Exists(InvalidPoint) == true
                || clip.Tracks.Any(t => t.Loop is { } l && (!(l.To - l.From > 0.001) || l.CrossfadeMs is < 0 or > 20)))
                throw new InvalidDataException(clip.Bpm is < Beats.MinBpm or > Beats.MaxBpm
                    ? $"The tempo of \"{clip.Title}\" must be between {Beats.MinBpm} and {Beats.MaxBpm} BPM."
                    : $"The mix is damaged at \"{clip.Title}\".");
        }
        static bool InvalidPoint(CurvePoint p) => p is null || !double.IsFinite(p.At) || !double.IsFinite(p.Value);
        if (mix.Version == 1)
        {
            foreach (Clip clip in mix.Clips)
                Blend.MarkTempo(clip);
            mix.Version = Newest;
        }
        mix.FollowMarkers();
    }
}
