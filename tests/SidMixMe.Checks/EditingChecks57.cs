using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static class EditingChecks57
{
    internal static void Run(Action<string, bool> check)
    {
        TimelineChecks59.Run(check);
        static Clip Source(string title, double bpm) => new()
        {
            Title = title, File = title + ".sid", Bpm = bpm, Song = 1, Length = 90, Out = 90, Key = "Am"
        };
        var options = new AutoMixOptions(MaxTempoPercent: 10);
        var mix = new Mix { Setlist = [Source("Slow", 94), Source("Fast", 120), Source("Last", 120)], Options = options };
        mix.Clips = AutoMix.Build(mix.Setlist, options).Clips;
        string original = mix.ToJson();
        var pair = Blend.Transitions(mix)[0];
        var choices = TransitionChoice.Compare(mix, pair, options);
        check("assistant compares four alternatives with the unchanged 94 to 120 BPM handover",
            choices.Count == 5 && choices[0].Name == "Current" &&
            choices.Skip(1).Select(c => c.Rating.Score).SequenceEqual(choices.Skip(1).Select(c => c.Rating.Score).OrderDescending()) &&
            choices.All(c => c.Rating == AutoMix.Rate(c.Pair, options)) && mix.ToJson() == original);
        check("the quick fade retains original speed and Echo Out actually enables the tail",
            choices.Any(c => c.Name == "Quick" && c.Pair.To.Transition?.Tempo == TransitionTempo.Original &&
                c.Pair.Kind == TransitionKind.Faded) &&
            choices.Any(c => c.Name == "Echo Out" && c.Pair.From.FadeOut?.Echo == true));
        bool equal = true;
        foreach (var choice in choices.Skip(1))
        {
            var copy = Mix.FromJson(original);
            var target = Blend.Transitions(copy)[0];
            equal &= Blend.Edit(copy, target.From, target.To, choice.Settings, options.Blend) != null;
            copy.Setlist.Clear();
            equal &= copy.ToJson() == choice.Draft.ToJson();
        }
        check("all choices apply the timeline heard in the preview", equal);
        mix.Clips[1].LockTransition = true;
        check("a locked handover offers no alternatives", TransitionChoice.Compare(mix, pair, options).Count == 0);
        AssistantChecks513.Run(check);

        var history = new EditHistory();
        var states = Enumerable.Range(0, 112).Select(i => $"{original} {i} {(i % 2 == 0 ? "🎧" : "🎵")} {original}").ToArray();
        for (int i = 0; i < states.Length - 1; i++) history.Record(states[i], $"Step {i}");
        long oldBytes = states.TakeLast(100).Sum(t => 2L * t.Length);
        check($"100 changes use {history.Bytes:N0} B of history payload versus {oldBytes:N0} B in full snapshots",
            history.Bytes < oldBytes / 3 && history.Past == 100 && history.Future == 0);
        string now = history.Move(-100, states[^1]);
        check("a direct jump to the earliest retained state restores the exact text", now == states[11]);
        now = history.Move(81, now);
        check("jumping over checkpoints preserves the named edit and redo states",
            now == states[92] && history.UndoName == "Step 91" && history.RedoName == "Step 92" &&
            history.Rows().Single(r => r.Offset == 0).Text.Contains("Step 91"));
        for (int i = 93; i <= 111; i++)
        {
            now = history.Move(1, now);
            equal &= now == states[i];
        }
        check("all intermediate redo states are intact", equal && history.Future == 0);
        now = history.Move(-12, now);
        history.Record(now, "Branch");
        check("editing after a jump forgets later operations only", history.Future == 0 &&
            history.Move(-1, "other") == states[99] && history.Move(-1, now) == states[98]);
        var tiny = new EditHistory(1);
        tiny.Record("before", "First");
        tiny.Record("later", "Second");
        check("the memory limit still permits undo of the last edit", tiny.Past == 1 && tiny.Move(-1, "current") == "later");
        history.Clear();
        history.Record("bookend", "One");
        history.Record("book", "Two");
        check("a deletion at the end survives history compression", history.Move(-1, "end") == "book");
    }
}
