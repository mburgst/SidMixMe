using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class SidProcessingChecks511
{
    internal static void Run(Action<string, bool> check)
    {
        const int cpu = 1_000_000;
        static SidWrite Put(long cycle, byte register, byte value, byte chip = 0) =>
            new() { Cycle = cycle, Chip = chip, Register = register, Value = value };
        SidRecording source = new()
        {
            CpuHz = cpu, Chips = [SidModel.Mos8580], StartCycle = 0, EndCycle = cpu,
            Writes = [Put(100_000, 0, 0x80), Put(200_000, 1, 4), Put(300_000, 4, 0x11), Put(750_000, 4, 0x10)]
        };
        var time = new TimeMap(1, new Curve());
        var jumps = SidArranger.Apply(source,
            [new(0, 0.1, 0.5), new(0.1, 0.2, 0.5), new(0.2, 0.3, 0.2), new(0.3, 0.4, -1)], time, 0).Writes;
        check("repeated register snapshots and a backward jump restore the exact prior state",
            jumps.Length == 79 && jumps[0].Cycle == 1 && jumps[25].Cycle == 100_000 &&
            Enumerable.Range(0, 25).All(i => jumps[i].Value == jumps[i + 25].Value) &&
            jumps[4].Value == 0x11 && jumps[50].Value == 0x80 && jumps[51].Value == 0 && jumps[54].Value == 0 &&
            jumps[75] is { Register: 1, Value: 4 } && jumps[78] is { Cycle: 300_000, Register: 18, Value: 0 });
        Piece[] whole = [new(0, 1, 0)];
        var twice = SidArranger.Apply(source, whole, time, 12).Writes;
        check("transpose expands only frequency bytes and leaves the source untouched",
            twice.Length == 6 && twice[0] is { Register: 0, Value: 0 } && twice[1] is { Register: 1, Value: 1 } &&
            twice[3] is { Register: 1, Value: 9 } && source.Writes[0].Value == 0x80 &&
            SidArranger.Apply(source, whole, time, 0).Writes.SequenceEqual(source.Writes));

        var pulse = source.With([.. Enumerable.Range(0, 200).SelectMany(i => new[]
            { Put(i * 500_000, 4, 0x11), Put(i * 500_000 + 5_000, 4, 0x10) })], 100L * cpu);
        var single = TuneAnalysis.Of(pulse, default, false);
        check("serial and parallel candidate search return the identical grid and confidence",
            single is { Bpm: > 119.9 and < 120.1 } && single == TuneAnalysis.Of(pulse, default, true));
        bool cancelled = false;
        try { TuneAnalysis.Of(pulse, new CancellationToken(true), true); }
        catch (OperationCanceledException) { cancelled = true; }
        check("register analysis honours cancellation", cancelled);

        var writes = new List<SidWrite>();
        for (byte chip = 0; chip < 2; chip++)
            writes.AddRange([Put(0, 1, 24, chip), Put(0, 6, 0xf0, chip), Put(0, 4, 0x11, chip)]);
        for (byte i = 0; i < 10; i++)
        {
            writes.Add(Put(1000 * i, 24, i));
            if (i < 9) writes.Add(Put(1000 * i, 24, i, 1));
        }
        var original = new SidRecording
        {
            CpuHz = cpu, StartCycle = 0, EndCycle = 50_000, Writes = [.. writes],
            Chips = [SidModel.Mos8580, SidModel.Mos8580]
        }.With(ChipSound.Default with { Engine = SoundEngine.SidLite });
        var clean = original.With([.. writes.Select(w => w.Register == 24 && w.Chip == 0 ? w with { Value = 15 } : w)], 50_000);
        var stems = SidStems.Render(original, 44100, null, null, null, default);
        check("a shared two-chip register scan keeps the ten-write sample threshold and exact isolated PCM",
            stems.HasSamples is [true, false] && stems.Tracks[0].AsSpan().SequenceEqual(clean.Render(0, 1, 44100)) &&
            stems.Tracks[4].AsSpan().SequenceEqual(original.Render(1, 1, 44100)) &&
            stems.Tracks[1].All(sample => sample == 0) && stems.Tracks[6].All(sample => sample == 0));
    }
}
