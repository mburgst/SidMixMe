namespace SidMixMe.Mixing;

/// <summary>Rate the real pair in a private copy of its timeline. This includes
/// neighbouring fades, manual speeds, locks and the project's tempo limit.</summary>
internal sealed record TransitionChoice(string Name, TransitionSettings? Settings, Mix Draft,
    TransitionInfo Pair, TransitionRating Rating)
{
    // Automatic DJ handovers use local grids and voice envelopes. Replaying only
    // the displayed TransitionSettings would silently replace them with a fade.
    private BlendOptions? DjOptions { get; init; }

    internal string? Apply(Mix target, TransitionInfo pair, AutoMixOptions options, bool protect)
    {
        if (Settings == null || pair.From.Id != Pair.From.Id || pair.To.Id != Pair.To.Id) return null;
        string? done = Blend.Edit(target, pair.From, pair.To, DjOptions == null ? Settings : null, DjOptions ?? options.Blend);
        if (done != null && protect) pair.To.LockTransition = true;
        return done;
    }

    internal string Music
    {
        get
        {
            Clip old = Pair.From, next = Pair.To;
            if (old.FadeOut is not { } exit || next.FadeIn is not { } entry) return "No overlapping voice fade.";
            var settings = next.Transition ?? entry.Automatic;
            string span = entry.Automatic != null ? $"{entry.Automatic.Bars} bars" : old.Bpm is { } bpm
                ? $"{(exit.To - exit.From) * bpm / 240:0.#} bars" : $"{Rating.Overlap:0.#} s";
            string loops = string.Join(" + ", DjMix.LoopVoices(old).Select(n => $"V{n}"));
            string routing = loops != "" ? $"Loop {loops} → lead V{VoiceFade.Suggested(next, VoiceTransition.MelodySwap, entry.From)}"
                : settings?.Voices == VoiceTransition.DrumsOnly ? $"Drums · V{exit.Voice?.Voice} → V{entry.Voice?.Voice}"
                : settings?.Voices == VoiceTransition.MelodySwap ? $"Lead · V{exit.Voice?.Voice} → V{entry.Voice?.Voice}"
                : exit.Voice is { Mode: VoiceTransition.FilterSweep } ? "Filter sweep · full mix"
                : exit.Voice is { } from && entry.Voice is { } to ? $"{from.Mode} · V{from.Voice} → V{to.Voice}"
                : exit.Echo ? "Echo tail · full mix" : exit.KeepBass ? "Full mix" : "Bass swap · full mix";
            return $"{span}   ·   {routing}   ·   Out {exit.From:0.##} s → In {entry.From:0.##} s";
        }
    }

    internal string Intent => DjOptions != null
        ? DjMix.LoopVoices(Pair.From).Skip(1).Any() ? "Two repeating voices answer the incoming lead."
            : Settings?.SwapBass == true ? "Keep the rhythm through the bass handover." : "Repeat the groove for a short handover."
        : Settings?.Voices switch
        {
            VoiceTransition.FilterSweep => "Filter the outgoing mix to make room for the incoming one.",
            VoiceTransition.DrumsOnly => "Isolate percussion to avoid competing melodies.",
            VoiceTransition.MelodySwap => "Pass the lead from one voice to the next.",
            _ => ""
        };

    internal string Conflicts
    {
        get
        {
            var risks = OverlapFit.Inspect(Pair.From, Pair.To);
            var issues = risks.Select(s => s.Risk).Where(r => r != HandoverRisk.Clear).Distinct();
            string names = string.Join(", ", issues);
            if (names != "") return $"Check overlap · {names}";
            if (Pair.HasIssue) return "Check timing";
            if (Pair.From.Analysis == null || Pair.To.Analysis == null) return "DJ loops and local conflicts need tune analysis";
            return risks.Count == 0 ? "Local conflicts unknown" : "No local conflicts detected";
        }
    }

    internal static IReadOnlyList<TransitionChoice> Compare(Mix source, TransitionInfo pair, AutoMixOptions options)
    {
        if (!Blend.CanEdit(source, pair.From, pair.To)) return [];
        int a = source.Clips.IndexOf(pair.From), b = source.Clips.IndexOf(pair.To);
        var results = new List<TransitionChoice>();
        void Add(string name, TransitionSettings? settings, BlendOptions? dj = null)
        {
            var mix = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain, Options = options };
            var old = mix.Clips[a];
            var next = mix.Clips[b];
            if (dj != null)
            {
                if (Blend.Edit(mix, old, next, null, dj) == null || !DjMix.LoopVoices(old).Any() ||
                    next.FadeIn?.Automatic is not { } actual) return;
                settings = actual;
                if (DjMix.LoopVoices(old).Skip(1).Any()) name = "DJ · Double loop";
                if (results.Any(c => c.DjOptions != null && c.Settings == actual)) return;
            }
            else if (settings is not null)
            {
                settings = settings with { MixIn = next.Transition?.MixIn, MixOut = next.Transition?.MixOut };
                if (Blend.Edit(mix, old, next, settings, options.Blend) is null) return;
            }
            // A longer handover must not silently discard a sample on the host.
            if (mix.Clips.Count != source.Clips.Count) return;
            var transition = Blend.Transitions(mix).FirstOrDefault(t => t.From == old && t.To == next);
            if (transition != null) results.Add(new(name, settings, mix, transition, AutoMix.Rate(transition, options)) { DjOptions = dj });
        }

        Add("Current", null);
        if (pair.From.Analysis != null && pair.To.Analysis != null)
        {
            if (pair.To.Transition is not ({ MixIn: not null } or { MixOut: not null }))
            {
                var dj = options.Blend with { DjMix = true, SmartTransitions = true, Tempo = MixTempo.Kept, SwapBass = true };
                Add("DJ · Loop & bass swap", null, dj);
                bool hasDouble = results.Any(c => c.DjOptions != null && DjMix.LoopVoices(c.Pair.From).Skip(1).Any());
                Add(hasDouble ? "DJ · Loop & bass swap" : "DJ · Short loop", null,
                    dj with { Bars = Math.Min(4, options.Bars), SwapBass = hasDouble });
            }
            if (pair.From.Analysis.Roles != null && pair.To.Analysis.Roles != null)
                Add("DJ · Drums only", new(Math.Min(4, options.Bars), TransitionShape.Smooth, TransitionTempo.Match,
                    false, Voices: VoiceTransition.DrumsOnly));
            Add("DJ · Filter sweep", new(Math.Min(8, options.Bars), TransitionShape.Smooth, TransitionTempo.Match,
                false, Voices: VoiceTransition.FilterSweep));
        }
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
