using System.Diagnostics;
using System.Security.Cryptography;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class WaveChecks510
{
    private const int Header = 64;

    public static async Task<Clip> Run(Action<string, bool> check, string folder, Clip source, CancellationToken token)
    {
        // Odd-sized buckets and incomplete groups at three zoom levels, including
        // the most negative sample and unused padding after the last frame.
        const int frames = 17_103;
        var tracks = Samples(12, frames + 1);
        tracks[0][0] = short.MinValue;
        tracks[10][frames - 1] = -32000;
        tracks[11][frames] = short.MaxValue;
        var data = new StemData(tracks, [true, false, true], 10.553, frames);
        string file = Path.Combine(folder, "waves.stems");
        var saved = StemSet.Save(file, data);
        var preview = StemSet.TryOpen(file, displayOnly: true);
        var verified = StemSet.TryOpen(file);
        check("SSX3 saved, preview and verified peaks match the source across tracks and zoom levels",
            preview is { DisplayOnly: true } && verified is { DisplayOnly: false } &&
            Exact(saved, data) && Exact(preview, data) && Exact(verified, data) &&
            verified.Track(10).SequenceEqual(tracks[10].AsSpan(0, frames)));
        bool blocked = false;
        try { if (preview is not null) _ = preview.Track(0); }
        catch (InvalidOperationException) { blocked = true; }
        check("a display-only waveform refuses audio reads", blocked);

        string occupied = Directory.CreateDirectory(Path.Combine(folder, "occupied.stems")).FullName;
        bool failed = false;
        try { StemSet.Save(occupied, data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
        check("failed publication releases the private mapping and preserves the destination directory",
            failed && Directory.Exists(occupied) && !Directory.EnumerateFiles(folder, "occupied.stems.*.tmp").Any());

        byte[] bytes = File.ReadAllBytes(file);
        int pcmEnd = Header + frames * sizeof(short) * tracks.Length;
        string Damaged(int index)
        {
            string path = Path.Combine(folder, $"changed-{index}.stems");
            byte[] copy = [.. bytes];
            copy[index] ^= 1;
            File.WriteAllBytes(path, copy);
            return path;
        }
        string pcm = Damaged(pcmEnd - 1);
        check("the waveform opens independently but a same-length PCM change blocks playback",
            StemSet.TryOpen(pcm, displayOnly: true) is { DisplayOnly: true } && StemSet.TryOpen(pcm) is null);
        string cut = Path.Combine(folder, "incomplete.stems");
        File.WriteAllBytes(cut, bytes.AsSpan(0, bytes.Length - 1));
        string[] broken = [Damaged(12), Damaged(24), Damaged(pcmEnd), Damaged(bytes.Length - 33), Damaged(bytes.Length - 1), cut];
        check("SSX3 rejects a changed header, PCM identity, fine or coarse peak, digest and truncated tail",
            broken.All(path => StemSet.TryOpen(path, displayOnly: true) is null && StemSet.TryOpen(path) is null));

        // Recreate an SSX2 entry with the original header and track digests.
        byte[] legacy = bytes[..pcmEnd];
        "SSX2"u8.CopyTo(legacy);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(legacy.AsSpan(0, 24));
        for (int i = Header; i < pcmEnd; i += frames * sizeof(short))
            hash.AppendData(SHA256.HashData(legacy.AsSpan(i, frames * sizeof(short))));
        hash.GetHashAndReset().CopyTo(legacy, 24);
        string old = Path.Combine(folder, "legacy.stems");
        File.WriteAllBytes(old, legacy);
        check("SSX2 still verifies and rebuilds peaks from audio, without a display-only shortcut",
            StemSet.TryOpen(old, displayOnly: true) is null && StemSet.TryOpen(old) is { } sound && Exact(sound, data));

        var clip = source.Copy();
        clip.Start = 100;
        clip.Length = clip.Out = 0.372;
        using var seed = new StemService(C64Roms.None, Player.SampleRate);
        await seed.Finish([clip], null, token);
        return clip;
    }

    private static short[][] Samples(int count, int frames)
    {
        var random = new Random(510);
        short[][] tracks = [.. Enumerable.Range(0, count).Select(_ => new short[frames])];
        foreach (var track in tracks)
            for (int i = 0; i < frames; i++) track[i] = (short)random.Next(-20000, 20001);
        return tracks;
    }

    private static bool Exact(StemSet sound, StemData data)
    {
        int count = (int)Math.Ceiling(data.Seconds * StemSet.PeaksPerSecond);
        if (sound.TrackCount != data.Tracks.Length || sound.Frames != data.Length ||
            !sound.HasSamples.SequenceEqual(data.HasSamples) || sound.Seconds != data.Seconds)
            return false;
        for (int track = 0; track < sound.TrackCount; track++)
        {
            var peaks = new short[count];
            for (int frame = 0; frame < data.Length; frame++)
            {
                int bin = ((frame + 1) * count - 1) / data.Length;
                int level = Math.Min(short.MaxValue, Math.Abs((int)data.Tracks[track][frame]));
                peaks[bin] = (short)Math.Max(peaks[bin], level);
            }
            if (!peaks.AsSpan().SequenceEqual(sound.Peaks[track])) return false;
            for (int start = -1; start <= count; start += 7)
            {
                int expected = 0;
                for (int end = start; end <= count + 1; end++)
                {
                    if (sound.RangePeak(track, start, end) != expected) return false;
                    if (end >= 0 && end < count) expected = Math.Max(expected, peaks[end]);
                }
            }
        }
        return true;
    }

    // Both renderers are held in StemChecks. Scrolling must still reveal the
    // cached overview, without allowing the player to use unverified samples.
    public static async Task Scroll(Action<string, bool> check, StemService stems, Clip clip, CancellationToken token)
    {
        stems.Keep([clip]);
        stems.Prepare([clip], preview: true);
        stems.InspectTimeline(clip, out var original);
        check("an off-screen clip has no initial waveform", original is null);
        stems.Prioritize(20.1, clip.Start, clip.Start + 1);
        var timer = Stopwatch.StartNew();
        while (original is null && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(10, token);
            stems.InspectTimeline(clip, out original);
        }
        check("scrolling loads a waveform while both audio workers are busy and playback still waits",
            original is { DisplayOnly: true } && original.Peaks[0].Any(p => p > 0) &&
            stems.InspectTimeline(clip, out _).Sound is null && stems.Inspect(clip).Sound is null &&
            stems.Status is { Running: 2, Queued: 4, Ready: 0 });
        stems.Keep([]);
    }

    // CheckRun removes the private profile after this process releases its
    // memory maps. File generation and the warm-up are outside all timings.
    public static int Benchmark()
    {
        const int seconds = 4, frames = seconds * Player.SampleRate;
        var data = new StemData(Samples(4, frames), [false], seconds, frames);
        string[] paths = new string[250];
        long total = 0;
        Console.WriteLine($"SSX3: {seconds} s x 4 tracks at {Player.SampleRate} Hz per tune. Sequential warm opens, " +
            "median of 3 runs. Logical payload sizes, not physical disk reads. Full verification includes waveform.");
        for (int i = 0; i < paths.Length; i++)
        {
            paths[i] = Path.Combine(AppFolders.Data, "wave-benchmark", $"{i}.stems");
            data.Tracks[0][0] = (short)(30000 + i);
            StemSet.Save(paths[i], data);
            total += new FileInfo(paths[i]).Length;
            int count = i + 1;
            if (count is not (10 or 50 or 100 or 250)) continue;
            Measure(paths, 1, true);
            Measure(paths, 1, false);
            var waves = new List<Reading>();
            var full = new List<Reading>();
            for (int pass = 0; pass < 3; pass++)
            {
                if (pass != 1) waves.Add(Measure(paths, count, true));
                full.Add(Measure(paths, count, false));
                if (pass == 1) waves.Add(Measure(paths, count, true));
            }
            long pcm = (long)count * frames * sizeof(short) * 4;
            Reading wave = waves.OrderBy(x => x.Ms).ElementAt(1), audio = full.OrderBy(x => x.Ms).ElementAt(1);
            Console.WriteLine(FormattableString.Invariant(
                $"tunes={count} pcmBytes={pcm} waveBytesWithHeader={total - pcm} fileBytes={total} waveMs={wave.Ms:F2} verifiedMs={audio.Ms:F2} waveAllocated={wave.Bytes} verifiedAllocated={audio.Bytes}"));
        }
        return 0;
    }

    private readonly record struct Reading(double Ms, long Bytes);

    private static Reading Measure(string[] paths, int count, bool displayOnly)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            var sound = StemSet.TryOpen(paths[i], displayOnly);
            if (sound is null || sound.DisplayOnly != displayOnly || sound.RangePeak(0, 0, sound.Peaks[0].Length) != 30000 + i)
                throw new InvalidDataException($"Bad waveform in entry {i}.");
        }
        return new(Stopwatch.GetElapsedTime(start).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - allocated);
    }
}
