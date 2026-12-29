using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

public static class MixExport
{
    private const int Width = 24, FrameBytes = 2 * Width / 8;

    /// <summary>
    /// Writes the whole mix in stereo, as FLAC or MP3 when the file is called so and as
    /// WAV otherwise. WAV and FLAC have 24 bits: volume curves, equaliser and overlaps
    /// make more of the chips' 16. Waits for the exact renderings first, so the file never
    /// holds the stretched preview.
    /// </summary>
    public static Task ToFile(Mix mix, StemService stems, string path, Action<string, double>? progress, CancellationToken cancel) =>
        ToFile(mix, stems, path, new AudioExportOptions(), progress, cancel);

    public static async Task ToFile(Mix mix, StemService stems, string path, AudioExportOptions options, Action<string, double>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var set = new ExportFiles(path, options);
        ClipSound[] sounds = await stems.FinalSounds(mix.Clips, done => progress?.Invoke("Rendering voices", 0.4 * done), cancel).ConfigureAwait(false);
        MixPlan plan = MixPlan.FromSounds(mix, sounds);
        var tags = options.Tags ?? new AudioTags(Path.GetFileNameWithoutExtension(path));
        if (string.IsNullOrWhiteSpace(tags.Title)) tags = tags with { Title = Path.GetFileNameWithoutExtension(path) };
        var order = mix.Clips.Select((clip, index) => (clip, index)).OrderBy(t => t.clip.Start).ToArray();
        double total = plan.Length + (options.Separate ? order.Sum(t => MixPlan.EndOf(t.clip) - t.clip.Start) : 0);
        double elapsed = 0;
        async Task Write(MixPlan audio, string output, AudioTags metadata, string what)
        {
            await Encode(audio, output, metadata, options.Tags is not null || options.Separate,
                share => progress?.Invoke(what, 0.4 + 0.6 * (elapsed + share * audio.Length) / total), cancel).ConfigureAwait(false);
            elapsed += audio.Length;
        }
        await Write(plan, set.Main, tags, "Writing mix").ConfigureAwait(false);
        if (options.Separate)
        {
            for (int i = 0; i < order.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var (source, index) = order[i];
                Clip single = source.Copy();
                single.Start = 0;
                var track = MixPlan.FromSounds(new Mix { Gain = mix.Gain, Clips = [single] }, [sounds[index]]);
                await Write(track, set.Track(i + 1, single.Title), tags with { Title = single.Title, Artist = single.Author },
                    $"Writing tune {i + 1} of {order.Length}").ConfigureAwait(false);
            }
        }
        set.Finish(order.Select(t => t.clip).ToArray(), tags, cancel);
        progress?.Invoke("Export complete", 1);
    }

    private static Task Encode(MixPlan plan, string path, AudioTags tags, bool tagWave, Action<double> progress, CancellationToken cancel)
    {
        long frames = (long)Math.Ceiling(plan.Length * Player.SampleRate);
        if (frames == 0)
            throw new InvalidOperationException("The mix is empty.");
        string kind = Path.GetExtension(path).ToLowerInvariant() switch { ".flac" => "FLAC", ".mp3" => "MP3", _ => "WAV" };
        if (kind == "WAV" && frames * FrameBytes > int.MaxValue - 100)
            throw new InvalidOperationException("The mix is too long for a WAV file; FLAC has room for it.");

        return Task.Run(() =>
            {
                using FileStream file = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using FlacEncoder? flac = kind == "FLAC" ? new FlacEncoder(file, Player.SampleRate, Width, tags) : null;
                using Mp3Encoder? mp3 = kind == "MP3" ? new Mp3Encoder(file, Player.SampleRate, tags) : null;
                if (kind == "WAV")
                    WavFile.WriteHeader(file, (int)(frames * FrameBytes), Player.SampleRate, 2, Width);
                var renderer = new MixRenderer(Player.SampleRate);
                var block = new float[4096 * 2];
                var samples = new int[block.Length];
                var bytes = new byte[block.Length * Width / 8];
                for (long at = 0; at < frames; at += 4096)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(4096, frames - at) * 2;
                    renderer.Render(plan, at, block.AsSpan(0, count));
                    const int Full = 1 << (Width - 1);
                    for (int i = 0; i < count; i++)
                        samples[i] = (int)Math.Clamp(MathF.Round(block[i] * Full), -Full, Full - 1);
                    if (mp3 is not null)
                        mp3.Write(block.AsSpan(0, count));
                    else if (flac is not null)
                        flac.Write(samples.AsSpan(0, count));
                    else
                    {
                        WavFile.Pack(samples.AsSpan(0, count), Width, bytes);
                        file.Write(bytes, 0, count * Width / 8);
                    }
                    if (at % (4096 * 50) == 0)
                        progress((double)at / frames);
                }
                flac?.Finish();
                mp3?.Finish();
                if (kind == "WAV" && tagWave) tags.AppendWaveInfo(file);
            }, cancel);
    }
}
