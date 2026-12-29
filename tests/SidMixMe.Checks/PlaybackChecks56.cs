using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class PlaybackChecks56
{
    private const int Rate = Player.SampleRate;

    private static ClipSound Sound(short level, bool final = true)
    {
        short[][] samples = [new short[Rate], new short[Rate], new short[Rate], new short[Rate]];
        Array.Fill(samples[0], level);
        // The fourth track starts as the sum of all voices. Finish removes
        // the three individual oscillators from it to obtain the residual.
        samples[0].CopyTo(samples[3], 0);
        var live = new LiveStems(samples, [false], 1, Rate);
        Array.Fill(live.Lengths, Rate);
        live.Finish();
        return new ClipSound(new StemSet(live), final, final, 1, null);
    }

    internal static void Run(Action<string, bool> check)
    {
        var mix = new Mix { Clips = [new Clip { Length = 1, Out = 1 }] };
        var positive = Sound(3000, false);
        var negative = Sound(-3000);
        MixPlan draft = MixPlan.Create(mix, _ => positive);
        MixPlan exact = MixPlan.Create(mix, _ => negative);
        var engine = new PlaybackBuffer(512);
        var pcm = new float[1024];
        var loop = new PlaybackLoop(2000, 8000);
        engine.Fill(draft, loop, 20000, pcm);
        float first = pcm[^1];
        engine.Fill(exact, loop, 20512, pcm);
        check("a live-to-final handover crossfades at the next sample without a step or overshoot",
            first > 0.05 && Math.Abs(pcm[0] - first) < 1e-5 && Math.Abs(pcm[^1] + first) < 1e-5
            && pcm.Zip(pcm.Skip(1)).All(p => p.First - p.Second is >= -0.00001f and < 0.002f));
        engine.Reset(true);
        engine.Fill(exact, null, 3000, pcm);
        check("a seek gently opens a fresh renderer without old limiter samples", pcm[0] == 0 && pcm[^1] < -0.05);
        var clipWithGrid = mix.Clips[0];
        clipWithGrid.Bpm = 120;
        clipWithGrid.Analysis = new TuneAnalysis(120, 0, null, 0)
        {
            Sections = new TuneSections([new(0, 0.5, 120, 0, 1, null), new(0.5, 1, 100, 0.5, 1, null)])
        };
        var tempo = MixPlan.Create(mix, _ => positive);
        clipWithGrid.GridByHand = true;
        check("tempo display follows a local change unless the grid was set by hand",
            tempo.BpmAt(0.25) == 120 && tempo.BpmAt(0.75) == 100 && MixPlan.Create(mix, _ => positive).BpmAt(0.75) == 120);
        var priority = new RenderPriority { Position = 100, VisibleFrom = 10, VisibleTo = 60 };
        RenderSlot past = new(20, 32, "past", 1, true), upcoming = new(124, 160, "upcoming", 1, true);
        check("pre-roll following the immediate successor takes priority over an old viewport",
            priority.Of(upcoming, 108).Rank < priority.Of(past, 108).Rank);

        foreach (int count in new[] { 25, 50, 100, 250 })
        {
            // Unsorted clips, different gains, overlapping tails and fractional-sample delays.
            List<Clip> source = [.. Enumerable.Range(0, count).Select(i => new Clip
            {
                Start = i * 0.715137, Length = 1, Out = 1, Bpm = 117.3, Gain = 0.7 + i % 6 * 0.1,
                FadeOut = new BlendMark(0.52, 1, Echo: i % 2 == 0)
            }).Reverse()];
            MixPlan plan = MixPlan.Create(new Mix { Clips = source }, _ => positive);
            var fast = new MixRenderer(Rate);
            var reference = new MixRenderer(Rate) { UseIndex = false };
            var expected = new float[pcm.Length];
            bool same = true, heard = false;
            foreach (int i in new[] { 0, count - 2, count / 2, 1, count - 1, 4 })
            {
                var clip = plan.Clips[i];
                long tail = (long)Math.Ceiling(clip.End * Rate) + 3 * (long)Math.Round(clip.EchoDelay * Rate);
                long begin = (long)Math.Ceiling(clip.Clip.Start * Rate);
                var fragment = new PlaybackLoop(begin + 500, begin + 4800);
                foreach (long at in new[] { begin - 330, begin, begin + 512, tail - 450, tail, tail + 5 })
                {
                    fast.Render(plan, at, pcm);
                    reference.Render(plan, at, expected);
                    same &= expected.AsSpan().SequenceEqual(pcm);
                    heard |= expected.Any(f => Math.Abs(f) > 0.01);
                }
                fragment.Render(fast, plan, fragment.End - 239, pcm);
                fragment.Render(reference, plan, fragment.End - 239, expected);
                same &= expected.AsSpan().SequenceEqual(pcm);
            }
            check($"{count} clips: identical indexed stereo, wrap, seek, echo taps and tails", heard && same && plan.Index is not null);
            int[] ids = [];
            int active = plan.Index!.Active((long)(source[count / 2].Start * Rate), 512, Rate, ref ids);
            check($"{count} clips: only {active} active contributions examined", active is > 0 and <= 6);

            using var process = Process.GetCurrentProcess();
            var ticks = new long[128];
            (double Ms, double Cpu, double P99, long Bytes) Measure(MixRenderer renderer)
            {
                long firstFrame = (long)(source[count / 2].Start * Rate);
                for (int i = 0; i < ticks.Length; i++)
                    renderer.Render(plan, firstFrame + i * 512, pcm);
                process.Refresh();
                var cpu = process.TotalProcessorTime;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < ticks.Length; i++)
                {
                    long before = Stopwatch.GetTimestamp();
                    renderer.Render(plan, firstFrame + i * 512, pcm);
                    ticks[i] = Stopwatch.GetTimestamp() - before;
                }
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long used = GC.GetAllocatedBytesForCurrentThread() - bytes;
                process.Refresh();
                Array.Sort(ticks);
                return (elapsed, (process.TotalProcessorTime - cpu).TotalMilliseconds, ticks[^2] * 1e6 / Stopwatch.Frequency, used);
            }
            var linear = Measure(reference);
            var indexed = Measure(fast);
            check($"{count} clips, 128 x 512 frames linear/indexed: {linear.Ms:F2}/{indexed.Ms:F2} ms, CPU {linear.Cpu:F1}/{indexed.Cpu:F1} ms, p99 {linear.P99:F0}/{indexed.P99:F0} us, allocations {linear.Bytes}/{indexed.Bytes} B",
                indexed.Bytes <= linear.Bytes + 1024);
        }
    }
}
