using SidMixMe.Interop;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class StructureChecks57
{
    internal static void Run(Action<string, bool> check)
    {
        TempoChecks58.Run(check);
        const int cpu = 1000000;
        List<SidWrite> writes = [];
        void Write(double time, int register, int value) => writes.Add(new SidWrite
        {
            Cycle = (long)Math.Round(cpu * time), Register = (byte)register, Value = (byte)value
        });
        double[] powers = new double[600];
        // Two identical gate trains separated by a quiet section. Vary only the
        // oscillator register to exercise the repetition signature.
        foreach (int block in new[] { 1, 3 })
        {
            Array.Fill(powers, 0.01, block * 120, 120);
            for (int i = 0; i < 24; i++)
            {
                double at = block * 12 + i * 0.5;
                Write(at, 1, 20 + i % 2);
                Write(at, 4, 17);
                Write(at + 0.2, 4, 16);
            }
        }
        var recording = new SidRecording
        {
            CpuHz = cpu, Chips = [SidModel.Mos8580], Writes = [.. writes], StartCycle = 0, EndCycle = 60L * cpu
        };
        var map = TuneAnalysis.AnalyseSections(recording, 0, default, powers);
        check("SID activity and K-weighted power distinguish intro, break, repeated main and outro", map.Valid(60)
            && map.Items.Select(p => p.Kind).SequenceEqual([SectionKind.Intro, SectionKind.Main, SectionKind.Break, SectionKind.Main, SectionKind.Outro])
            && map.Items[3].RepeatOf == 12 && map.Items[1].Loudness is > -21 and < -20 && map.Items[0].Energy == 0);
        var song = new Clip
        {
            Song = 1, File = "example.sid", Length = 90, Out = 90, Bpm = 120, FirstBeat = 0, GridByHand = true,
            GridAnchors = [new(40.125, 100), new(72, 90)], HotCues = [new(3, 73, "Break", 4)],
            Analysis = new TuneAnalysis(120, 0, null, 0) { Sections = map }
        };
        var beats = Beats.Lines(song, 39.9, 41).ToArray();
        check("a downbeat anchor resets grid, tempo and snapping without moving earlier notes",
            beats.Length == 3 && beats[0].At == 40 && beats[1] == (40.125, 0L)
            && Math.Abs(beats[2].At - 40.725) < 1e-8 && Beats.Snap(song, 40.11) == 40.125
            && Beats.Tempo(song, 39) == 120 && Beats.Tempo(song, 60) == 100 && Beats.Tempo(song, 75) == 90);
        var phrase = BeatPhrase.In(song).ToArray();
        check("4, 8 and 16 bar suggestions respect manual grid boundaries",
            new[] { 4, 8, 16 }.All(n => phrase.Any(p => p.Bars == n)) && phrase.Any(p => p.At == 40.125));
        var delayed = map.Items[1] with { Bpm = 120, FirstBeat = 12.06, Confidence = 1 };
        check("phase drift reports the signed displacement in source seconds", delayed.Drift(120, 0) is > 0.059 and < 0.061);
        var stable = delayed with { FirstBeat = 0, From = 0, To = 90, Kind = SectionKind.Main };
        check("phrase preference can move the mix-out back one bar but cannot cut across the earlier trim",
            BeatPhrase.Prefer(34, stable, 8, false, 5, 65) == 32 && BeatPhrase.Prefer(34, stable, 8, false, 33, 65) == 34);
        var mix = new Mix { Clips = [song] };
        var profile = MixSample.Profile(mix, 90, 900);
        check("mix profile shows a tempo jump, a quiet break and a measured active section",
            profile.Any(p => p.Jump) && profile[249].Quiet && profile[148].Energy > 0 && profile[148].Loudness is > -21 and < -20);
        var next = new Clip { Bpm = 90, Length = 90, Out = 90, HotCues = [new(0, 3, "Bass", 2)] };
        check("both named hot cues guide the transition planner", Blend.SuggestPoints(song, next, 2) == (73d, 3d));
        var restored = Mix.FromJson(mix.ToJson()).Clips[0];
        check("grid overrides and hot cues round-trip in projects", restored.GridAnchors is { Length: 2 }
            && restored.HotCues is [{ Slot: 3, At: 73, Name: "Break", Colour: 4 }]);
        song.SetLoop(new TuneLoop(10, 14, 3));
        check("a source hot cue follows its note after a loop", song.CuePoints.Single() == 81);
        song.HotCues = [new(2, 1, "One", 0), new(2, 2, "Two", 0)];
        bool rejected = false;
        try { Mix.FromJson(mix.ToJson()); }
        catch (InvalidDataException) { rejected = true; }
        check("duplicate hot cue slots cannot be loaded", rejected);
    }
}
