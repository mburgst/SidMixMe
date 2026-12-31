using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

// Kept source-compatible with 0.5.7 for side-by-side measurements. CheckRun gives
// each invocation an empty cache and owns all generated files.
internal static class PerformanceChecks
{
    internal static async Task<int> Run()
    {
        byte[] sid = MixChecks.Tune(beat: true, frames: 25);
        string file = Path.Combine(AppFolders.Data, "pulse.sid"), tone = Path.Combine(AppFolders.Data, "tone.sid");
        File.WriteAllBytes(file, sid);
        File.WriteAllBytes(tone, MixChecks.Tune(beat: false));
        using var process = Process.GetCurrentProcess();
        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        var watch = Stopwatch.StartNew();
        var source = SidRecording.Record(sid, 1, 120, C64Roms.None);
        double recordingMs = watch.Elapsed.TotalMilliseconds;
        var cpu = process.TotalProcessorTime;
        long allocated = GC.GetTotalAllocatedBytes(true);
        var timer = Stopwatch.StartNew();
        var grid = TuneAnalysis.Of(source);
        long gridMs = timer.ElapsedMilliseconds;
        var analysis = grid.Measure(source, default);
        long analysisMs = timer.ElapsedMilliseconds;
        long analysisBytes = GC.GetTotalAllocatedBytes(true) - allocated;
        double analysisCpu = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        process.Refresh();
        long analysisPeak = process.PeakWorkingSet64;
        var mix = new Mix { Clips = [
            new Clip { File = file, Song = 1, Length = 14, Out = 13, Speed = 1.04, Filter = -0.22,
                Mid = new Band { Gain = 1.15 }, Volume = new Curve { Points = [new(0, 0.78), new(13, 1.12)] } },
            new Clip { File = tone, Song = 1, Length = 10, Start = 10, Out = 9, FadeIn = new BlendMark(0, 2) }
        ] };
        string wav = Path.Combine(AppFolders.Data, "comparison.wav");
        cpu = process.TotalProcessorTime;
        allocated = GC.GetTotalAllocatedBytes(true);
        timer.Restart();
        await MixExport.ToFile(mix, stems, wav, null, default);
        long exportMs = timer.ElapsedMilliseconds;
        double exportCpu = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        long exportBytes = GC.GetTotalAllocatedBytes(true) - allocated;
        process.Refresh();
        long peakBytes = process.PeakWorkingSet64;
        int[] pcm = FileChecks.ReadWav(wav);
        // Profile individual kernels only after the cold end-to-end comparison.
        watch.Restart();
        var arranged = SidArranger.Apply(source, [new Piece(0, 6, 0)], new TimeMap(1.05, new Curve()), 1);
        double arrangementMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var voices = SidStems.Render(arranged, Player.SampleRate, null, null, null, default);
        double emulationMs = watch.Elapsed.TotalMilliseconds;
        var samples = new float[1024];
        double Read(double step)
        {
            watch.Restart();
            for (int i = 0; i < 256; i++)
                Interpolator.Read(voices.Tracks[0], i * 512 + 64.25, step, samples);
            return watch.Elapsed.TotalMilliseconds;
        }
        double resampleMs = Read(1.04), grainMs = Read(1.0);
        var effects = new ClipEffects(Player.SampleRate);
        var eq = new EffectSettings(0.9, 1.15, 1, -0.22);
        watch.Restart();
        for (int i = 0; i < 512; i++) effects.Process(samples, eq, eq, true);
        double effectsMs = watch.Elapsed.TotalMilliseconds;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            recordingMs, arrangementMs, emulationMs, resampleMs, grainMs, effectsMs, exportBytes,
            processors = Environment.ProcessorCount, gridMs, analysisMs, analysisCpu, analysisBytes, analysisPeak,
            analysis.Bpm, analysis.FirstBeat, analysis.Loudness, analysis.Peak, exportMs, exportCpu, peakBytes,
            samples = pcm.Length, pcmSha256 = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(pcm.AsSpan())))
        }));
        return analysis.Loudness is not null && pcm.Any(sample => sample != 0) ? 0 : 1;
    }
}
