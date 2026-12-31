using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class AudioChecks
{
    public static void Run(Action<string, bool> check, string folder)
    {
        EffectChecks511.Run(check);
        const int rate = Player.SampleRate;
        // A constant input exposes dips in the overlap of two stretching windows.
        // Neither the start nor the trim lines up with a block of the audio device.
        short[][] tracks = [.. Enumerable.Range(0, 4).Select(_ => new short[rate * 2])];
        for (int i = 0; i < tracks.Length; i++)
            Array.Fill(tracks[i], (short)(i == 3 ? 6144 : 2048));
        var live = new LiveStems(tracks, [false], 2, rate);
        // Check a partial render without relying on the GUI polling it before the
        // final mapping is ready. The slowest voice bounds every track's preview.
        var preview = new StemSet(live);
        live.Advance([rate, rate, rate / 2, rate]);
        int ready = preview.Track(0).Length;
        check("the preview only exposes the complete part of every track",
            ready > 0 && ready <= rate / 2 && Enumerable.Range(0, 4).All(i => preview.Track(i).Length == ready)
            && preview.Track(3)[^1] == 0 && tracks[3][rate] == 6144);
        live.Advance([rate, rate, rate, rate]);
        check("the preview grows before completion without changing the first samples",
            preview.Track(0).Length > ready && preview.Track(0).Length <= rate
            && preview.Track(3)[0] == 0 && preview.Track(3)[^1] == 0);
        Array.Fill(live.Lengths, tracks[0].Length);
        StemData data = live.Finish();
        var clip = new Clip { Length = 2, In = 0.07, Out = 2, Speed = 1.19, Start = 0.013 };
        var sound = new ClipSound(preview, false, false, 1, null);
        var plan = MixPlan.Create(new Mix { Clips = [clip] }, _ => sound);
        var renderer = new MixRenderer(rate);
        var block = new float[2 * 509];
        float error = 0;
        for (int frame = 0; frame < rate; frame += block.Length / 2)
        {
            renderer.Render(plan, frame, block);
            if (frame > rate / 10)
                foreach (float sample in block)
                    error = Math.Max(error, Math.Abs(sample - 6144f / 32768));
        }
        check($"stretched preview with offset and trim: level varies by {error:E1}", error < 1e-5f);
        Playhead(check, sound);
        DeviceChecks.Run(check, plan);
        LoopSeamChecks.Run(check, folder);

        string path = Path.Combine(folder, "broken.stems");
        File.WriteAllBytes(path, new byte[32]);
        check("a truncated cache entry is ignored", StemSet.TryOpen(path) is null);
        try
        {
            File.WriteAllBytes(path, []);
            check("an empty cache entry is ignored", StemSet.TryOpen(path) is null);
            var repaired = StemSet.Save(path, data);
            check("a broken cache entry can be replaced immediately", repaired.Track(0).SequenceEqual(tracks[0]));
        }
        catch (IOException) { check("a broken cache entry can be replaced immediately", false); }

        StemChecks.Run(check, folder).GetAwaiter().GetResult();
    }

    private static void Playhead(Action<string, bool> check, ClipSound sound)
    {
        var first = new Clip { Bpm = 100, Speed = 1.2, In = 0.25, Start = 0.2, Length = 2, Out = 1.5 };
        first.Tempo.Add(0.25, 1);
        first.Tempo.Add(1.25, 1.5);
        first.Volume.Add(0.25, 1);
        first.Volume.Add(1.25, 0);
        var second = new Clip { Bpm = 94, Start = 0.2, Length = 2, Out = 2, Gain = 0.5 };
        var mix = new Mix { Clips = [first, second] };
        var plan = MixPlan.Create(mix, _ => sound);
        var time = new TimeMap(first.Speed, first.Tempo);
        double At(double position) => first.Start + time.ToHeard(position) - time.ToHeard(first.In);

        check("tempo at the playhead follows a trimmed ramp and the louder side of a fade",
            Math.Abs((plan.BpmAt(At(0.5)) ?? 0) - 135) < 1e-8 && plan.BpmAt(At(1)) == 94);
        check("no tempo in a gap or beyond the end", plan.BpmAt(0) is null && plan.BpmAt(plan.Length) is null);
        first.Tracks = [.. Enumerable.Range(0, 4).Select(_ => new Track { Mute = true })];
        check("silent voices do not set the tempo", MixPlan.Create(mix, _ => sound).BpmAt(At(0.5)) == 94);
        second.Bpm = null;
        check("no tempo when no audible tune has a beat", MixPlan.Create(mix, _ => sound).BpmAt(At(0.5)) is null);
    }
}
