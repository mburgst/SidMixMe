namespace SidMixMe.Mixing;

/// <summary>Capture the same ranked takes used for one automatic handover.
/// Replay a take through the normal anchor, highlight and sample checks,
/// without rendering or estimating its score a second time.</summary>
internal sealed class DjReview(string target, DjHeldParts? held = null)
{
    internal sealed record Rated(Clip Left, Clip Right, double Score, double? Cost, string Result,
        int OutBassTrack, int InBassTrack);
    internal string Target => target;
    internal DjHeldParts? Held => held;
    internal bool AudioFailed { get; set; }
    internal List<Rated> Ranked { get; } = [];
    internal Rated? Selected { get; private set; }

    internal static List<DjAlternative> Choices(Mix source, int left, int right, BlendOptions options, DjHeldParts? held = null)
    {
        var review = new DjReview(source.Clips[right].Id, held);
        List<DjAlternative> choices = [];
        for (int i = 0; i == 0 || i < review.Ranked.Count && choices.Count < 3; i++)
        {
            options.Cancel.ThrowIfCancellationRequested();
            var mix = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain, Options = source.Options };
            var a = mix.Clips[left];
            var b = mix.Clips[right];
            if (i > 0) review.Selected = review.Ranked[i];
            string? changed = Blend.Edit(mix, a, b, null, options with { Review = review });
            // A failed guard can turn a handover into a regular fade or reject it.
            if (changed == null || b.FadeIn?.Dj == null || review.Ranked.Count == 0) continue;
            var rating = review.Ranked[i];
            choices.Add(new(mix, a, b, rating));
        }
        return choices;
    }
}

internal enum DjHandle { Start, Length, Release }

/// <summary>Changes are private to one alternative. Preview mutes never enter
/// the draft, its undo step, or a saved project.</summary>
internal sealed partial class DjAlternative
{
    internal Mix Mix { get; }
    internal Clip Left { get; }
    internal Clip Right { get; }
    internal double Score { get; }
    internal double? Cost { get; }
    internal BlendMark Exit => Left.FadeOut!;
    internal BlendMark Entry => Right.FadeIn!;
    internal DjDecision Choice => Entry.Dj!;
    internal int Beats => 4 * (Entry.Automatic?.Bars ?? 4);
    private readonly Clip _a, _b;
    private readonly int _outBass, _inBass;
    private readonly HashSet<(bool Incoming, int Track)> _muted = [];
    internal bool Muted(bool incoming, int track) => _muted.Contains((incoming, track));
    internal bool HasMutes => _muted.Count != 0;
    internal bool Edited => Choice.BassAt != _b.FadeIn!.Dj!.BassAt ||
        Left.Tracks.Where((track, i) => track.Loop != _a.Tracks[i].Loop ||
            !track.Volume.Points.SequenceEqual(_a.Tracks[i].Volume.Points)).Any();

    internal DjAlternative(Mix mix, Clip left, Clip right, DjReview.Rated rating)
    {
        Mix = mix;
        Left = left;
        Right = right;
        Score = rating.Score;
        Cost = rating.Cost;
        (_outBass, _inBass) = (rating.OutBassTrack, rating.InBassTrack);
        _a = left.Copy();
        _b = right.Copy();
    }

    internal void Mute(bool incoming, int index, bool mute)
    {
        if (mute) _muted.Add((incoming, index));
        else _muted.Remove((incoming, index));
    }

    // Contrast the real rendered handovers. A different style can land on
    // precisely the same cues, so only point out a measurable difference.
    internal string Comparison(IReadOnlyList<DjAlternative> alternatives)
    {
        List<string> notes = [];
        double intro = alternatives.Min(c => c.Entry.From);
        if (alternatives.Max(c => c.Entry.From) - intro > 0.1)
            notes.Add(Entry.From - intro > 0.1 ? $"Skips {Entry.From - intro:0.0} s more intro" : "Keeps the most intro");
        if (Entry.Dj is { BreakBeats: > 0 } drop)
            notes.Add($"{drop.BreakBeats}-beat {drop.BreakKind ?? "break"}");
        if (Entry.Dj is { Guide: > 0 } pick && alternatives.Any(c => c.Entry.Dj?.Guide != pick.Guide))
            notes.Add($"Incoming voice {pick.Guide}");
        double outro = alternatives.Max(c => c.Exit.To);
        if (outro - alternatives.Min(c => c.Exit.To) > 0.1)
            notes.Add(outro - Exit.To > 0.1 ? $"Cuts {outro - Exit.To:0.0} s more outro" : "Keeps the most outro");
        if (Cost is double cost && alternatives.Min(c => c.Cost) is double low && alternatives.Max(c => c.Cost) - low > 0.01)
            notes.Add(cost - low < 0.01 ? "Lowest audio penalty" : $"Audio penalty +{cost - low:0.00}");
        if (alternatives.Max(c => c.Beats) - alternatives.Min(c => c.Beats) > 0)
            notes.Add(Beats == alternatives.Max(c => c.Beats) ? "Longest overlap" : "Shorter overlap");
        return string.Join(" · ", notes.Take(2));
    }

    internal Mix Preview()
    {
        // Keep the previous audio loop immutable while the new layer loads.
        Clip a = Left.Copy(), b = Right.Copy();
        foreach (var (incoming, track) in _muted)
            (incoming ? b : a).Tracks[track].Mute = true;
        return new Mix { Gain = Mix.Gain, Options = Mix.Options,
            Clips = [.. Mix.Clips.Select(c => c == Left ? a : c == Right ? b : c)] };
    }

    internal double Position(double time) => (time - Exit.From) / (Exit.To - Exit.From);
    private double Snap(double fraction, bool bars) =>
        Math.Round(fraction * Beats / (bars ? 4 : 1)) * (bars ? 4 : 1) / Beats;

    internal void Bass(double fraction, bool bars = false)
    {
        if (Held(false, -1) || _b.FadeIn!.Dj!.BassAt is not double initial || initial is <= 0 or >= 1) return;
        double edge = (bars ? 4.0 : 1) / Beats;
        double target = Math.Clamp(Snap(fraction, bars), edge, 1 - edge);
        ShiftBass(target);
    }

    private void ShiftBass(double target)
    {
        double initial = _b.FadeIn!.Dj!.BassAt!.Value;
        // Always start from the generated automation. Stretch both sides of
        // the pickup together, including a possible bass return.
        RetimeBass(_a, Left, _outBass, Exit, DjSide.Exit, initial, target, Held(false, _outBass));
        RetimeBass(_b, Right, _inBass, Entry, DjSide.Entry, initial, target, Held(true, _inBass));
        Right.FadeIn = Entry with { Dj = Choice with { BassAt = target } };
    }

    internal void ResetBass()
    {
        if (!Held(false, -1) && _b.FadeIn!.Dj!.BassAt is double swap) ShiftBass(swap);
    }

    internal void ResetLoop(int track)
    {
        if (!Held(false, track)) Left.Tracks[track].Loop = _a.Tracks[track].Loop;
    }

    internal void Adjust(int track, DjHandle handle, double fraction, bool bars = false)
    {
        if (Held(false, track) || Left.Tracks[track].Loop is not { Dj: true } loop) return;
        double at = Exit.From + Snap(fraction, bars) * (Exit.To - Exit.From);
        double beat = (Exit.To - Exit.From) / Beats;
        double length = loop.To - loop.From;
        // A pickup keeps its cycle length. Keep one complete source phrase
        // and at least one beat for repetition before the release.
        double Limit(double low, double high) => Math.Clamp(at, low, Math.Max(low, high));
        Left.Tracks[track].Loop = handle switch
        {
            DjHandle.Start => Move(Limit(Exit.From, loop.Until - beat - length)),
            DjHandle.Length => loop with { To = Limit(loop.From + beat, loop.Until - beat) },
            _ => loop with { Until = Limit(loop.To + beat, Exit.To) }
        };
        VoiceLoop Move(double start) => loop with { From = start, To = start + length };
    }

    internal void Length(int track, int beats)
    {
        if (Left.Tracks[track].Loop is not { Dj: true } loop) return;
        Adjust(track, DjHandle.Length, Position(loop.From) + (double)beats / Beats);
    }

    private static void RetimeBass(Clip original, Clip target, int track, BlendMark mark, DjSide side,
        double before, double after, bool keepVoice)
    {
        double span = mark.To - mark.From;
        Curve Shift(Curve source, bool voice)
        {
            var result = source.Copy();
            if (before == after) return result;
            for (int i = 0; i < result.Points.Count; i++)
            {
                var point = result.Points[i];
                if (voice && point.Dj != side || point.At <= mark.From || point.At >= mark.To) continue;
                double t = (point.At - mark.From) / span;
                double moved = t <= before ? t * after / before :
                    after + (t - before) * (1 - after) / (1 - before);
                result.Points[i] = point with { At = mark.From + span * moved };
            }
            return result;
        }

        target.Bass.Curve = Shift(original.Bass.Curve, false);
        if (!keepVoice) target.Tracks[track].Volume = Shift(original.Tracks[track].Volume, true);
    }
}
