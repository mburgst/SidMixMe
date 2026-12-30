namespace SidMixMe.Mixing;

/// <summary>Rate the real pair in a private copy of its timeline. This includes
/// neighbouring fades, manual speeds, locks and the project's tempo limit.</summary>
internal sealed record TransitionChoice(string Name, TransitionSettings? Settings, Mix Draft,
    TransitionInfo Pair, TransitionRating Rating)
{
    internal static IReadOnlyList<TransitionChoice> Compare(Mix source, TransitionInfo pair, AutoMixOptions options)
    {
        if (!Blend.CanEdit(source, pair.From, pair.To)) return [];
        int a = source.Clips.IndexOf(pair.From), b = source.Clips.IndexOf(pair.To);
        var results = new List<TransitionChoice>();
        void Add(string name, TransitionSettings? settings)
        {
            var mix = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain, Options = options };
            var old = mix.Clips[a];
            var next = mix.Clips[b];
            if (settings is not null)
            {
                settings = settings with { MixIn = next.Transition?.MixIn, MixOut = next.Transition?.MixOut };
                if (Blend.Edit(mix, old, next, settings, options.Blend) is null) return;
            }
            var transition = Blend.Transitions(mix).FirstOrDefault(t => t.From == old && t.To == next);
            if (transition != null) results.Add(new(name, settings, mix, transition, AutoMix.Rate(transition, options)));
        }

        Add("Current", null);
        Add("Smooth", new(Math.Min(8, options.Bars), TransitionShape.Smooth, TransitionTempo.Match, false));
        Add("Quick", new(2, TransitionShape.Linear, TransitionTempo.Original, false));
        Add("Bass Swap", new(Math.Min(8, options.Bars), TransitionShape.Mixer, TransitionTempo.Match, true));
        if (pair.From.Analysis?.Sections != null && pair.To.Analysis?.Sections != null)
            Add("Melody Swap", new(Math.Min(8, options.Bars), TransitionShape.Smooth, TransitionTempo.Match, true,
                Voices: VoiceTransition.MelodySwap));
        Add("Echo Out", new(Math.Min(4, options.Bars), TransitionShape.EchoOut, TransitionTempo.Keep, false));
        return [.. results.OrderByDescending(c => c.Settings is null).ThenByDescending(c => c.Rating.Score)];
    }

    public override string ToString()
    {
        string mode = Pair.Kind switch
        {
            TransitionKind.Matched => "Beat matched",
            TransitionKind.Faded => Settings?.Tempo == TransitionTempo.Original ? "Original tempo" : "Free fade",
            TransitionKind.HardCut => "Hard cut", TransitionKind.Manual => "Manual", _ => "Sequential"
        };
        return $"{Name}    ·    {Rating.Score}/100    ·    {mode}    ·    {Rating.Overlap:0.#} s";
    }
}
