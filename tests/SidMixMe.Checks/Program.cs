using SidMixMe.Files;
using System.Diagnostics;
using SidMixMe;
using SidMixMe.Mixing;
using SidMixMe.Sid;

// Usage: SidMixMe.Checks [HVSC folder] [ROM folder] [part of a tune's name]
//    or: SidMixMe.Checks --review folder [core mix setlist gui]
//    or: SidMixMe.Checks --mix             the time line, with tunes made here
//    or: SidMixMe.Checks --dj              DJ planning without audio rendering
//    or: SidMixMe.Checks --gui folder [a.sid b.sid]   the window, with pictures in the folder
//    or: SidMixMe.Checks --time tune.sid   how fast it renders
//    or: SidMixMe.Checks --benchmark       synthetic analysis and PCM comparison
//    or: SidMixMe.Checks --analysis-benchmark  individual stages of full analysis
//    or: SidMixMe.Checks --setlist-benchmark  cold analysis through ready playback
//    or: SidMixMe.Checks --range-benchmark     55–60 minute cut after restart
//    or: SidMixMe.Checks --browser-benchmark   large library browser
//    or: SidMixMe.Checks --index-benchmark     compact analysis index and first filter
//    or: SidMixMe.Checks --wave-benchmark      cached waveform and verified audio for 10–250 tunes
//    or: SidMixMe.Checks --startup-benchmark 100000   headless window and HVSC-style metadata
//    or: SidMixMe.Checks --audio tune.sid  the audio device, starting and stopping
//    or: SidMixMe.Checks --analyse tune.sid ...
//    or: SidMixMe.Checks --wav tune.sid output-folder [seconds]
// The synthetic checks always run; those with real tunes need an HVSC.
if (!CheckRun.IsWorker)
    return CheckRun.Start(args);

if (args is ["--review", ..])
    return CheckRun.Review(args);

const int Rate = 44100;
if (args is ["--startup-benchmark", var size] && int.TryParse(size, out int paths) && paths is 10000 or 50000 or 100000)
    return GuiChecks.StartupBenchmark(paths);
if (args is ["--index-benchmark"])
    return IndexChecks59.Benchmark();
if (args is ["--wave-benchmark"])
    return WaveChecks510.Benchmark();
if (args is ["--browser-benchmark"])
    return BrowserChecks512.Benchmark();
if (args is ["--setlist-benchmark"]) return await EngineChecks512.Playable();
if (args is ["--analysis-benchmark"])
    return EngineChecks512.Analysis();
if (args is ["--range-benchmark"])
    return await EngineChecks512.Range();
if (args is ["--range-tail", var elapsed] && long.TryParse(elapsed, out long fullMs))
    return await EngineChecks512.Tail(fullMs);
if (args is ["--benchmark"])
    return await PerformanceChecks.Run();
if (args is ["--wav", ..])
{
    SidRecording tune = SidRecording.Record(File.ReadAllBytes(args[1]), 0, args.Length > 3 ? double.Parse(args[3]) : 20, C64Roms.None);
    Directory.CreateDirectory(args[2]);
    StemData tracks = SidStems.Render(tune, Rate, null, null, null, default);
    for (int chip = 0; chip < tune.Chips.Count; chip++)
    {
        for (int voice = 0; voice < 3; voice++)
            WavFile.Write(Path.Combine(args[2], $"chip{chip + 1}-voice{voice + 1}.wav"), tracks.Tracks[chip * 4 + voice], Rate);
        WavFile.Write(Path.Combine(args[2], $"chip{chip + 1}-rest.wav"), tracks.Tracks[chip * 4 + 3], Rate);
        WavFile.Write(Path.Combine(args[2], $"chip{chip + 1}-original.wav"), tune.Render(chip, 7, Rate), Rate);
        WavFile.Write(Path.Combine(args[2], $"chip{chip + 1}-20-percent-faster.wav"), Change(tune, 1.2, 0).Render(chip, 7, Rate), Rate);
    }
    return 0;
}

if (args is ["--time", ..])
{
    SidRecording source = SidRecording.Record(File.ReadAllBytes(args[1]), 0, 20, C64Roms.None);
    var recording = Stopwatch.StartNew();
    SidRecording.Record(File.ReadAllBytes(args[1]), 0, 60, C64Roms.None);
    Console.WriteLine($"60 s recorded in {recording.Elapsed.TotalSeconds:F2} s");
    source.Render(0, 1, Rate); // Tables are built the first time.
    var one = Stopwatch.StartNew();
    source.Render(0, 1, Rate);
    double single = one.Elapsed.TotalSeconds;
    one.Restart();
    Parallel.For(0, 4, i => source.Render(0, i < 3 ? 1u << i : 7u, Rate));
    Console.WriteLine($"20 s of tune: one track in {single:F2} s, four at once in {one.Elapsed.TotalSeconds:F2} s");
    return 0;
}

if (args is ["--audio", ..])
{
    // Starting again after a stop once hung on Linux.
    using var player = new SidMixMe.Audio.Player();
    byte[] tune = File.ReadAllBytes(args[1]);
    bool Within(double seconds, Func<bool> done)
    {
        var wait = Stopwatch.StartNew();
        while (!done() && wait.Elapsed.TotalSeconds < seconds) Thread.Sleep(5);
        return done();
    }
    int bad = 0;
    // With a number of seconds: plays on and off for that long and looks for silence.
    if (args.Length > 2)
    {
        var all = Stopwatch.StartNew();
        double longest = 0;
        for (int turn = 1; all.Elapsed.TotalSeconds < double.Parse(args[2]); turn++)
        {
            player.Audition(tune, 0, C64Roms.None);
            if (!Within(5, () => player.IsAuditioning))
            {
                Console.WriteLine($"FAIL  turn {turn}: did not start within 5 s");
                return 1;
            }
            var silent = Stopwatch.StartNew();
            for (var play = Stopwatch.StartNew(); play.Elapsed.TotalSeconds < 12; Thread.Sleep(5))
            {
                if (player.TakePeak() > 0) silent.Restart();
                longest = Math.Max(longest, silent.Elapsed.TotalSeconds);
            }
            player.Stop();
            Thread.Sleep(turn % 2 == 0 ? 500 : 13000);
            if (player.IsAuditioning)
            {
                Console.WriteLine($"FAIL  turn {turn}: still playing after the stop interval");
                return 1;
            }
        }
        Console.WriteLine($"{(longest < 5 ? "ok   " : "FAIL ")} longest gap {longest:F2} s, device reopened {player.Reopened} times, underruns {player.Underruns}");
        return longest < 5 ? 0 : 1;
    }
    for (int turn = 1; turn <= 5; turn++)
    {
        // The last time after the device was given back.
        if (turn == 5) Thread.Sleep(SidMixMe.Audio.Player.IdleMilliseconds + 1500);
        player.TakePeak();
        var start = Stopwatch.StartNew();
        player.Audition(tune, 0, C64Roms.None);
        bool plays = Within(5, () => player.IsAuditioning);
        double after = start.Elapsed.TotalSeconds;
        float peak = 0;
        bool sounds = Within(5, () => (peak = Math.Max(peak, player.TakePeak())) > 0.05);
        Thread.Sleep(500);
        player.Stop();
        bool stops = Within(5, () => !player.IsAuditioning);
        if (!(plays && sounds && stops)) bad++;
        Console.WriteLine($"{(plays && sounds && stops ? "ok   " : "FAIL ")} turn {turn}: plays {plays} after {after:F2} s, peak {peak:F2}, stops {stops}, underruns {player.Underruns}, reopened {player.Reopened}");
    }
    return bad == 0 ? 0 : 1;
}

if (args is ["--sample", var sampleFolder])
{
    // For trying a finished package: its program can export this mix.
    MixChecks.Sample(sampleFolder);
    return 0;
}
if (args is ["--package", var samplePath, var wavPath])
    return MixChecks.Package(samplePath, wavPath);
if (args is ["--dj"])
{
    int failed = 0;
    void Verify(string name, bool pass)
    {
        Console.WriteLine($"{(pass ? "ok" : "FAIL")}    {name}");
        if (!pass) failed++;
    }
    DjMixChecks.Run(Verify);
    DjEditorChecks512.Run(Verify);
    return failed == 0 ? 0 : 1;
}
if (args is ["--mix", ..])
    return await MixChecks.Run(args.Length > 1 ? args[1] : null);
if (args is ["--speed", ..])
{
    // How fast voices are rendered, one alone and many side by side.
    SidRecording tune = SidRecording.Record(File.ReadAllBytes(args[1]), 0, 60, C64Roms.None);
    foreach (int threads in new[] { 1, 4, 8, 12, 16 })
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Thread[] all = [.. Enumerable.Range(0, threads).Select(i => new Thread(() => tune.Render(0, i % 4 == 3 ? 7u : 1u << i % 4, 44100)))];
        foreach (Thread thread in all) thread.Start();
        foreach (Thread thread in all) thread.Join();
        Console.WriteLine($"{threads,2} threads: {threads * 60 / clock.Elapsed.TotalSeconds:F0} s of one track each second");
    }
    return 0;
}
if (args is ["--examples", var examplesFolder, var collection])
    return await TestMixes.Examples(examplesFolder, collection);
if (args is ["--testmix", ..])
    return await TestMixes.Run(args[1], args[2], args.Length > 3 ? args[3] : null);
if (args is ["--set", ..])
    return GuiChecks.WholeSet(args[1..]);
if (args is ["--shots", ..])
    return GuiChecks.TakeShots(args[1..]);
if (args is ["--setlist", ..])
    return GuiChecks.RunSetlist(args[1..]);
if (args is ["--gui", ..])
    return GuiChecks.Run(args[1..]);
if (args is ["--analyse", ..])
{
    foreach (string file in args[1..])
    {
        SidRecording recorded = SidRecording.Record(File.ReadAllBytes(file), 0, 60, C64Roms.None);
        TuneAnalysis found = TuneAnalysis.Of(recorded);
        Console.WriteLine($"{Path.GetFileName(file)}: {found.Bpm:F2} BPM, first beat {found.FirstBeat:F3} s, key {found.Key ?? "-"}");
    }
    return 0;
}

string hvsc = args.Length > 0 ? args[0] : @"C:\C64\C64Music";
C64Roms roms = args.Length > 1 ? C64Roms.FromFolder(args[1]) : C64Roms.None;
int failures = 0;
ManagedSidChecks.Run(Check);
if (args is ["--sid"]) return failures == 0 ? 0 : 1;
BrowserChecks.Run(Check);

SidRecording tone = Tone(0x1d45, seconds: 2);
double plain = Pitch(tone.Render(0, 1, Rate));
double faster = Pitch(Change(tone, 1.25, 0).Render(0, 1, Rate));
double higher = Pitch(Change(tone, 1, 3).Render(0, 1, Rate));
Check($"tone {plain:F2} Hz, 25 % faster {faster:F2} Hz", Math.Abs(faster / plain - 1) < 0.001);
Check($"three semitones up {higher:F2} Hz", Math.Abs(higher / plain / Math.Pow(2, 3 / 12.0) - 1) < 0.001);
// Voice 1 is synchronised to voice 3, which is not heard: it must take on its pitch.
// On its own it would sound an octave lower.
SidRecording synced = tone.With(
[
    .. tone.Writes.Where(w => w.Register != 4 && w.Cycle < 100000),
    new SidWrite { Cycle = 100000, Register = 14, Value = 0x00 }, new SidWrite { Cycle = 100001, Register = 15, Value = 0x14 },
    new SidWrite { Cycle = 100002, Register = 0, Value = 0x00 }, new SidWrite { Cycle = 100003, Register = 1, Value = 0x0a },
    new SidWrite { Cycle = 100004, Register = 4, Value = 0x23 }
], tone.EndCycle);
double modulator = 0x1400 * tone.CpuHz / (1 << 24), heard = Pitch(synced.Render(0, 1, Rate));
Check($"hard sync to a muted voice: {heard:F2} Hz, the muted voice has {modulator:F2} Hz", Math.Abs(heard / modulator - 1) < 0.002);
int length = Change(tone, 1.25, 0).Render(0, 1, Rate).Length;
Check($"25 % faster lasts {length} samples, expected {1.6 * Rate:F0}", Math.Abs(length / 1.6 / Rate - 1) < 0.001);

Sounds();

// One of each kind: plain 6581, filter, samples through the volume register, sync and
// ring modulation, 8580, two chips.
string[] tunes =
[
    "MUSICIANS/H/Hubbard_Rob/Commando.sid",
    "MUSICIANS/H/Hubbard_Rob/Monty_on_the_Run.sid",
    "MUSICIANS/H/Hubbard_Rob/Sanxion.sid",
    "MUSICIANS/G/Galway_Martin/Wizball.sid",
    "MUSICIANS/G/Galway_Martin/Arkanoid.sid",
    "MUSICIANS/T/Tel_Jeroen/Cybernoid.sid",
    "MUSICIANS/C/Cadaver/Sleepwalk_2SID.sid"
];
if (Directory.Exists(hvsc))
{
    if (args.Length > 2)
        tunes = tunes.Where(t => t.Contains(args[2], StringComparison.OrdinalIgnoreCase)).ToArray();
    foreach (string tune in tunes)
    {
        string path = Path.Combine(hvsc, tune);
        if (!File.Exists(path)) { Console.WriteLine($"skip  {tune}: not in this HVSC"); continue; }
        try { Tune(tune, File.ReadAllBytes(path)); }
        catch (Exception e) when (e is InvalidDataException) { Check($"{tune}: {e.Message}", false); }
    }
}

Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} failed.");
return failures == 0 ? 0 : 1;

void Tune(string name, byte[] sid)
{
    const double Seconds = 10;
    // Processor time: the wall clock says little while the machine is busy.
    TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
    SidRecording recording = SidRecording.Record(sid, 0, Seconds, roms);
    double record = Spent(ref before);
    double rate = recording.Writes.Length / recording.Seconds;
    Console.WriteLine($"{name}: {recording.Chips.Count} x {recording.Chips[0]}, {rate:F0} writes/s, recorded in {record:F2} s");

    short[] full = recording.Render(0, 7, Rate);
    short[] reference = SidRecording.Reference(sid, 0, full.Length - 8, Rate, roms);
    int off = Enumerable.Range(0, reference.Length).Count(i => full[i] != reference[i]);
    Check($"  replay equals the full SidPlayFpNet player ({off} of {reference.Length} samples differ)", off == 0);

    Spent(ref before);
    StemData stems = SidStems.Render(recording, Rate, null, null, null, default);
    double render = Spent(ref before);
    Console.WriteLine($"  tracks in {render:F2} s of processor time, {stems.Length / stems.Seconds:F1} samples/s");
    int wrong = 0;
    for (int i = 0; i < full.Length; i++)
        if (stems.Tracks[0][i] + stems.Tracks[1][i] + stems.Tracks[2][i] + stems.Tracks[3][i] != full[i]) wrong++;
    Check($"  tracks add up to the original ({wrong} samples differ)", wrong == 0);
    double level = Rms(full.Select(s => (double)s));
    for (int chip = 0; chip < recording.Chips.Count; chip++)
        Console.WriteLine($"  chip {chip + 1}: voices {string.Join(" / ", stems.Tracks[(chip * 4)..(chip * 4 + 3)].Select(v => $"{Level(v):F1}"))} dB, "
            + $"rest {Level(stems.Tracks[chip * 4 + 3]):F1} dB{(stems.HasSamples[chip] ? ", plays samples" : "")}");
    double Level(short[] track) => Db(Rms(track.Select(x => (double)x)) / level);

    SidRecording quick = Change(recording, 1.1, 0);
    double lateness = quick.Writes[^1].Cycle - (quick.StartCycle + (recording.Writes[^1].Cycle - recording.StartCycle) / 1.1);
    Console.WriteLine($"  10 % faster: last write {lateness / recording.CpuHz * 1000:F2} ms late");
}

// Every setting must do something, on the chip it is for, and only there.
void Sounds()
{
    SidRecording busy = Busy(SidModel.Mos6581);
    short[] usual = busy.Render(0, 7, Rate);
    Check("the usual settings sound like none", busy.With(ChipSound.Default).Render(0, 7, Rate).AsSpan().SequenceEqual(usual));
    ChipSound d = ChipSound.Default;
    (string Name, ChipSound Sound, bool On6581, bool On8580)[] all =
    [
        ("6581 curve", d with { Curve6581 = 0.9 }, true, false), ("6581 range", d with { Range6581 = 0.9 }, true, false), ("8580 curve", d with { Curve8580 = 0.9 }, false, true),
        ("2200 pF", d with { Capacitors6581 = FilterCapacitors.Pf2200 }, true, false), ("330 pF", d with { Capacitors6581 = FilterCapacitors.Pf330 }, true, false),
        ("weak combined waveforms", d with { CombinedWaveforms = CombinedWaveforms.Weak }, true, true), ("strong combined waveforms", d with { CombinedWaveforms = CombinedWaveforms.Strong }, true, true),
        ("no converter leakage", d with { DacLeakage = 0 }, true, true), ("samples at average loudness", d with { Offset6581 = 0 }, true, false), ("bass cut", d with { DcBlocker = 1 }, true, true),
        ("no noise", d with { Noise = 0 }, true, true), ("most noise", d with { Noise = 8 }, true, true), ("strong pulse and sawtooth", d with { StrongPulseSaw = true }, true, false),
        ("digi boost", d with { DigiBoost = true }, false, true), ("filter off", d with { FilterOff = true }, true, true),
        ("SIDLite", d with { Engine = SoundEngine.SidLite }, true, true)
    ];
    foreach (SidModel model in new[] { SidModel.Mos6581, SidModel.Mos8580 })
    {
        SidRecording recording = Busy(model);
        double[] plain = [.. recording.Render(0, 7, Rate).Select(s => (double)s)];
        foreach ((string name, ChipSound sound, bool on6581, bool on8580) in all)
        {
            short[] other = recording.With(sound).Render(0, 7, Rate);
            double change = Rms(plain.Zip(other, (a, b) => a - b)) / Rms(plain);
            bool expected = model == SidModel.Mos6581 ? on6581 : on8580;
            Check($"{model}, {name}: {(change == 0 ? "no change" : $"changes {Db(change):F0} dB")}, peak {other.Max(s => Math.Abs((int)s))}", change > 0 == expected);
        }
    }
    // Parallel renders with different 6581 parameters must remain independent.
    SidRecording[] mixed = [busy, busy.With(d with { Range6581 = 0.9 }), busy.With(d with { Capacitors6581 = FilterCapacitors.Pf2200 }), busy];
    short[][] alone = [.. mixed.Select(r => r.Render(0, 7, Rate))], together = new short[mixed.Length * 2][];
    Thread[] threads = [.. Enumerable.Range(0, together.Length).Select(i => new Thread(() => together[i] = mixed[i % mixed.Length].Render(0, 7, Rate)))];
    var clock = System.Diagnostics.Stopwatch.StartNew();
    foreach (Thread thread in threads) thread.Start();
    foreach (Thread thread in threads) thread.Join();
    double turns = clock.Elapsed.TotalSeconds;
    clock.Restart();
    foreach (SidRecording recording in mixed.Concat(mixed)) recording.Render(0, 7, Rate);
    Console.WriteLine($"      in {turns:F2} s taking turns, one after the other {clock.Elapsed.TotalSeconds:F2} s");
    Check("different filters at the same time leave each other alone", Enumerable.Range(0, together.Length).All(i => together[i].AsSpan().SequenceEqual(alone[i % mixed.Length])) && alone[0].AsSpan().SequenceEqual(usual));
    Check("a 6581 tune on the 8580", busy.With(d with { Chip = ChipChoice.Mos8580 }).Render(0, 7, Rate).AsSpan().SequenceEqual(Busy(SidModel.Mos8580).Render(0, 7, Rate)));

    // SIDLite against reSIDfp: the same notes, equally long, about as loud, and voices that add up.
    ChipSound simple = d with { Engine = SoundEngine.SidLite };
    foreach (int frequency in new[] { 0x0400, 0x1d45, 0xb000 })
    {
        SidRecording note = Tone(frequency, 2);
        short[] exact = note.Render(0, 1, Rate), light = note.With(simple).Render(0, 1, Rate);
        double a = Pitch(exact, exact.Length / 2.0), b = Pitch(light, light.Length / 2.0), level = Db(Rms(light.Skip(Rate).Select(s => (double)s)) / Rms(exact.Skip(Rate).Select(s => (double)s)));
        Check($"SIDLite plays {b:F2} Hz where reSIDfp plays {a:F2}, {level:+0.0;-0.0} dB, {light.Length} samples beside {exact.Length}",
            Math.Abs(b / a - 1) < 0.001 && Math.Abs(level) < 4 && Math.Abs(light.Length / 2.0 / Rate - 1) < 0.002);
    }
    StemData stems = SidStems.Render(busy.With(simple), Rate, null, null, null, default);
    short[] whole = busy.With(simple).Render(0, 7, Rate);
    Check("SIDLite's tracks add up to the original", Enumerable.Range(0, stems.Length).All(i => stems.Tracks[0][i] + stems.Tracks[1][i] + stems.Tracks[2][i] + stems.Tracks[3][i] == whole[i]));

    // A sawtooth has overtones far beyond what the samples can hold; SIDLite, which computes no more
    // than the samples, brings some of them back as other tones. That is how it is made.
    foreach (int frequency in new[] { 0x1d45, 0x3a8a, 0xf000 })
    {
        SidRecording saw = Tone(frequency, 2);
        saw = saw.With([.. saw.Writes.Select(w => w.Register == 4 ? w with { Value = 0x21 } : w)], saw.EndCycle);
        double hertz = frequency * saw.CpuHz / (1 << 24);
        double[] alias = [.. new[] { d, simple }.Select(sound => { short[] made = saw.With(sound).Render(0, 1, Rate); return Alias(made, hertz, made.Length / 2.0); })];
        Check($"sawtooth of {hertz:F0} Hz: strongest false tone {alias[0]:F0} dB, with SIDLite {alias[1]:F0} dB", alias[0] < -60);
    }
}

// Three voices, filtered, with combined waveforms and a few samples through the volume register.
static SidRecording Busy(SidModel model)
{
    const double Cpu = 985248;
    SidWrite At(long cycle, int register, int value) => new() { Cycle = cycle, Register = (byte)register, Value = (byte)value };
    return new SidRecording
    {
        Writes = [At(0, 0x18, 0x1f), At(4, 0x16, 0x50), At(8, 0x17, 0xa3),
            At(12, 1, 0x12), At(16, 3, 8), At(20, 6, 0xf0), At(24, 4, 0x61), At(28, 8, 0x1b), At(32, 13, 0xf0), At(36, 11, 0x21), At(40, 15, 0x33), At(44, 17, 4), At(48, 20, 0xf0), At(52, 18, 0x51),
            .. Enumerable.Range(0, 2000).Select(i => At(300000 + i * 125L, 0x18, 0x10 | i * 5 % 16))],
        CpuHz = Cpu, StartCycle = 1000, EndCycle = 1000 + (long)Cpu, Chips = [model]
    };
}

// The strongest line of the spectrum that is no multiple of the tone, against the tone.
static double Alias(short[] samples, double tone, double rate)
{
    const int Size = 1 << 15;
    double Level(double hertz)
    {
        double re = 0, im = 0;
        for (int i = 0; i < Size; i++)
        {
            double phase = 2 * Math.PI * i / Size;
            double window = 0.35875 - 0.48829 * Math.Cos(phase) + 0.14128 * Math.Cos(2 * phase) - 0.01168 * Math.Cos(3 * phase);
            (double sin, double cos) = Math.SinCos(2 * Math.PI * hertz * i / rate);
            (re, im) = (re + samples[Rate / 2 + i] * window * cos, im + samples[Rate / 2 + i] * window * sin);
        }
        return Math.Sqrt(re * re + im * im);
    }
    double strongest = 0;
    // Where overtones above the limit fold back to.
    for (int k = 1; k * tone < rate * 6; k++)
    {
        double folded = Math.Abs(k * tone - Math.Round(k * tone / rate) * rate);
        if (k * tone > rate / 2 && folded < 16000)
            strongest = Math.Max(strongest, Level(folded));
    }
    return Db(strongest / Level(tone));
}

static SidRecording Change(SidRecording source, double tempo, double semitones) =>
    SidArranger.Apply(source, [new Piece(0, source.Seconds, 0)], new TimeMap(tempo, new Curve()), semitones);

static SidRecording Tone(int frequency, double seconds)
{
    const double Cpu = 985248;
    SidWrite At(long cycle, int register, int value) => new() { Cycle = cycle, Register = (byte)register, Value = (byte)value };
    return new SidRecording
    {
        Writes = [At(0, 0x18, 15), At(10, 5, 0), At(20, 6, 0xf0), At(30, 0, frequency & 255), At(40, 1, frequency >> 8), At(50, 4, 0x11),
            .. Enumerable.Range(1, (int)(seconds * 50)).Select(i => At(i * 19705L, 0x18, 15))],
        CpuHz = Cpu, StartCycle = 100, EndCycle = 100 + (long)(seconds * Cpu), Chips = [SidModel.Mos8580]
    };
}

// The frequency between the first and the last rising zero crossing after the attack.
// A crossing counts only after a clear dip, so that ringing at an edge does not.
static double Pitch(short[] samples, double rate = Rate)
{
    double first = 0, last = 0;
    int count = -1;
    double dip = -Rms(samples.Skip(Rate / 2).Select(x => (double)x)) / 2;
    bool dipped = false;
    for (int i = Rate / 2; i < samples.Length; i++)
    {
        dipped |= samples[i] < dip;
        if (!dipped || samples[i - 1] >= 0 || samples[i] < 0) continue;
        dipped = false;
        last = i - 1 + samples[i - 1] / (double)(samples[i - 1] - samples[i]);
        if (++count == 0) first = last;
    }
    return count * rate / (last - first);
}

static double Spent(ref TimeSpan since)
{
    TimeSpan now = Process.GetCurrentProcess().TotalProcessorTime;
    double seconds = (now - since).TotalSeconds;
    since = now;
    return seconds;
}

static double Rms(IEnumerable<double> values) { double[] a = values.ToArray(); double mean = a.Average(); return Math.Sqrt(a.Average(v => (v - mean) * (v - mean))); }
static double Db(double ratio) => 20 * Math.Log10(ratio);

void Check(string what, bool ok)
{
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "ok   " : "FAIL ")} {what}");
}
