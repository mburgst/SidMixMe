using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

internal enum PatternEffect { Curves, MelodyOnly, DrumLoop, Exchange, EchoBreak }
internal sealed record PatternRoute(int Chip = 0, int Voice = 0, int Strength = 100);

// Store the exact edits in the affected interval only. Bypass must never erase a
// later manual edit, nor change an unrelated curve when re-enabled after a reload.
internal sealed record PatternChange(PatternLane Lane, int Track, CurvePoint[] Before, CurvePoint[] After,
    VoiceLoop? Was, VoiceLoop? Now)
{
    internal Curve CurveOf(Clip c) => Lane switch
    {
        PatternLane.Voices => c.Tracks[Track].Volume, PatternLane.Bass => c.Bass.Curve,
        PatternLane.Mid => c.Mid.Curve, PatternLane.Treble => c.Treble.Curve,
        PatternLane.Filter => c.FilterCurve, PatternLane.Tempo => c.Tempo, _ => c.Volume
    };
}

internal sealed record PatternTake(string Name, double From, double To, PatternChange[] Changes, bool Enabled = true)
{
    internal bool Valid(Clip c)
    {
        bool Points(CurvePoint[] points) => points is not null && points.All(p => p is not null &&
            double.IsFinite(p.Value) && p.At >= From && p.At <= To) &&
            points.Zip(points.Skip(1)).All(p => p.First.At <= p.Second.At);
        static bool Loop(VoiceLoop? l) => l is null || l.From >= 0 && l.To - l.From > 0.001 && l.Until >= l.To;
        return !string.IsNullOrWhiteSpace(Name) && From >= 0 && double.IsFinite(To) && To > From &&
            Changes is { Length: > 0 and <= 16 } && Changes.All(d => d is not null && Enum.IsDefined(d.Lane) &&
                (d.Lane == PatternLane.Voices ? (uint)d.Track < c.Tracks.Count && d.Track % 4 != 3 : d.Track == -1) &&
                Points(d.Before) && Points(d.After) && Loop(d.Was) && Loop(d.Now) &&
                (d.Lane != PatternLane.Tempo || d.Before.Concat(d.After).All(p => p.Value > 0)));
    }

    internal bool Toggle(Clip target)
    {
        bool Inside(CurvePoint p) => p.At >= From && p.At <= To;
        if (!Valid(target) || target.PatternTakes is not { } takes || !takes.Contains(this)) return false;
        foreach (var d in Changes)
        {
            if (d.Lane == PatternLane.Tempo && (target.ProtectTempo ||
                new[] { target.FadeIn, target.FadeOut }.Any(f => f?.Tempo is { } g && g.From <= To && g.To >= From))) return false;
            if (!d.CurveOf(target).Points.Where(Inside).SequenceEqual(Enabled ? d.After : d.Before) ||
                d.Track >= 0 && d.Was != d.Now && target.Tracks[d.Track].Loop != (Enabled ? d.Now : d.Was)) return false;
        }
        foreach (var d in Changes)
        {
            var curve = d.CurveOf(target);
            curve.Points.RemoveAll(Inside);
            foreach (var p in Enabled ? d.Before : d.After) curve.Add(p.At, p.Value);
            if (d.Track >= 0 && d.Was != d.Now) target.Tracks[d.Track].Loop = Enabled ? d.Was : d.Now;
        }
        target.PatternTakes = [.. takes.Select(t => t == this ? t with { Enabled = !Enabled } : t)];
        return true;
    }
}

internal sealed partial record AutomationPattern
{
    public PatternEffect Effect { get; init; }
    public AutomationPattern[]? Extra { get; init; }

    private static AutomationPattern Voices(string title, PatternEffect effect, CurvePoint[] line) =>
        new(title, PatternLane.Voices, 16, [line, line, line]) { Effect = effect };

    public static readonly AutomationPattern[] More =
    [
        Voices("Melody Only", PatternEffect.MelodyOnly, [new(0, 1), new(0.65, 0), new(1, 0)]),
        new("Bass Drop", PatternLane.Bass, 16, [[new(0, 1), new(0.15, 0), new(0.74, 0), new(0.75, 1), new(1, 1)]]),
        Voices("Drum Loop", PatternEffect.DrumLoop, [new(0, 1), new(0.1, 0.12), new(0.9, 0.12), new(1, 1)]),
        Voices("Voice Exchange", PatternEffect.Exchange, [new(0, 0), new(0.35, 0), new(0.65, 1), new(1, 1)]),
        Voices("Echo Break", PatternEffect.EchoBreak,
            [new(0, 1), new(0.24, 1), new(0.25, 0.6), new(0.49, 0.6), new(0.5, 0.35), new(0.74, 0.35), new(0.75, 0.15), new(1, 0)]),
        new("Energy Rise", PatternLane.Volume, 16, [[new(0, 0.65), new(1, 1)]])
        {
            Extra = [new("Filter", PatternLane.Filter, 16, [[new(0, -0.8), new(1, 0)]]),
                new("Tempo", PatternLane.Tempo, 16, [[new(0, 1), new(1, 1.06)]])]
        }
    ];

    [JsonIgnore] internal IEnumerable<AutomationPattern> Parts => (Extra ?? []).Prepend(this);

    public static AutomationPattern? CaptureAll(Clip clip, BeatSpan span, int chip)
    {
        var lanes = Enum.GetValues<PatternLane>().Where(l => Targets(clip, l).Any(c => !c.IsEmpty)).ToArray();
        if (lanes.Length == 0) return null;
        var parts = lanes.Select(l => Capture(clip, l, span, chip)).OfType<AutomationPattern>().ToArray();
        return parts.Length != lanes.Length ? null : parts[0] with { Extra = parts[1..] };
    }

    // One edit for all lanes. Voice routing is per chip and skips the fourth,
    // residual track. Roles can be overridden on drivers that share oscillators.
    public void Apply(Clip clip, BeatSpan span, bool reverse, PatternRoute route, bool remember = true,
        bool leaving = false)
    {
        if (route.Strength == 0) return;
        if (Problem(clip, span) is string message) throw new InvalidOperationException(message);
        double from = Math.Max(0, span.Start - 0.005), to = Math.Max(span.End, Math.Min(clip.ArrangedLength, span.End + 0.005));
        double strength = Math.Clamp(route.Strength, 0, 100) / 100d;
        var changes = new List<PatternChange>();
        foreach (var part in Parts)
        {
            var mode = part.Effect == PatternEffect.DrumLoop ? VoiceTransition.DrumsOnly : VoiceTransition.MelodySwap;
            int focus = route.Voice > 0 ? route.Voice - 1 : (VoiceFade.Suggested(clip, mode, span.Start) - 1) % 3;
            foreach (var (index, curve) in Targets(clip, part.Lane).Index())
            {
                bool voices = part.Lane == PatternLane.Voices;
                int voice = index % 3, chip = index / 3;
                int track = voices ? chip * 4 + voice : -1;
                if (voices && route.Chip > 0 && chip != route.Chip - 1) continue;
                if (voices && part.Effect == PatternEffect.Curves && route.Voice > 0 && voice != focus) continue;
                if ((part.Effect is PatternEffect.Exchange or PatternEffect.EchoBreak) && voice != focus) continue;
                if (part.Effect == PatternEffect.MelodyOnly && voice == focus) continue;
                CurvePoint[] Region() => [.. curve.Points.Where(p => p.At >= from && p.At <= to)];
                CurvePoint[] before = Region();
                var was = track >= 0 ? clip.Tracks[track].Loop : null;
                if (track >= 0 && voice == focus && part.Effect is PatternEffect.DrumLoop or PatternEffect.EchoBreak)
                {
                    double duration = part.Effect == PatternEffect.DrumLoop ? Math.Min(0.5, 1d / span.Count) : 0.25;
                    clip.Tracks[track].Loop = new(span.Start, span.At(duration), span.End);
                }
                if (part.Effect != PatternEffect.DrumLoop || voice != focus)
                    Write(curve, part.Lane, span, reverse ^ leaving, part.Lines[voice], strength, from, to);
                changes.Add(new(part.Lane, track, before, Region(), was, track < 0 ? null : clip.Tracks[track].Loop));
            }
        }
        if (remember && changes.Count > 0)
            clip.PatternTakes = [.. clip.PatternTakes ?? [], new(Name, from, to, [.. changes])];
    }
}
