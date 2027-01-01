using SidMixMe.Files;
using SidMixMe.Mixing;
using System.Runtime.InteropServices;

namespace SidMixMe.Audio;

/// <summary>Render the same block boundaries as a full export. Feed the earlier
/// samples through EQ, echo and limiter so the first selected frame is exact.</summary>
internal readonly record struct ExportWindow(long Start, long End)
{
    public const int Block = 4096;

    // Interpolation gains depend on block size. Always finish the same DSP block as
    // a full export, cutting only after mixing. Include the limiter lookahead.
    public long RenderEnd(double length) =>
        Math.Min((long)Math.Ceiling(length * Player.SampleRate), (End + Block - 1) / Block * Block);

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
        int frames = (int)Math.Min(block.Length / 2, RenderEnd(plan.Length) - at);
        Span<float> span = block.AsSpan(0, frames * 2);
        int first = (int)Math.Clamp(Start - at, 0, frames) * 2;
        int end = (int)Math.Min(frames, End - at) * 2;
        renderer.Render(plan, at, span, first, end);
        return span[first..end];
    }
}

public static partial class MixExport
{
    private const int Width = 24, FrameBytes = 2 * Width / 8;

    internal static Clip[] Required(Mix mix, MixRange? range)
    {
        if (range is null) return [.. mix.Clips];
        double length = AutoMix.Duration(mix.Clips);
        long end = ExportWindow.Of(length, range).RenderEnd(length) + Limiter.Delay;
        bool BeforeEnd(Clip c) => Math.Ceiling(c.Start * Player.SampleRate) < end;
        // A later insert can change the host's envelope before the insert starts.
        var hosts = mix.Clips.Where(c => c.Sample is null && BeforeEnd(c)).Select(c => c.Id).ToHashSet();
        return [.. mix.Clips.Where(c => BeforeEnd(c) || Ducks(c, hosts))];
    }

    private static bool Ducks(Clip c, HashSet<string> hosts) =>
        c.Sample is { Layer: false, HostVoice: >= 1 and <= 9 } link && hosts.Contains(link.HostId);

    // Keep every insert that constructs the remaining hosts' envelopes,
    // including ones whose own audio ended before the checkpoint.
    private static void SelectAfter(Clip[] required, bool solo, long start, Span<bool> selected)
    {
        bool Audible(Clip c) => !c.Mute && (!solo || c.Solo);
        HashSet<string> hosts = [];
        for (int i = 0; i < required.Length; i++)
        {
            Clip clip = required[i];
            selected[i] = Audible(clip) && (start == 0 || MixPlan.LastFrameExclusive(clip) > start);
            if (selected[i] && clip.Sample is null) hosts.Add(clip.Id);
        }
        if (start == 0) return;
        for (int i = 0; i < required.Length; i++)
            if (Audible(required[i]) && Ducks(required[i], hosts)) selected[i] = true;
    }

    private static async Task<(MixPlan Plan, ClipSound[] Sounds, Dictionary<string, string> Sources, ExportReuse Reuse)> Prepare(
        Mix mix, StemService stems, MixRange? range, Action<double> progress, CancellationToken cancel,
        AudioExportJob? job = null, bool excerptOnly = false)
    {
        var required = Required(mix, range);
        Dictionary<string, string> identities = [];
        ExportReuse? reuse = null;
        bool[]? Select(string?[] arranged)
        {
            // Hash the unmodified clips for both full and sparse renders. The plan
            // applies voice replacement later, after the tracks have been opened.
            bool solo = mix.Clips.Any(c => c.Solo);
            bool Audible(Clip c) => !c.Mute && (!solo || c.Solo);
            reuse = new ExportReuse(stems, mix.Gain,
                [.. required.Index().Where(p => Audible(p.Item)).Select(p => (p.Item, arranged[p.Index]))], identities);
            if (!excerptOnly || range is null) return null;
            long start = reuse.Pin(ExportWindow.Of(AutoMix.Duration(mix.Clips), range).Start);
            if (start == 0) return null;
            bool[] selected = new bool[required.Length];
            SelectAfter(required, solo, start, selected);
            return selected;
        }
        ClipSound[] sounds = await stems.FinalSounds(required, progress, cancel, current =>
        {
            if (job is not null && required.Any(c => c.Md5 is not null &&
                !string.Equals(c.Md5, current[c.File], StringComparison.OrdinalIgnoreCase)))
                throw new IOException("A SID changed after the project check. Repair the project or restore the original SID.");
            job?.VerifySources(current);
            identities = current;
        }, Select).ConfigureAwait(false);
        // Keep the full project length and global solo rules even if no SID plays in this range.
        int index = 0;
        var plan = MixPlan.Create(mix, c => index < required.Length && c == required[index]
            ? sounds[index++] : new ClipSound(null, true, true, 1, null));
        return (plan, sounds, identities, reuse ?? new ExportReuse(stems, plan, identities));
    }

    public static Task ToFile(Mix mix, StemService stems, string path, Action<string, double>? progress, CancellationToken cancel) =>
        ToFile(mix, stems, path, new AudioExportOptions(), progress, cancel);

    /// <summary>Always wait for final stems. All selected formats consume the same stereo blocks.</summary>
    public static Task ToFile(Mix mix, StemService stems, string path, AudioExportOptions options, Action<string, double>? progress, CancellationToken cancel) =>
        Task.Run(() => Write(mix, stems, path, options, progress, null, cancel), cancel);

    public static async Task<(MasterReport Report, MixPlan Plan)> Check(Mix mix, StemService stems, Action<string, double>? progress, CancellationToken cancel, MixRange? range = null)
    {
        var result = await Inspect(mix, stems, progress, cancel, range).ConfigureAwait(false);
        return (result.Report, result.Plan);
    }

    internal static Task<MixInspection> Inspect(Mix mix, StemService stems, Action<string, double>? progress, CancellationToken cancel, MixRange? range = null) =>
        Task.Run(async () =>
        {
            var (plan, _, _, reuse) = await Prepare(mix, stems, range, done => progress?.Invoke("Rendering voices", 0.6 * done), cancel).ConfigureAwait(false);
            var report = reuse.Measure(plan, range, done => progress?.Invoke("Checking levels", 0.6 + 0.4 * done), cancel);
            return new MixInspection(plan, report, reuse);
        }, cancel);

    internal static async Task<MasterReport?> Write(Mix mix, StemService stems, string path, AudioExportOptions options,
        Action<string, double>? progress, Action? wait, CancellationToken cancel, AudioExportJob? job = null)
    {
        using var exporting = stems.Budget.Exporting();
        long nextYield = 0;
        void Checkpoint()
        {
            cancel.ThrowIfCancellationRequested();
            wait?.Invoke();
            stems.Budget.YieldForPlayback(cancel, ref nextYield);
        }

        Checkpoint();
        progress?.Invoke("Checking storage", 0);
        ExportReview.ValidateFormat(mix, path, options);
        using var set = new ExportFiles(path, options, job?.Outputs, job is null ? null : job.Ready, Checkpoint);
        job?.VerifyDestination(set.Original);
        double needed = set.Outputs(set.Main).Sum(p => AudioExportOptions.EstimatedMiB(mix, Path.GetExtension(p), false, options.Range));
        if (set.NeedTracks)
            needed += options.Extensions(Path.GetExtension(path)).Sum(ext =>
                AudioExportOptions.EstimatedMiB(mix, ext, true) - AudioExportOptions.EstimatedMiB(mix, ext, false));
        AudioExportOptions.RequireSpace(needed, AudioExportOptions.AvailableMiB(path));
        var tags = options.Tags ?? new AudioTags(Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(tags.Title)) tags = tags with { Title = Path.GetFileNameWithoutExtension(path) };
        var order = mix.Clips.Select((clip, index) => (clip, index)).OrderBy(t => t.clip.Start).ToArray();
        progress?.Invoke("Rendering voices", 0);
        var (plan, sounds, sources, reuse) = await Prepare(mix, stems, options.Range, done =>
        {
            Checkpoint();
            progress?.Invoke("Rendering voices", 0.4 * done);
        }, cancel, job, excerptOnly: !set.NeedTracks).ConfigureAwait(false);
        double total = plan.Length + (set.NeedTracks ? order.Sum(t => MixPlan.EndOf(t.clip) - t.clip.Start) : 0);
        if (total <= 0) throw new InvalidOperationException("The mix is empty.");
        double elapsed = 0;
        string identity = job?.RecoveryIdentity(stems.MachineId) ?? "";
        bool waveOnly = options.PackedRecovery(Path.GetExtension(path));
        double reserve = job?.Prefix is { } prefix && string.Equals(Path.GetPathRoot(prefix), Path.GetPathRoot(path),
            StringComparison.OrdinalIgnoreCase) ? needed : 0;
        MasterReport? WritePlan(MixPlan audio, string output, AudioTags metadata, string what, int part)
        {
            Checkpoint();
            var outputs = set.Outputs(output);
            bool reportMaster = options.Report && part == 0;
            if (outputs.Length == 0 && !reportMaster) { elapsed += audio.Length; return null; }
            MasterReport? report = null;
            // A standalone tune uses a fresh timeline origin and its own meter.
            // Its report remains reusable across mix variants and application restarts.
            var memo = part == 0 ? reuse : options.TargetLufs.HasValue ? new ExportReuse(stems, audio, sources) : null;
            double analysis = 0;
            float gain = 1;
            void Update(string stage, double share)
            {
                Checkpoint();
                progress?.Invoke(stage, 0.4 + 0.59 * (elapsed + share * audio.Length) / total);
            }
            if (options.TargetLufs.HasValue || reportMaster)
            {
                analysis = 0.4;
                void Measuring(double done) => Update("Measuring " + what, done * analysis);
                report = memo!.Measure(audio, options.Range, Measuring, cancel, checkpoints: part == 0);
                if (options.TargetLufs is double target) gain = (float)Math.Pow(10, report.GainDb(target) / 20);
            }
            if (outputs.Length == 0) { elapsed += audio.Length; return report; }
            var window = ExportWindow.Of(audio.Length, options.Range);
            using var recovery = ExportResume.Open(job?.Prefix, part, identity, window, gain, waveOnly, reserve, Checkpoint);
            if (job?.Prefix is not null && recovery is null) job.RecoveryLimited = true;
            if (recovery is { Next: > 0 })
            {
                job!.Reused(recovery.Next - window.Start);
                Update("Restoring " + what, analysis);
            }
            var lengths = Encode(audio, outputs, metadata, options.Tags is not null || options.Separate, gain, window,
                share => Update("Writing " + what, analysis + share * (1 - analysis)), Checkpoint, part == 0 ? memo : null, recovery);
            if (job is not null && recovery is { Disabled: true }) job.RecoveryLimited = true;
            Update("Verifying " + what, 1);
            foreach (var (index, file) in outputs.Index())
            {
                Checkpoint();
                AudioIntegrity.Verify(file, window.End - window.Start, lengths[index], Checkpoint);
            }
            elapsed += audio.Length;
            return report;
        }

        var master = WritePlan(plan, set.Main, tags, "mix", 0);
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
                    $"tune {i + 1} of {order.Length}", i + 1);
            }
        }
        progress?.Invoke("Finishing files", 0.99);
        Checkpoint();
        set.Finish(ExportFiles.ChaptersOf(mix, options, plan.Length), tags, cancel, wait,
            options.Report ? new ExportReport(master!, options.TargetLufs, ExportWindow.Of(plan.Length, options.Range)) : null);
        progress?.Invoke("Export complete", 1);
        return master;
    }

    private static long[] Encode(MixPlan plan, string[] paths, AudioTags tags, bool tagWave, float gain, ExportWindow window, Action<double> progress,
        Action checkpoint, ExportReuse? reuse, ExportResume? recovery)
    {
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
            if (frames > (int.MaxValue - 100) / FrameBytes)
                throw new InvalidOperationException("The mix is too long for a WAV file. FLAC has room for it.");
            WavFile.WriteHeader(wav, (int)(frames * FrameBytes), Player.SampleRate, 2, Width);
        }
        using FlacEncoder? flac = lossless is null ? null : new FlacEncoder(lossless, Player.SampleRate, Width, tags);
        using Mp3Encoder? mp3 = lossy is null ? null : new Mp3Encoder(lossy, Player.SampleRate, tags);
        var renderer = recovery?.Renderer ?? new MixRenderer(Player.SampleRate);
        var block = new float[ExportWindow.Block * 2];
        var samples = new int[block.Length];
        var bytes = new byte[block.Length * Width / 8];
        void Consume(Span<float> stereo)
        {
            int count = stereo.Length;
            mp3?.Write(stereo);
            if (wav is null && flac is null) return;
            const int Full = 1 << (Width - 1);
            for (int i = 0; i < count; i++)
                samples[i] = (int)Math.Clamp(MathF.Round(stereo[i] * Full), -Full, Full - 1);
            flac?.Write(samples.AsSpan(0, count));
            if (wav is null) return;
            WavFile.Pack(samples.AsSpan(0, count), Width, bytes);
            wav.Write(bytes, 0, count * Width / 8);
        }

        long begin;
        if (recovery is { Next: > 0 })
        {
            // A new codec needs the prefix to rebuild its own bitstream state.
            // Preserve the original encoder call boundaries even for a range.
            begin = recovery.Next;
            for (long at = window.Start; at < begin;)
            {
                checkpoint();
                int n = (int)Math.Min(begin - at, ExportWindow.Block - at % ExportWindow.Block);
                if (recovery.Packed)
                {
                    recovery.Read(bytes.AsSpan(0, n * FrameBytes));
                    wav!.Write(bytes, 0, n * FrameBytes);
                }
                else
                {
                    Span<float> stereo = block.AsSpan(0, n * 2);
                    recovery.Read(MemoryMarshal.AsBytes(stereo));
                    Consume(stereo);
                }
                at += n;
                if (at % (ExportWindow.Block * 16) == 0) progress((double)(at - window.Start) / frames);
            }
        }
        else begin = reuse?.Resume(window.Start, ref renderer) ?? 0;
        long origin = Math.Min(begin, window.Start);
        for (long at = begin; at < window.End; at += ExportWindow.Block)
        {
            if ((at - begin) % (ExportWindow.Block * 4) == 0) progress((double)(at - origin) / (window.End - origin));
            checkpoint();
            reuse?.Remember(at, window.Start, renderer);
            Span<float> stereo = window.Read(plan, renderer, block, at);
            int count = stereo.Length;
            if (count == 0) continue;
            if (gain != 1)
                for (int i = 0; i < count; i++) stereo[i] *= gain;
            Consume(stereo);
            if (recovery is not null)
                recovery.Append(recovery.Packed ? bytes.AsSpan(0, count * Width / 8) : MemoryMarshal.AsBytes(stereo),
                    Math.Min(at + ExportWindow.Block, window.End), renderer);
        }
        checkpoint();
        flac?.Finish();
        mp3?.Finish();
        if (wav is not null && tagWave) tags.AppendWaveInfo(wav);
        return [.. paths.Select(path => Kind(path) switch
        {
            "FLAC" => lossless!.Length,
            "MP3" => lossy!.Length,
            _ => wav!.Length
        })];
    }
}
