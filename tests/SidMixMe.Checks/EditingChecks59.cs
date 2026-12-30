using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static class EditingChecks59
{
    internal static void Run(Action<string, bool> check)
    {
        var a = new PlaybackLoop(200, 1900);
        var b = new PlaybackLoop(500, 1400);
        var anchor = new ComparePoint(500, 100);
        check("comparison maps musical position, wrapping whole bars for short alternatives",
            anchor.Map(650, a, new(600, 80), b) == 720 && anchor.Map(1600, a, new(600, 80), b) == 1160 &&
            new ComparePoint(0, 0).Map(1050, a, default, b) == 950);

        static Clip Source() => new() { Bpm = 120, Length = 64, Out = 64, Song = 1, File = "example",
            Tracks = [.. Enumerable.Range(0, 8).Select(_ => new Track())] };
        var tune = Source();
        var span = BeatSpan.From(tune, 4, 16)!;
        var route = new PatternRoute(2, 1, 50);
        foreach (var preset in AutomationPattern.More)
        {
            var c = Source();
            preset.Apply(c, span, false, route);
            var project = new Mix { Clips = [c] };
            string enabled = project.ToJson();
            var restored = Mix.FromJson(enabled);
            Clip edited = restored.Clips.Single();
            var take = edited.PatternTakes!.Single();
            check($"{preset.Name} persists and can be bypassed and re-enabled independently",
                take.Toggle(edited) && edited.Curves.All(t => t.IsEmpty) && edited.Tracks.All(t => t.Loop == null && t.Volume.IsEmpty)
                && edited.PatternTakes![0].Toggle(edited) && restored.ToJson() == enabled);
        }
        var drums = AutomationPattern.More.Single(p => p.Effect == PatternEffect.DrumLoop);
        drums.Apply(tune, span, false, route);
        check("drum loop routes only to the selected SID and respects intensity",
            tune.Tracks[4].Loop is { From: 4, To: 4.5, Until: 12 } && tune.Tracks[5].Volume.At(6) is > 0.55 and < 0.57 &&
            tune.Tracks.Take(4).All(t => t.Loop == null && t.Volume.IsEmpty) && tune.Tracks[7].Volume.IsEmpty);
        tune.Tracks[5].Volume.Add(9, 0.1);
        check("bypass keeps later manual edits", !tune.PatternTakes![0].Toggle(tune) && tune.Tracks[5].Volume.At(9) == 0.1);
        var rise = AutomationPattern.More.Single(p => p.Name == "Energy Rise");
        tune = Source();
        rise.Apply(tune, span, false, new());
        var combined = AutomationPattern.CaptureAll(tune, span, 1)!;
        var target = Source();
        combined.Paste(target, span, false);
        check("combined volume, filter and tempo copy as one musical gesture", combined.Parts.Count() == 3 &&
            target.Volume.At(4) == 0.65 && target.FilterCurve.At(4) == -0.8 && target.Tempo.At(12) == 1.06);
        target.ProtectTempo = true;
        check("a combined gesture cannot bypass tempo protection", combined.Problem(target, span) != null);
        var exchange = AutomationPattern.More.Single(p => p.Effect == PatternEffect.Exchange);
        var old = Source();
        var next = Source();
        next.Start = 5;
        var shifted = span.MapTo(next, old)!;
        exchange.Apply(old, shifted, false, new(), leaving: true);
        exchange.Apply(next, span, false, new());
        check("a voice exchange aligns both sides in playback time", shifted.Start == 9 &&
            old.Tracks[1].Volume.At(9) == 1 && old.Tracks[1].Volume.At(17) == 0 &&
            next.Tracks[1].Volume.At(4) == 0 && next.Tracks[1].Volume.At(12) == 1);

        var library = new Settings();
        var file = Path.GetFullPath("test.sid");
        var crate = new Crate("Night");
        library.Collections.Add(crate);
        library.UpdateCard(file, new(2, 2, 4, "techno, demo", "late", ["Night"]));
        library.UpdateCard(file, new(1, 2, 2, "intro"));
        var rule = new LibraryCriteria(Rating: 4, Tag: "DEMO", Crate: "Night", Unused: true);
        var hit = library.Card(file, 0)!;
        library.Used(new Clip { File = file, Song = 2 });
        check("per-song ratings, tag rules and usage counters distinguish the default subtune",
            hit.Matches(rule) && !library.Card(file, 1)!.Matches(rule) && library.Card(file, 2) is { Uses: 1, LastUsed: not null } used &&
            !used.Matches(rule) && used.Matches(rule with { Unused = false }));
        library.RemoveCrate(crate);
        check("deleting a crate preserves personal notes", library.Card(file, 2) is { Notes: "late", Crates.Length: 0 });
    }
}
