using SidMixMe.Audio;
using SidMixMe.Mixing;

internal static class MonitorChecks516
{
    internal static async Task Run(Action<string, bool> check, Mix mix, StemService stems, string output)
    {
        Stereo(check);
        // Keep the original EQ and echo. Only the added sample should drive
        // the limiter on this transition.
        var context = new Mix { Clips = [.. mix.Clips.Select(c => c.Copy())], Gain = 16 };
        foreach (var clip in context.Clips) clip.Gain = 0.02;
        var range = new MixRange(2.5061, 3.7281);
        var pair = await MixExport.Inspect(context, stems, null, default, range);
        var host = context.Clips[0];
        var layer = new Clip
        {
            File = host.File, Song = host.Song, Title = "Insert", Lane = 2,
            Start = 2.85, Length = host.Length, Out = 0.52, Gain = 10,
            Sample = new DjSample(host.Id, 1, 0.4, 0.92)
        };
        layer.Volume.Add(0.1, 1);
        context.Clips.Add(layer);
        var result = await MixExport.Inspect(context, stems, null, default, range);
        check("a third-lane insert reveals a limiter issue absent from the isolated pair",
            pair.Report.ReductionDb < 3 && result.Report.Issues.Any(i =>
                i.Message.StartsWith("Limiter") && i.At >= 2.70 && i.At < 3.4) &&
            result.Plan.Clips[0].Tracks[0].Settings.Volume.At(0.5) < 1e-6 &&
            result.Context(3.21).Contains("Insert (sample)") && result.Context(3.21).Contains("(echo)"));

        await MixExport.ToFile(context, stems, output, null, default);
        var whole = FileChecks.ReadWav(output);
        var slice = result.Capture(range, default);
        var captured = slice.Captured!;
        int first = (int)slice.Range.Start * 2;
        bool identical = true;
        for (int k = 0; k < captured.Length; k++)
            identical &= whole[first + k] == (int)Math.Clamp(MathF.Round(captured[k] * 8388608), -8388608, 8388607);
        check("the transition inspection preserves full-export PCM with EQ, echo, ducking, gain and limiting",
            identical && captured.Length == (slice.Range.End - slice.Range.Start) * 2);
    }

    private static void Stereo(Action<string, bool> check)
    {
        const int rate = Player.SampleRate;
        float[] Signal(bool flip)
        {
            var samples = new float[2 * rate];
            for (int i = 0; i < rate; i++)
            {
                float bass = (float)(0.25 * Math.Sin(Math.Tau * 80 * i / rate));
                samples[2 * i] = bass;
                samples[2 * i + 1] = flip && i >= rate / 4 ? -bass : bass;
            }
            return samples;
        }
        MasterReport Check(float[] input)
        {
            var meter = new MasterCheck();
            for (int i = 0; i < input.Length; i += 512)
                meter.Add(input.AsSpan(i, Math.Min(input.Length - i, 512)), 1);
            return meter.Finish();
        }
        var mono = Signal(false);
        var stereo = Signal(true);
        var report = Check(stereo);
        check("centred bass is safe and inverted bass is located within 50 ms across uneven blocks",
            Check(mono).Issues.Count == 0 && report.Issues.Any(i => i.Message.StartsWith("Phase") && Math.Abs(i.At - 0.25) < 0.05)
            && report.Issues.Any(i => i.Message.StartsWith("Bass cancellation") && Math.Abs(i.At - 0.25) < 0.05));
        Player.FoldMono(stereo);
        check("mono audition preserves centred levels and cancels opposite channels",
            mono.AsSpan(0, rate / 2).SequenceEqual(stereo.AsSpan(0, rate / 2)) && stereo.Skip(rate / 2).All(n => n == 0));
        var pulse = new float[2 * rate];
        pulse[511] = 0.95f;
        var findings = Check(pulse).Issues;
        check("a right-channel impulse at the block edge gives independent peak and click warnings",
            findings.Any(i => i.Message.Contains("peak · right")) &&
            findings.Any(i => i.Message.Contains("click · right") && Math.Abs(i.At - 255d / rate) < 1d / rate));
    }
}
