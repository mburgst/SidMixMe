using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Render the same block boundaries as a full export. Feed the earlier
/// samples through EQ, echo and limiter so the first selected frame is exact.</summary>
internal readonly record struct ExportWindow(long Start, long End)
{
    public static ExportWindow Of(double length, MixRange? range)
    {
        if (range is not null && range.Within(length) is null)
            throw new InvalidOperationException("The selected time range is outside the mix.");
        long start = (long)Math.Round((range?.From ?? 0) * Player.SampleRate);
        long end = range is not null && range.To < length
            ? (long)Math.Round(range.To * Player.SampleRate) : (long)Math.Ceiling(length * Player.SampleRate);
        if (end <= start) throw new InvalidOperationException("The mix or time range is empty.");
        return new(start, end);
    }

    public Span<float> Read(MixPlan plan, MixRenderer renderer, float[] block, long at)
    {
        int frames = (int)Math.Min(block.Length / 2, End - at);
        Span<float> span = block.AsSpan(0, frames * 2);
        renderer.Render(plan, at, span);
        return span[((int)Math.Clamp(Start - at, 0, frames) * 2)..];
    }
}

public static class MixExport
{
    private const int Width = 24, FrameBytes = 2 * Width / 8;

    public static Task ToFile(Mix mix, StemService stems, string path, Action<string, double>? progress, CancellationToken cancel) =>
        ToFile(mix, stems, path, new AudioExportOptions(), progress, cancel);

    /// <summary>Always wait for final stems. All selected formats consume the same stereo blocks.</summary>
    public static Task ToFile(Mix mix, StemService stems, string path, AudioExportOptions options, Action<string, double>? progress, CancellationToken cancel) =>
        Task.Run(() => Write(mix, stems, path, options, progress, null, cancel), cancel);

    public static Task<(MasterReport Report, MixPlan Plan)> Check(Mix mix, StemService stems, Action<string, double>? progress, CancellationToken cancel, MixRange? range = null) =>
        Task.Run(async () =>
        {
            ClipSound[] sounds = await stems.FinalSounds(mix.Clips, done => progress?.Invoke("Rendering voices", 0.6 * done), cancel).ConfigureAwait(false);
            MixPlan plan = MixPlan.FromSounds(mix, sounds);
            return (MasterCheck.Measure(plan, done => progress?.Invoke("Checking levels", 0.6 + 0.4 * done), cancel, range), plan);
        }, cancel);

    internal static async Task<MasterReport?> Write(Mix mix, StemService stems, string path, AudioExportOptions options,
        Action<string, double>? progress, Action? wait, CancellationToken cancel, AudioExportJob? job = null)
    {
        void Checkpoint()
        {
            cancel.ThrowIfCancellationRequested();
            wait?.Invoke();
        }

        Checkpoint();
        progress?.Invoke("Checking storage", 0);
        if (options.Separate && options.Range is not null)
            throw new InvalidOperationException("Choose the full mix to export separate tunes.");
        using var set = new ExportFiles(path, options, job?.Outputs, job is null ? null : job.Ready);
        if (job is not null) job.VerifyDestination();
        double needed = set.Outputs(set.Main).Sum(p => AudioExportOptions.EstimatedMiB(mix, Path.GetExtension(p), false, options.Range));
        if (set.NeedTracks)
            needed += options.Extensions(Path.GetExtension(path)).Sum(ext =>
                AudioExportOptions.EstimatedMiB(mix, ext, true) - AudioExportOptions.EstimatedMiB(mix, ext, false));
        AudioExportOptions.RequireSpace(needed, AudioExportOptions.AvailableMiB(path));
        var tags = options.Tags ?? new AudioTags(Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(tags.Title)) tags = tags with { Title = Path.GetFileNameWithoutExtension(path) };
        var order = mix.Clips.Select((clip, index) => (clip, index)).OrderBy(t => t.clip.Start).ToArray();
        progress?.Invoke("Rendering voices", 0);
        ClipSound[] sounds = await stems.FinalSounds(mix.Clips, done =>
        {
            Checkpoint();
            progress?.Invoke("Rendering voices", 0.4 * done);
        }, cancel, job is null ? null : job.VerifySources).ConfigureAwait(false);
        var plan = MixPlan.FromSounds(mix, sounds);
        double total = plan.Length + (set.NeedTracks ? order.Sum(t => MixPlan.EndOf(t.clip) - t.clip.Start) : 0);
        if (total <= 0) throw new InvalidOperationException("The mix is empty.");
        double elapsed = 0;
        MasterReport? WritePlan(MixPlan audio, string output, AudioTags metadata, string what)
        {
            Checkpoint();
            var outputs = set.Outputs(output);
            if (outputs.Length == 0) { elapsed += audio.Length; return null; }
            MasterReport? report = null;
            double analysis = 0;
            float gain = 1;
            void Update(string stage, double share)
            {
                Checkpoint();
                progress?.Invoke(stage, 0.4 + 0.59 * (elapsed + share * audio.Length) / total);
            }
            if (options.TargetLufs is double target)
            {
                analysis = 0.4;
                report = MasterCheck.Measure(audio, done => Update("Measuring " + what, done * analysis), cancel, options.Range);
                gain = (float)Math.Pow(10, report.GainDb(target) / 20);
            }
            Encode(audio, outputs, metadata, options.Tags is not null || options.Separate, gain, options.Range,
                share => Update("Writing " + what, analysis + share * (1 - analysis)), Checkpoint);
            elapsed += audio.Length;
            return report;
        }

        var master = WritePlan(plan, set.Main, tags, "mix");
        if (set.NeedTracks)
        {
            for (int i = 0; i < order.Length; i++)
            {
                Checkpoint();
                var (source, index) = order[i];
                Clip single = source.Copy();
                single.Start = 0;
                var track = MixPlan.FromSounds(new Mix { Gain = mix.Gain, Clips = [single] }, [sounds[index]]);
                WritePlan(track, set.Track(i + 1, single.Title), tags with { Title = single.Title, Artist = single.Author },
                    $"tune {i + 1} of {order.Length}");
            }
        }
        progress?.Invoke("Finishing files", 0.99);
        Checkpoint();
        set.Finish(ExportFiles.ChaptersOf(mix, options, plan.Length), tags, cancel);
        progress?.Invoke("Export complete", 1);
        return master;
    }

    private static void Encode(MixPlan plan, string[] paths, AudioTags tags, bool tagWave, float gain, MixRange? range, Action<double> progress, Action checkpoint)
    {
        var window = ExportWindow.Of(plan.Length, range);
        long frames = window.End - window.Start;
        FileStream? Open(string extension)
        {
            string? path = paths.FirstOrDefault(p => Kind(p) == extension);
            return path is null ? null : new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        static string Kind(string p) => Path.GetExtension(p).ToLowerInvariant() switch { ".flac" => "FLAC", ".mp3" => "MP3", _ => "WAV" };
        using var wav = Open("WAV");
        using var lossless = Open("FLAC");
        using var lossy = Open("MP3");
        if (wav is not null)
        {
            if (frames * FrameBytes > int.MaxValue - 100)
                throw new InvalidOperationException("The mix is too long for a WAV file. FLAC has room for it.");
            WavFile.WriteHeader(wav, (int)(frames * FrameBytes), Player.SampleRate, 2, Width);
        }
        using FlacEncoder? flac = lossless is null ? null : new FlacEncoder(lossless, Player.SampleRate, Width, tags);
        using Mp3Encoder? mp3 = lossy is null ? null : new Mp3Encoder(lossy, Player.SampleRate, tags);
        var renderer = new MixRenderer(Player.SampleRate);
        var block = new float[4096 * 2];
        var samples = new int[block.Length];
        var bytes = new byte[block.Length * Width / 8];
        for (long at = 0; at < window.End; at += 4096)
        {
            if (at % (4096 * 4) == 0) progress((double)at / window.End);
            checkpoint();
            Span<float> stereo = window.Read(plan, renderer, block, at);
            int count = stereo.Length;
            if (count == 0) continue;
            if (gain != 1)
                for (int i = 0; i < count; i++) stereo[i] *= gain;
            mp3?.Write(stereo);
            if (wav is null && flac is null) continue;
            const int Full = 1 << (Width - 1);
            for (int i = 0; i < count; i++)
                samples[i] = (int)Math.Clamp(MathF.Round(stereo[i] * Full), -Full, Full - 1);
            flac?.Write(samples.AsSpan(0, count));
            if (wav is null) continue;
            WavFile.Pack(samples.AsSpan(0, count), Width, bytes);
            wav.Write(bytes, 0, count * Width / 8);
        }
        checkpoint();
        flac?.Finish();
        mp3?.Finish();
        if (wav is not null && tagWave) tags.AppendWaveInfo(wav);
    }
}
