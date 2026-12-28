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
    public static async Task ToFile(Mix mix, StemService stems, string path, Action<string, double>? progress, CancellationToken cancel)
    {
        ClipSound[] sounds = await stems.FinalSounds(mix.Clips, done => progress?.Invoke("Rendering voices", done), cancel);
        MixPlan plan = MixPlan.FromSounds(mix, sounds);
        long frames = (long)Math.Ceiling(plan.Length * Player.SampleRate);
        if (frames == 0)
            throw new InvalidOperationException("The mix is empty.");
        string kind = Path.GetExtension(path).ToLowerInvariant() switch { ".flac" => "FLAC", ".mp3" => "MP3", _ => "WAV" };
        if (kind == "WAV" && frames * FrameBytes > int.MaxValue - 100)
            throw new InvalidOperationException("The mix is too long for a WAV file; FLAC has room for it.");

        string temporary = path + ".tmp";
        try
        {
            await Task.Run(() =>
            {
                using FileStream file = File.Create(temporary);
                string title = Path.GetFileNameWithoutExtension(path);
                using FlacEncoder? flac = kind == "FLAC" ? new FlacEncoder(file, Player.SampleRate, Width, title) : null;
                using Mp3Encoder? mp3 = kind == "MP3" ? new Mp3Encoder(file, Player.SampleRate, title) : null;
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
                        progress?.Invoke("Writing " + kind, (double)at / frames);
                }
                flac?.Finish();
                mp3?.Finish();
            }, cancel);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
