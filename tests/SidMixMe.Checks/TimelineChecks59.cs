using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class TimelineChecks59
{
    internal static void Run(Action<string, bool> check)
    {
        Clip Tune(double at, int lane) => new()
        {
            Start = at, Lane = lane, Length = 90, Out = 10, Bpm = 120, File = "example.sid"
        };
        var first = Tune(5, 1);
        var second = Tune(13, 2);
        var last = Tune(23, 0);
        first.SourceId = Guid.NewGuid().ToString("N");
        first.FadeOut = new(8, 10);
        second.FadeIn = new(0, 2);
        second.Volume.Add(3, 0.6);
        var mix = new Mix { Clips = [first, second, last], Markers = [new(14, "Drop", 1, MarkerAnchor.At(second, 1))] };
        foreach (var t in Blend.Transitions(mix)) TransitionReview.Set(mix, t, true);
        var block = new TimelineBlock(mix, [first, second]);
        block.Translate(-8, -4);
        mix.FollowMarkers();
        block.KeepReviews(mix);
        var pairs = Blend.Transitions(mix);
        check("group translation clamps the entire selection and carries only internal approvals",
            first.Start == 0 && second.Start == 8 && first.Lane == 0 && second.Lane == 1 &&
            mix.Markers.Single().At == 9 && TransitionReview.Approved(mix, pairs[0]) &&
            !TransitionReview.Approved(mix, pairs[1]));
        var copies = block.Duplicate(mix);
        check("group copy preserves fades, independent curves and attached markers",
            copies.Length == 2 && copies[0].Start == MixPlan.EndOf(last) && copies[1].Start == copies[0].Start + 8 &&
            copies[0].SourceId is null && copies[0].FadeOut == first.FadeOut && copies[1].FadeIn == second.FadeIn &&
            copies[1].Volume.At(3) == 0.6 && copies[1].Volume != second.Volume && copies[0].Id != first.Id &&
            mix.Markers[1].Anchor?.ClipId == copies[1].Id && mix.Markers[1].At == copies[1].Start + 1 &&
            TransitionReview.Approved(mix, Blend.Transitions(mix)[^1]));
        copies[1].Locked = true;
        double lockedStart = copies[1].Start;
        new TimelineBlock(mix, [second, last]).Remove(mix, true);
        check("close gap shifts the following block only up to the lock",
            mix.Clips.Count == 3 && copies[0].Start == 10 && copies[1].Start == lockedStart && mix.Markers[0].Anchor == null);
        var frozen = new TimelineBlock(mix, copies);
        frozen.Translate(12, 1);
        frozen.Remove(mix, false);
        check("protected selection cannot be accidentally moved or removed", frozen.Protected && mix.Clips.Count == 3 && copies[0].Start == 10);

        var clip = Tune(0, 0);
        clip.Out = 90;
        clip.HotCues = [new(0, 16, "Loop", 2, HotCueKind.Loop)];
        var sid = new SidRecording
        {
            CpuHz = 1000, StartCycle = 0, EndCycle = 90000, Chips = [SidModel.Mos8580],
            Writes = [new() { Cycle = 10750, Register = 4, Value = 0x11 },
                new() { Cycle = 11000, Register = 24, Value = 15 },
                new() { Cycle = 12500, Register = 4, Value = 0x10 }]
        };
        var best = LoopFinder.Find(clip, sid, 16, default);
        check("loop search spans two to thirty-two bars, follows Loop cues and leaves the project alone",
            best.Select(l => l.Bars).Distinct().Order().SequenceEqual([2, 4, 8, 16, 32]) &&
            best[0].Loop.From == 16 && best[0].Reason.Contains("Loop cue") && clip.Loop is null &&
            best.All(l => l.Loop.To - l.Loop.From == 2 * l.Bars && l.Loop.To <= clip.Out));
        clip.In = 8;
        clip.Out = 16;
        var jump = LoopFinder.Find(clip, sid, 8, default);
        check("a change in voice gate and master level reduces a loop's fit",
            jump.Single(l => l.Loop.From == 8 && l.Bars == 2) is { Score: < 70 } seam &&
            seam.Reason.Contains("voices change"));
        clip.Bpm = null;
        check("no invented bars when the beat grid is absent", LoopFinder.Find(clip, sid, 0, default).Length == 0);
    }
}
