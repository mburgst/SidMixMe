using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

/// <summary>Exercise the player's loop in sample frames without opening an audio device.</summary>
internal static class PlaybackLoopChecks
{
    private const int Start = 4333, Count = 2357, End = Start + Count;

    public static void Run(Action<string, bool> check)
    {
        var loop = new PlaybackLoop(Start, End);
        bool monotonic = true;
        long clock = Start + (1L << 22) * Count;
        for (int i = 0; i < Count * 4; i++)
        {
            long heard = loop.At(clock + i);
            monotonic &= heard >= Start && heard < End;
            monotonic &= loop.At(clock + i + 1) == (heard == End - 1 ? Start : heard + 1);
        }
        check("a 64-bit device clock advances one sample at a time and wraps only at the exclusive end",
            monotonic && loop.At(Start) == Start && loop.At(clock) == Start && loop.At(clock - 1) == End - 1);

        MixPlan plan = Ramp();
        var renderer = new MixRenderer(Player.SampleRate);
        bool Refused(PlaybackLoop range, int frame, int samples)
        {
            try { range.Render(renderer, plan, frame, new float[samples]); }
            catch (ArgumentException) { return true; }
            return false;
        }
        check("incomplete stereo frames, empty ranges and frames before the loop are refused",
            Refused(loop, Start, 3) && Refused(new PlaybackLoop(Start, Start), Start, 2) && Refused(loop, Start - 1, 2));
        var plain = new float[Count * 2];
        renderer.Render(plan, Start, plain);
        // A single call spans several complete loops. The player's real buffers
        // split the same signal a frame either side of the wrap and within a fade.
        var whole = new float[Count * 2 * 3];
        loop.Render(renderer, plan, Start, whole);
        var split = new float[whole.Length];
        int[] chunks = [512, 512, 512, 512, Count - 2048 - 1, 1, 1, 17, 509, Count + 27];
        for (int at = 0, index = 0; at < split.Length / 2; index++)
        {
            int frames = Math.Min(chunks[index % chunks.Length], split.Length / 2 - at);
            loop.Render(renderer, plan, clock + at, split.AsSpan(2 * at, 2 * frames));
            at += frames;
        }
        check("splitting a loop into irregular stereo buffers preserves every sample",
            Same(split, whole) && Same(whole.AsSpan(0, Count * 2), whole.AsSpan(Count * 4)));
        const int fade = Player.SampleRate / 250;
        bool smooth = true;
        for (int channel = 0; channel < 2; channel++)
        {
            float Level(int i) => Math.Abs(whole[i * 2 + channel]);
            smooth &= Level(0) == 0 && Level(Count - 1) == 0 && Level(fade) > 0.02 && Level(Count - 1 - fade) > 0.02;
            for (int i = 1; i <= fade; i++)
                smooth &= Level(i) > Level(i - 1) && Level(Count - 1 - i) > Level(Count - i);
        }
        check("both channels fade monotonically to zero and back without changing the middle",
            smooth && whole[fade * 2] * whole[fade * 2 + 1] < 0
            && Same(whole.AsSpan(fade * 2, (Count - 2 * fade) * 2), plain.AsSpan(fade * 2, (Count - 2 * fade) * 2)));

        // Jump into a different loop, then leave it and play through its former end.
        var second = new PlaybackLoop(Start + 161, End + 345);
        var jump = new float[512 * 2];
        loop.Render(renderer, plan, End - 1, jump);
        check("a one-frame tail followed by a wrap has no stale samples",
            Same(jump, whole.AsSpan(2 * (Count - 1), jump.Length)));
        second.Render(renderer, plan, second.End - 83, jump);
        var expected = new float[jump.Length];
        second.Render(new MixRenderer(Player.SampleRate), plan, second.End - 83, expected);
        check("switching loop bounds does not carry audio across the jump", Same(jump, expected));
        renderer.Render(plan, second.End - 83, jump);
        new MixRenderer(Player.SampleRate).Render(plan, second.End - 83, expected);
        check("leaving the loop restores continuous playback across the former edge",
            Same(jump, expected) && Math.Abs(jump[83 * 2]) > 0.02);
    }

    private static bool Same(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; i++)
            if (!(Math.Abs(a[i] - b[i]) < 1e-6f))
                return false;
        return true;
    }

    // Two chips of opposite polarity. A ramp detects a skipped or repeated frame.
    // Its flat ends expose a click if the loop jumps without first reaching zero.
    internal static MixPlan Ramp()
    {
        short[][] tracks = [.. Enumerable.Range(0, 8).Select(_ => new short[Player.SampleRate])];
        for (int i = 0; i < tracks[0].Length; i++)
        {
            int value = Math.Clamp((i - Start - Count / 2) * 4, -3000, 3000);
            tracks[3][i] = (short)value;
            tracks[7][i] = (short)-value;
        }
        var live = new LiveStems(tracks, [true, true], 1, Player.SampleRate);
        Array.Fill(live.Lengths, tracks[0].Length);
        live.Finish();
        var sound = new ClipSound(new StemSet(live), false, false, 1, null);
        return MixPlan.Create(new Mix { Clips = [new Clip { Length = 1, Out = 1 }] }, _ => sound);
    }
}
