using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class SectionChecks56
{
    internal static void Run(Action<string, bool> check)
    {
        const int cpu = 1000000;
        var writes = new List<SidWrite>();
        void Put(double at, int reg, int value) =>
            writes.Add(new SidWrite { Cycle = (long)Math.Round(cpu * at), Register = (byte)reg, Value = (byte)value });

        // Gate trains only. Change the pulse and exchange the two pitched
        // oscillators after 12 s. The last window contains no attacks.
        for (int section = 0; section < 2; section++)
        {
            for (double at = 12 * section; at < 12 * (section + 1) - 0.1; at += section == 0 ? 0.5 : 0.6)
            {
                for (int voice = 0; voice < 3; voice++)
                {
                    int frequency = section == voice ? 2000 : 7800;
                    Put(at, 7 * voice, frequency & 255);
                    Put(at, 7 * voice + 1, frequency >> 8);
                    Put(at, 7 * voice + 4, voice == 2 ? 0x81 : 0x11);
                }
                for (int voice = 0; voice < 3; voice++) Put(at + 0.1, 7 * voice + 4, 0x10);
            }
        }
        var recording = new SidRecording
        {
            CpuHz = cpu, Chips = [SidModel.Mos8580], Writes = [.. writes], StartCycle = 0, EndCycle = 36L * cpu
        };
        var parts = TuneAnalysis.AnalyseSections(recording, 0, default);
        var patterns = DjPatterns.Measure(recording, new TuneAnalysis(120, 0, "C", 0), default)!;
        check("bar analysis separates pitched gates from noise and leaves the silent tail empty",
            patterns.Valid && patterns.Pulse.Length == 18 && patterns.Pulse[0] == 100 &&
            patterns.Cell(0, 1) is { Hits: 4, Noise: 0, Notes: > 0 } &&
            patterns.Cell(0, 3) is { Hits: 4, Noise: > 0, Notes: 0 } &&
            patterns.Cell(0, 1).Height < patterns.Cell(0, 2).Height &&
            patterns.Cell(0, 1).Similarity(patterns.Cell(1, 1)) == 1 &&
            patterns.Pulse.Skip(12).All(p => p == 0) && patterns.Cell(17, 1) == default);
        var first = parts.Items[0];
        var second = parts.Items[1];
        VoiceChecks511.Run(check, parts);
        SidProcessingChecks511.Run(check);
        check($"per-section pulse {first.Bpm:F2} to {second.Bpm:F2} BPM, followed by a break",
            parts.Valid(36) && first is { Stable: true, Bpm: > 119.9 and < 120.1 }
            && second is { Stable: true, Bpm: > 99.9 and < 100.1 } && parts.Changes() == 1
            && parts.At(12) == second && parts.At(35) is { Stable: false, Roles: null } && parts.At(36) is null);
        check("oscillator roles follow the handover within one SID", first.Roles == new VoiceRoles(1, 3, 2)
            && second.Roles == new VoiceRoles(2, 3, 1));
        var old = new Clip
        {
            Bpm = 120, Length = 36, Out = 24,
            Analysis = new TuneAnalysis(120, 0, "C", 0) { Sections = parts, Confidence = 0.4, Roles = first.Roles }
        };
        var next = new Clip { Bpm = 100, Length = 96, Out = 96, Start = 24 };
        var mix = new Mix { Clips = [old, next] };
        var settings = new BlendOptions(Bars: 4, MaxTempoPercent: 6, SmartTransitions: true);
        Blend.All(mix, settings);
        check("a measured outro fits a new tempo without replacing the base grid",
            Blend.Transitions(mix)[0].Kind == TransitionKind.Matched && old.Bpm == 120 && old.FirstBeat == 0
            && old.FadeOut is { From: >= 12, To: <= 24.001 } && next.FadeIn is { Timed: null });
        check("automatic voice fades resolve near the crossing, a manual selection wins",
            VoiceFade.Suggested(old, VoiceTransition.BassFirst, 18) == 2 &&
            VoiceFade.Resolve(old, new TransitionSettings(4, TransitionShape.Linear, TransitionTempo.Keep, false,
                Voices: VoiceTransition.BassFirst, OutVoice: 3), false, 18)?.Voice == 3);
        old.Bpm = null;
        Blend.All(mix, settings);
        check("a local match needs no whole-tune BPM or cache to reopen",
            old.Bpm is null && Blend.Transitions(Mix.FromJson(mix.ToJson()))[0].Kind == TransitionKind.Matched);
        old.Bpm = 120;
        old.GridByHand = true;
        Blend.All(mix, settings);
        check("a manually confirmed 120 BPM grid supersedes local tempo", next.FadeIn?.Timed?.Cause == FadeCause.TempoLimit);
        old.GridByHand = false;
        old.FadeOut = next.FadeIn = null;
        old.Out = 36;
        Blend.All(mix, settings);
        check("unknown timing at the actual trim selects a free fade", next.FadeIn?.Timed?.Cause == FadeCause.UncertainBeat);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        bool cancelled = false;
        try { TuneAnalysis.AnalyseSections(recording, 0, stop.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        check("section measurement honours cancellation", cancelled);
    }
}
