using System.Text.Json;
using SidMixMe.Mixing;

internal static class PatternChecks
{
    internal static void Run(Action<string, bool> check)
    {
        Clip Tune(double bpm) => new() { Bpm = bpm, Out = 60, Length = 60,
            Tracks = [.. Enumerable.Range(0, 8).Select(_ => new Track())] };
        var first = Tune(120);
        var source = BeatSpan.From(first, 1, 8)!;
        first.Volume.Add(1, 1);
        first.Volume.Add(2, 0.4);
        first.Volume.Add(5, 0.8);
        var clipboard = AutomationPattern.Capture(first, PatternLane.Volume, source)!;
        var copy = JsonSerializer.Deserialize<AutomationPattern>(JsonSerializer.Serialize(clipboard))!;
        var target = Tune(90);
        target.Speed = 1.05;
        var span = BeatSpan.From(target, 2, 16)!;
        target.Volume.Add(0, 0.2);
        target.Volume.Add(30, 0.8);
        copy.Paste(target, span, true);
        check("a reversed two-bar pattern stretches to four bars on a different beat grid",
            copy.Valid && Math.Abs(target.Volume.At(10) - 0.4) < 1e-8 &&
            target.Volume.At(2) == 0.8 && target.Volume.At(span.End) == 1 &&
            Math.Abs(target.Volume.At(20) - 0.6) < 1e-8 && target.Volume.At(0) == 0.2);
        check("truncated patterns and malformed settings are refused",
            BeatSpan.From(first, 59, 8) is null && !(copy with { Lines = [[new(0, 1), new(1, double.NaN)]] }).Valid);
        target.GridAnchors = [new(4, 60)];
        var anchored = BeatSpan.From(target, 2, 8)!;
        check("automation follows a new grid anchor", anchored.End == 9 && anchored.At(0.5) == 5 && anchored.Fraction(5) == 0.5);
        var instruments = Tune(120);
        foreach (var pattern in AutomationPattern.BuiltIns)
            pattern.Paste(instruments, BeatSpan.From(instruments, 0, pattern.Beats)!, false);
        check("all five presets edit the intended lanes without muting the SID residual",
            instruments.Bass.Curve.At(8) == 0 && instruments.FilterCurve.At(0) < -0.9 &&
            instruments.FilterCurve.At(16) == 0 && instruments.Tempo.At(8) == 0.75 &&
            instruments.Tracks[0].Volume.At(3) == 0 && instruments.Tracks[6].Volume.At(3) == 1 &&
            instruments.Tracks[3].Volume.IsEmpty && instruments.Volume.At(0.15) == 0);
        first.ProtectTempo = true;
        check("a pattern cannot bypass original tempo protection", AutomationPattern.BuiltIns[^1].Problem(first, source) != null);
    }
}
