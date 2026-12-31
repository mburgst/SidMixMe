using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class CurveChecks511
{
    internal static void Run(Action<string, bool> check)
    {
        Clip clip = new() { Bpm = 120, Length = 20, Out = 20 };
        clip.Volume.Points = [new(0, 0), new(1, 0.3), new(2, 0.8), new(3, 0.5), new(8, 1)];
        var area = new CurveSelection(0.9, 3.2);
        var moved = area.Transform(clip.Volume, PatternLane.Volume, 0, 20, 1, 0.125, 1, 1, out var selection);
        check("multiple selected nodes move together and leave the surrounding nodes intact",
            moved.Points[0] == clip.Volume.Points[0] && moved.Points[^1] == clip.Volume.Points[^1] &&
            moved.Points[1] == new CurvePoint(2, 0.425) && moved.Points[3] == new CurvePoint(4, 0.625) &&
            selection.Count(moved) == 3 && area.Count(clip.Volume) == 3);
        var scaled = area.Transform(clip.Volume, PatternLane.Volume, 0, 20, 0, 0, 0.5, 2, out _);
        check("horizontal and vertical scale operate around the group's centre and nominal value",
            scaled.Points[1] == new CurvePoint(1.5, 0.6) && scaled.Points[3] == new CurvePoint(2.5, 1) &&
            clip.Volume.Points[1] == new CurvePoint(1, 0.3));
        var limited = area.Transform(clip.Volume, PatternLane.Volume, 0, 20, 10, 4, 1, 1, out var span);
        check("a group cannot cross neighbours or exceed lane limits",
            limited.Points[3].At < 8 && Math.Abs(limited.Points[3].At - limited.Points[1].At - 2) < 1e-8 &&
            limited.Points[2].Value == 2 && span.Count(limited) == 3);
        var off = new Curve { Points = [new(0, 1), new(1.07, 0.5), new(2.06, 1), new(3.12, 0.5), new(5, 1)] };
        var heard = area.Process(clip, off, true, true);
        check("A/B processing is reversible and combines smoothing with beat snapping",
            heard.Points.SequenceEqual(new CurvePoint[] { new(0, 1), new(1, 0.5), new(2, 0.75), new(3, 0.5), new(5, 1) }) &&
            area.Process(clip, off, false, false) == off && off.Points[2].At == 2.06);

        Clip pass = clip.Copy();
        var punch = new LiveTake(clip, PatternLane.Volume, -1, RecordMode.Write, 1.5, 2.5);
        punch.Move(1.5, 0.3);
        punch.Move(2, 0.9);
        punch.Render(pass, 2.5, false, false);
        check("punch-in and punch-out replace only the chosen passage",
            Math.Abs(pass.Volume.At(1.25) - clip.Volume.At(1.25)) < 1e-8 &&
            Math.Abs(pass.Volume.At(2.75) - clip.Volume.At(2.75)) < 1e-8 &&
            pass.Volume.At(2) == 0.9 && clip.Volume.At(2) == 0.8);
        var sharp = clip.Copy();
        sharp.Volume.Add(1.499, 0.25);
        sharp.Volume.Add(2.501, 1.25);
        var ramp = new LiveTake(sharp, PatternLane.Volume, -1, RecordMode.Write, 1.5, 2.5);
        for (int i = 0; i <= 100; i++) ramp.Move(1.5 + i * 0.01, i * 0.01);
        ramp.Render(pass, 2.5, false, false);
        check("a straight ramp uses only its endpoints and retains neighbouring transients 1 ms away",
            pass.Volume.At(1.499) == 0.25 && pass.Volume.At(2.501) == 1.25 &&
            pass.Volume.At(2) == 0.5 && new CurveSelection(1.5, 2.5).Count(pass.Volume) == 2);
        foreach (var mode in Enum.GetValues<RecordMode>())
        {
            var a = new LiveTake(clip, PatternLane.Volume, -1, mode, 1, 8);
            var b = new LiveTake(clip, PatternLane.Volume, -1, mode, 1, 8);
            var draft = clip.Copy();
            bool equal = true;
            for (int i = 0; i < 80; i++)
            {
                double at = i == 79 ? 8 : 1 + i * 0.08;
                a.Move(at, i % 5 < 3 ? 0.5 : 1);
                b.Move(at, i % 5 < 3 ? 0.5 : 1);
                if (i % 19 == 17) { a.Lift(); b.Lift(); }
                a.Render(draft, 8, false, false, true);
                var scratch = clip.Copy();
                b.Render(scratch, 8, false, false, true);
                equal &= draft.Volume.Points.SequenceEqual(scratch.Volume.Points);
            }
            check($"incremental {mode} matches a fresh render through releases and held values", equal);
        }
        Dense(check);
    }

    private static void Dense(Action<string, bool> check)
    {
        var dense = new Curve();
        var sparse = new Curve();
        // Piecewise linear ramps with exact binary knot times and values.
        // The small curve is an independent oracle for the 10,000-node lane.
        for (int i = 0; i < 10_000; ++i)
        {
            double at = i / 4096.0;
            double v = i >= 9216 ? 1 : 1 - Math.Abs(1024 - i % 2048) / 2048d;
            dense.Add(at, v);
            if (i % 1024 == 0 || i == 9999) sparse.Add(at, v);
        }
        TimeMap fast = new(1, dense), simple = new(1, sparse);
        bool match = true;
        for (int i = 0; i < 20_000; i++)
        {
            double at = (i * 9341 % 24_000 - 800) / 8192.0;
            double heard = fast.ToHeard(at);
            match &= dense.At(at) == sparse.At(at) && fast.TempoAt(at) == simple.TempoAt(at) &&
                Math.Abs(simple.ToHeard(at) - heard) < 1e-8 && Math.Abs(fast.ToArranged(heard) - at) < 1e-8;
        }
        check("10,000 automation points preserve curve values and reversible timing through seeks", match);
        var duplicate = new Curve();
        duplicate.Add(1, 1);
        duplicate.Add(1, 0.2);
        duplicate.Add(2, 0.8);
        bool latest = duplicate.At(1) == 0.2;
        duplicate.Points.RemoveAt(1);
        check("the cursor honours equal timestamps and invalidates after an edit",
            latest && duplicate.At(1) == 1 && duplicate.At(1.5) == 0.9);

        const int rate = Player.SampleRate, block = 512;
        short[][] samples = [.. Enumerable.Range(0, 4).Select(_ => new short[3 * rate])];
        for (int i = 0; i < samples[0].Length; ++i) samples[0][i] = samples[3][i] = (short)(i % 1024 - 512);
        var l = new LiveStems(samples, [false], 3, rate);
        Array.Fill(l.Lengths, 3 * rate);
        l.Finish();
        var sound = new ClipSound(new StemSet(l), false, true, 1, null);
        MixPlan Create(Curve curve) => MixPlan.Create(new Mix
        {
            Clips = [new Clip { Length = 3, Out = 3, Volume = curve }]
        }, _ => sound);
        var full = Create(dense);
        var reduced = Create(sparse);
        var player = new PlaybackBuffer(block);
        var baseline = new PlaybackBuffer(block);
        float[] actual = new float[block * 2], expected = new float[block * 2];
        bool equal = true, audible = false;
        for (int i = 0; i < 300; ++i)
        {
            PlaybackLoop? loop = i > 239 ? new(1000, 10000) : null;
            long pos = i == 180 ? 15000 : i * block;
            player.Fill(full, loop, pos, actual);
            baseline.Fill(reduced, loop, pos, expected);
            equal &= actual.AsSpan().SequenceEqual(expected);
            audible |= actual[block] != 0;
        }
        check("10,000 points produce sample-identical stereo through playback, seek and loop", equal && audible);
        long[] times = new long[240];
        long begin = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < times.Length; i++)
        {
            long tick = Stopwatch.GetTimestamp();
            player.Fill(full, null, i * block, actual);
            times[i] = Stopwatch.GetTimestamp() - tick;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - begin;
        Array.Sort(times);
        double p99 = times[(int)Math.Ceiling(times.Length * 0.99) - 1] * 1e6 / Stopwatch.Frequency;
        check($"10,000 points, {times.Length} × {block} frames, p99 {p99:F1} us, allocations {allocated} B",
            allocated <= 1024);
    }
}
