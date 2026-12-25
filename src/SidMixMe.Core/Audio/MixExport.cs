using System.Runtime.InteropServices;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

public static class MixExport
{
    /// <summary>
    /// Writes the whole mix in 16-bit stereo, as FLAC or MP3 when the file is called so
    /// and as WAV otherwise. Waits for the exact renderings first, so the file never
    /// holds the stretched preview.
    /// </summary>
    public static async Task ToFile(Mix mix, StemService stems, string path, Action<string, double>? progress, CancellationToken cancel)
    {
        await stems.Finish(mix.Clips, done => progress?.Invoke("Rendering voices", done), cancel);
        MixPlan plan = MixPlan.Create(mix, stems);
        long frames = (long)Math.Ceiling(plan.Length * Player.SampleRate);
        if (frames == 0)
            throw new InvalidOperationException("The mix is empty.");
        string kind = Path.GetExtension(path).ToLowerInvariant() switch { ".flac" => "FLAC", ".mp3" => "MP3", _ => "WAV" };
        if (kind == "WAV" && frames * 4 > int.MaxValue - 100)
            throw new InvalidOperationException("The mix is too long for a WAV file; FLAC has room for it.");

        string temporary = path + ".tmp";
        try
        {
            await Task.Run(() =>
            {
                using FileStream file = File.Create(temporary);
                string title = Path.GetFileNameWithoutExtension(path);
                using FlacEncoder? flac = kind == "FLAC" ? new FlacEncoder(file, Player.SampleRate, title) : null;
                using Mp3Encoder? mp3 = kind == "MP3" ? new Mp3Encoder(file, Player.SampleRate, title) : null;
                if (kind == "WAV")
                    WavFile.WriteHeader(file, (int)(frames * 4), Player.SampleRate, 2);
                var renderer = new MixRenderer(Player.SampleRate);
                var block = new float[4096 * 2];
                var samples = new short[block.Length];
                for (long at = 0; at < frames; at += 4096)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = (int)Math.Min(4096, frames - at) * 2;
                    renderer.Render(plan, at, block.AsSpan(0, count));
                    for (int i = 0; i < count; i++)
                        samples[i] = (short)Math.Clamp(MathF.Round(block[i] * 32768), short.MinValue, short.MaxValue);
                    if (flac is not null)
                        flac.Write(samples.AsSpan(0, count));
                    else if (mp3 is not null)
                        mp3.Write(samples.AsSpan(0, count));
                    else
                        file.Write(MemoryMarshal.AsBytes(samples.AsSpan(0, count)));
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
