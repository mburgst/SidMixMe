using SidMixMe.Files;
using System.Diagnostics;
using SidMixMe;
using SidMixMe.Interop;
using SidMixMe.Mixing;
using SidMixMe.Sid;

// Usage: SidMixMe.Checks [HVSC folder] [ROM folder] [part of a tune's name]
//    or: SidMixMe.Checks --mix             the time line, with tunes made here
//    or: SidMixMe.Checks --gui folder [a.sid b.sid]   the window, with pictures in the folder
//    or: SidMixMe.Checks --time tune.sid   how fast it renders
//    or: SidMixMe.Checks --audio tune.sid  the audio device, starting and stopping
//    or: SidMixMe.Checks --analyse tune.sid ...
//    or: SidMixMe.Checks --wav tune.sid output-folder [seconds]
// The synthetic checks always run; those with real tunes need an HVSC.
const int Rate = 44100;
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
            Within(5, () => player.IsAuditioning);
            var silent = Stopwatch.StartNew();
            for (var play = Stopwatch.StartNew(); play.Elapsed.TotalSeconds < 12; Thread.Sleep(5))
            {
                if (player.TakePeak() > 0) silent.Restart();
                longest = Math.Max(longest, silent.Elapsed.TotalSeconds);
            }
            player.Stop();
            Thread.Sleep(turn % 2 == 0 ? 500 : 13000);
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
if (args is ["--set", ..])
    return GuiChecks.WholeSet(args[1..]);
if (args is ["--shots", ..])
    return GuiChecks.TakeShots(args[1..]);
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
    Check($"  replay equals libsidplayfp ({off} of {reference.Length} samples differ)", off == 0);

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
static double Pitch(short[] samples)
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
    return count * Rate / (last - first);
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
