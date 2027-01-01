using SidMixMe.Audio;
using SidMixMe;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static partial class DeviceChecks
{
    private static void PlaybackUnderLoad(Action<string, bool> check, MixPlan plan)
    {
        var meter = new PlaybackEvents();
        meter.Observe(2900, 100, 10);
        check("background work backs off before the output is half empty",
            meter.Pressure(10) == 1 && meter.Pressure(1600) == 0);
        meter.Observe(900, 100, 2000);
        check("a critical buffer recovers in stages", meter.Pressure(2000) == 2 &&
            meter.Pressure(2600) == 1 && meter.Pressure(3600) == 0);
        for (int i = 1; i <= 160; i++)
            meter.Record(i, new(i, (uint)i * 441), 1, i, PlaybackSource.Timeline, "Out", 0, 100, null);
        var recent = meter.Snapshot();
        check("gap history bounds memory and uses frame deltas", recent.Length == PlaybackEvents.Capacity &&
            recent[0].Frame == 160 && recent[^1].Frame == 33 && recent.All(g => g.Milliseconds == 10));

        // Use the real producer, analysis pool and WAV export. Pace the two
        // fake devices independently and force a known hole on only one.
        string sid = Path.Combine(AppFolders.Data, "load518.sid");
        string wav = Path.ChangeExtension(sid, "wav");
        File.WriteAllBytes(sid, MixChecks.Tune(beat: true));
        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        var mix = new Mix { Clips = [new Clip { File = sid, Length = 2, Out = 2 }] };
        long tick = 0;
        var speakers = new SimulatedDevice { Available = true, Headset = true };
        var headphones = new SimulatedDevice { Available = true, Headset = true };
        using var main = new Player(speakers, milliseconds: () => Interlocked.Read(ref tick)) { Plan = plan };
        using var cue = new Player(headphones, main, () => Interlocked.Read(ref tick));
        stems.Budget.Follow(main, cue);
        main.ConfigureOutput("speakers", 100);
        cue.ConfigureOutput("usb", 100);
        main.Play(0);
        cue.PlayLoop(0.1, 0.6, plan);
        const int lead = Player.SampleRate / 10;
        bool started = Wait(() => speakers.Starts == 1 && headphones.Starts == 1 &&
            speakers.Queued >= lead && headphones.Queued >= lead);
        check("both outputs prime for the concurrent export test", started);
        if (!started) return;

        using var running = new ManualResetEventSlim();
        using var comparing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        // Let the comparison prepare its stems before occupying a worker.
        // Even a single-core runner must be able to reach this barrier.
        var draft = new Mix { Clips = [mix.Clips[0].Copy()], Gain = 1.0519 };
        var take = new MixExport.Passage(draft, new(1, 1.5));
        var inspection = MixExport.InspectTogether([take, take], stems, (stage, _) =>
        {
            if (stage != "Preparing common audio") return;
            comparing.Set();
            release.Wait(limit.Token);
        }, limit.Token);
        bool prefix = comparing.Wait(30000);
        var input = new short[Player.SampleRate];
        Array.Fill(input, (short)1024);
        int blocks = 0;
        var analysis = Task.Run(() => RenderPool.Run(1, stems.Budget, limit.Token, _ =>
        {
            int n = Interlocked.Increment(ref blocks);
            LoudnessMeter.Measure([input], 1, limit.Token);
            running.Set();
            release.Wait(limit.Token);
            return n == 1;
        }, analysis: true));
        var output = MixExport.ToFile(mix, stems, wav, (_, _) =>
        {
            // Synchronise the fault injection even on very fast machines.
            release.Wait(limit.Token);
        }, limit.Token);
        try
        {
            bool concurrent = prefix && running.Wait(15000) && Wait(() => stems.Budget.Exports > 0);
            headphones.Read(headphones.Queued + 441);
            bool arrived = Wait(() => cue.Underruns == 1);
            var events = cue.Events.Snapshot();
            check("headphone underrun reports 10 ms and concurrent analysis and export independently",
                concurrent && arrived && events is [{ Frames: 441, Analysis: 1, Exports: 1,
                    Source: PlaybackSource.Preview, Target: 100 }] && stems.RenderThreads == 1 &&
                main.Events.Snapshot().Length == 0 && !main.BufferLow && cue.BufferLow);
        }
        finally { release.Set(); }
        check("critical cue pressure pauses DJ rendering, export and queued analysis together",
            Wait(() => stems.Budget.Waiting == 2 && stems.Budget.Analysing == 0) &&
            Volatile.Read(ref blocks) == 1 && !inspection.IsCompleted && !output.IsCompleted && !analysis.IsCompleted);
        bool stable = true;
        bool reduced = false;
        for (int i = 1; i <= 24; i++)
        {
            // Advance the hold clock separately from the sample clock.
            Interlocked.Add(ref tick, 150);
            if (i == 9) reduced = stems.Budget.Pressure == 1;
            if (!stable) continue;
            speakers.Read(441);
            headphones.Read(441);
            stable = Wait(() => main.Clock.Frame == i * 441 && speakers.Queued >= lead && headphones.Queued >= lead);
        }
        Task.WhenAll(output, analysis, inspection).GetAwaiter().GetResult();
        check("parallel export and analysis finish with an uninterrupted main clock and both exact DJ reports",
            stable && reduced && stems.Budget.Pressure == 0 && stems.Budget.Waiting == 0 &&
            inspection.Result.Length == 2 && blocks == 2 && main.Underruns == 0 && cue.Underruns == 1 && stems.Budget.Exports == 0 &&
            new FileInfo(wav).Length > 44);
        main.Stop();
        cue.Stop();
    }
}
