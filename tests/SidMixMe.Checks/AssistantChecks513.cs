using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class AssistantChecks513
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Tune(string title, VoiceRoles roles) => new()
        {
            Title = title, File = title + ".sid", Song = 1, Length = 128, Out = 128, Bpm = 120, Key = "Am",
            Tracks = [.. Enumerable.Range(0, Clip.TracksPerChip).Select(_ => new Track())],
            Analysis = new TuneAnalysis(120, 0, "Am", 0) { Roles = roles, Confidence = 1, MusicEnd = 128 }
        };
        var options = new AutoMixOptions(Bars: 16);
        Clip[] setlist = [Tune("left", new(1, 2, 3)), Tune("right", new(3, 3, 1))];
        var cells = new DjCell[64 * 3];
        for (int i = 0; i < 64; i++) cells[i * 3] = new(0x1111, 0x4444, 1, 35);
        setlist[0].Analysis = setlist[0].Analysis! with { Patterns = new(3, cells, [.. Enumerable.Repeat((byte)100, 64)]) };
        var mix = new Mix { Clips = AutoMix.Build(setlist, options).Clips, Options = options };
        string before = mix.ToJson();
        var pair = Blend.Transitions(mix)[0];
        var all = TransitionChoice.Compare(mix, pair, options);
        var loops = all.Skip(1).Where(c => DjMix.LoopVoices(c.Pair.From).Contains(2)).ToArray();
        check("assistant offers distinct measured loops, drum routing and a filter sweep without changing the mix",
            before == mix.ToJson() && loops.Select(c => c.Settings!.Bars).Distinct().Count() >= 2 &&
            loops.All(c => c.Music.Contains("V2") && c.Music.Contains("bars") && c.Conflicts.Length > 0) &&
            loops.Any(c => c.Name.Contains("Double loop") && DjMix.LoopVoices(c.Pair.From).SequenceEqual([1, 2])) &&
            all.Any(c => c.Pair.To.FadeIn?.Voice?.Mode == VoiceTransition.DrumsOnly) &&
            all.Any(c => c.Pair.To.FadeIn?.Voice?.Mode == VoiceTransition.FilterSweep));
        check("every DJ preview can be applied exactly and locked as a pair", loops.Length > 0 && loops.All(choice =>
        {
            var copy = mix.WorkingCopy();
            var target = Blend.Transitions(copy)[0];
            if (choice.Apply(copy, target, options, true) == null || !target.To.LockTransition ||
                Blend.CanEdit(copy, target.From, target.To)) return false;
            target.To.LockTransition = false;
            return copy.ToJson() == choice.Draft.ToJson();
        }));
        pair.To.Transition = new(8, TransitionShape.Smooth, TransitionTempo.Match, false, 96, 2);
        check("assistant preserves explicit mix points instead of suggesting automatic replacement cues",
            TransitionChoice.Compare(mix, pair, options).Skip(1).All(c => c.Settings is { MixOut: 96, MixIn: 2 }));
    }
}
