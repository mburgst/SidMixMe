using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

public static class MixExport
{
    private const int Width = 24, FrameBytes = 2 * Width / 8;

    public static Task ToFile(Mix mix, StemService stems, string path, Action<string, double>? progress, CancellationToken cancel) =>
        ToFile(mix, stems, path, new AudioExportOptions(), progress, cancel);

    /// <summary>Always wait for final stems. All selected formats consume the same stereo blocks.</summary>
    public static Task ToFile(Mix mix, StemService stems, string path, AudioExportOptions options, Action<string, double>? progress, CancellationToken cancel) =>
        Task.Run(() => Write(mix, stems, path, options, progress, null, cancel), cancel);

    public static Task<(MasterReport Report, MixPlan Plan)> Check(Mix mix, StemService stems, Action<string, double>? progress, CancellationToken cancel) =>
        Task.Run(async () =>
        {
            ClipSound[] sounds = await stems.FinalSounds(mix.Clips, done => progress?.Invoke("Rendering voices", 0.6 * done), cancel).ConfigureAwait(false);
            MixPlan plan = MixPlan.FromSounds(mix, sounds);
            return (MasterCheck.Measure(plan, done => progress?.Invoke("Checking levels", 0.6 + 0.4 * done), cancel), plan);
        }, cancel);

    internal static async Task<MasterReport?> Write(Mix mix, StemService stems, string path, AudioExportOptions options,
        Action<string, double>? progress, Action? wait, CancellationToken cancel)
    {
        void Checkpoint()
        {
            cancel.ThrowIfCancellationRequested();
            wait?.Invoke();
        }

        Checkpoint();
        progress?.Invoke("Checking storage", 0);
        AudioExportOptions.RequireSpace(options.TotalMiB(mix, Path.GetExtension(path)), AudioExportOptions.AvailableMiB(path));
        using var set = new ExportFiles(path, options);
        var tags = options.Tags ?? new AudioTags(Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(tags.Title)) tags = tags with { Title = Path.GetFileNameWithoutExtension(path) };
        var order = mix.Clips.Select((clip, index) => (clip, index)).OrderBy(t => t.clip.Start).ToArray();
        progress?.Invoke("Rendering voices", 0);
        ClipSound[] sounds = await stems.FinalSounds(mix.Clips, done =>
        {
            Checkpoint();
            progress?.Invoke("Rendering voices", 0.4 * done);
        }, cancel).ConfigureAwait(false);
        var plan = MixPlan.FromSounds(mix, sounds);
        double total = plan.Length + (options.Separate ? order.Sum(t => MixPlan.EndOf(t.clip) - t.clip.Start) : 0);
        if (total <= 0) throw new InvalidOperationException("The mix is empty.");
        double elapsed = 0;
        MasterReport? WritePlan(MixPlan audio, string output, AudioTags metadata, string what)
        {
            Checkpoint();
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
                report = MasterCheck.Measure(audio, done => Update("Measuring " + what, done * analysis), cancel);
                gain = (float)Math.Pow(10, report.GainDb(target) / 20);
            }
            Encode(audio, set.Outputs(output), metadata, options.Tags is not null || options.Separate, gain,
                share => Update("Writing " + what, analysis + share * (1 - analysis)), Checkpoint);
            elapsed += audio.Length;
            return report;
        }

        var master = WritePlan(plan, set.Main, tags, "mix");
        if (options.Separate)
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
        set.Finish(order.Select(t => t.clip).ToArray(), tags, cancel);
        progress?.Invoke("Export complete", 1);
        return master;
    }

    private static void Encode(MixPlan plan, string[] paths, AudioTags tags, bool tagWave, float gain, Action<double> progress, Action checkpoint)
    {
        long frames = (long)Math.Ceiling(plan.Length * Player.SampleRate);
        if (frames <= 0) throw new InvalidOperationException("The mix is empty.");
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
        for (long at = 0; at < frames; at += 4096)
        {
            if (at % (4096 * 4) == 0) progress((double)at / frames);
            checkpoint();
            int count = (int)Math.Min(4096, frames - at) * 2;
            renderer.Render(plan, at, block.AsSpan(0, count));
            if (gain != 1)
                for (int i = 0; i < count; i++) block[i] *= gain;
            mp3?.Write(block.AsSpan(0, count));
            if (wav is null && flac is null) continue;
            const int Full = 1 << (Width - 1);
            for (int i = 0; i < count; i++)
                samples[i] = (int)Math.Clamp(MathF.Round(block[i] * Full), -Full, Full - 1);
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
