using SidMixMe.Mixing;

internal static class StudioChecks510
{
    internal static void Run(Action<string, bool> check)
    {
        CurveChecks511.Run(check);
        ResamplerChecks511.Run(check);
        Clip original = new() { Bpm = 120, Length = 20, Out = 20, Tracks = [new(), new(), new(), new()] };
        original.Volume.Points = [new(0, 0), new(10, 1)];
        var touch = new LiveTake(original, PatternLane.Volume, -1, RecordMode.Touch, 1, 8);
        touch.Move(2, 1.2);
        touch.Move(3, 1.4);
        touch.Lift();
        touch.Move(5, 0.1);
        touch.Move(6, 0.1);
        var draft = original.Copy();
        touch.Render(draft, 8, false, false, monitor: true);
        check("Touch can be heard ahead in the monitor without writing ahead in the final curve", draft.Volume.At(7) == 0.1);
        touch.Lift();
        touch.Render(draft, 8, false, false);
        check("Touch preserves the gap and the original automation beyond both strokes",
            Math.Abs(draft.Volume.At(4) - 0.4) < 1e-8 && draft.Volume.At(2) == 1.2 &&
            draft.Volume.At(5) == 0.1 && draft.Volume.At(9) == 0.9 && original.Volume.Points.Count == 2);
        var latch = new LiveTake(original, PatternLane.Voices, 2, RecordMode.Latch, 1, 8);
        latch.Move(2.07, 0.3);
        latch.Lift();
        latch.Move(5.15, 0.7);
        latch.Render(draft, 7, false, false);
        check("Latch holds through releases on the selected oscillator until stop",
            draft.Tracks[2].Volume.At(4) == 0.3 && draft.Tracks[2].Volume.At(7) == 0.7 &&
            draft.Tracks[2].Volume.At(7.5) == 1 && draft.Tracks[1].Volume.IsEmpty);
        var write = new LiveTake(original, PatternLane.Filter, -1, RecordMode.Write, 1, 8);
        write.Move(1, -2);
        write.Move(2.08, 1);
        write.Move(3.12, -1);
        write.Render(draft, 8, true, true);
        check("Write covers the range and snaps and smooths recorded filter movements",
            draft.FilterCurve.At(1) == -1 && draft.FilterCurve.At(2) == 0 &&
            draft.FilterCurve.At(8) == -1 && draft.FilterCurve.At(9) == 0 &&
            draft.FilterCurve.Points.Select(p => p.At).SequenceEqual(new[] { 0.995, 1, 2, 3, 8, 8.005 }));
        foreach (var lane in new[] { PatternLane.Bass, PatternLane.Mid, PatternLane.Treble, PatternLane.Tempo })
        {
            var take = new LiveTake(original, lane, -1, RecordMode.Write, 0, 15);
            for (int i = 0; i < 100; i++) take.Move(i * 0.1, 0);
            take.Render(draft, 15, false, false);
            var curve = LiveTake.Target(draft, lane, -1);
            check($"live {lane} respects bounds and collapses stationary moves",
                curve.At(2) == (lane == PatternLane.Tempo ? 0.5 : 0) && curve.Points.Count <= 4);
        }
    }
}
