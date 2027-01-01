using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Each assistant starts from the same private proposal. Only the final
/// Apply hands any changes to MixDocument, which records one history step.</summary>
internal sealed class StudioDraft
{
    private sealed record Step(Mix Mix, PlanSummary Summary, bool TimelineOnly, string Name);
    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private readonly MixProposal _origin;
    private Step _current;

    internal Mix Mix => _current.Mix;
    internal PlanSummary Summary => _current.Summary;
    internal bool TimelineOnly => _current.TimelineOnly;
    internal bool CanUndo => _undo.Count != 0;
    internal bool CanRedo => _redo.Count != 0;
    internal string Last => _current.Name;

    internal StudioDraft(MixProposal proposal)
    {
        _origin = proposal;
        _current = new(Frame(proposal.After), proposal.Proposed, false, "");
    }

    private Mix Frame(Mix mix) => new()
    {
        Gain = mix.Gain,
        Options = mix.Options ?? _origin.After.Options,
        Clips = [.. mix.Clips],
        SetlistName = _origin.Before.SetlistName,
        Setlist = _origin.Before.Setlist
    };

    internal MixProposal Child() => new(Mix, Mix, Summary, Summary, null);

    internal void Update(Mix draft, string name, bool timelineOnly = false)
    {
        var next = Frame(draft);
        var summary = PlanSummary.Of(next, next.Options!);
        _redo.Clear();
        if (_undo.Count >= 12) _undo.RemoveAt(0);
        _undo.Add(_current);
        _current = new(next, summary, timelineOnly || TimelineOnly, name);
    }

    internal void SetTarget(int seconds)
    {
        var draft = Frame(Mix);
        draft.Options = draft.Options! with { TargetSeconds = seconds };
        Update(draft, "Target time");
    }

    internal void UseTimeline()
    {
        var draft = Frame(_origin.Before);
        draft.Options = Mix.Options;
        Update(draft, "Original timeline", true);
    }

    internal bool Editable(Clip sample) =>
        sample is { Locked: false, LockTransition: false, Sample: { } link } &&
        Mix.Decks.FirstOrDefault(c => c.Id == link.HostId) is { } host && !Blend.Protected(Mix).Contains(host);

    internal void ChangeSample(Clip sample, Clip? replacement)
    {
        int i = Mix.Clips.IndexOf(sample);
        if (i < 0 || !Editable(sample)) return;
        var draft = Frame(Mix);
        var next = replacement ?? sample.Copy();
        if (replacement == null)
        {
            next.Mute = !sample.Mute;
            if (next.Mute) next.Solo = false;
        }
        draft.Clips[i] = next;
        Update(draft, replacement != null ? "Replace sample" : next.Mute ? "Disable sample" : "Enable sample");
    }

    internal void Undo()
    {
        if (!CanUndo) return;
        _redo.Add(_current);
        _current = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
    }

    internal void Redo()
    {
        if (!CanRedo) return;
        _undo.Add(_current);
        _current = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
    }

    // Loading is an edit in this studio session. Only this project's setlist
    // and gain can go back to MixDocument, never a foreign project's settings.
    internal void Resume(Mix saved, string name)
    {
        var entries = Mix.Setlist;
        if (entries.Count != saved.Setlist.Count || entries.Zip(saved.Setlist)
                .Any(pair => pair.First.Id != pair.Second.Id || pair.First.Song != pair.Second.Song ||
                    !SameSource(pair.First, pair.Second)))
            throw new InvalidOperationException("Setlist changed. Use Open studio draft in Ctrl+K to open a separate project.");
        foreach (var clip in Blend.Protected(_origin.Before))
            if (saved.Clips.FirstOrDefault(c => c.Id == clip.Id) is not { } other ||
                System.Text.Json.JsonSerializer.Serialize(other, Mix.Json) !=
                System.Text.Json.JsonSerializer.Serialize(clip, Mix.Json))
                throw new InvalidOperationException("This version would change a protected tune. Open it separately from Ctrl+K.");
        MixProposal.CheckHighlights(entries, saved.Clips);
        var draft = saved.WorkingCopy();
        var sources = Mix.Tunes.ToLookup(t => (t.File, t.Song, t.Length, t.Sound));
        foreach (Clip clip in draft.Clips)
            clip.Analysis = sources[(clip.File, clip.Song, clip.Length, clip.Sound)]
                .FirstOrDefault(t => t.Analysis != null && SameSource(clip, t))?.Analysis;
        draft.Gain = Mix.Gain;
        draft.Options = Mix.Options! with { TargetSeconds = saved.Options?.TargetSeconds ?? 0 };
        Update(draft, name, true);

        static bool SameSource(Clip a, Clip b) => a.Md5 != null && b.Md5 != null
            ? a.Md5.Equals(b.Md5, StringComparison.OrdinalIgnoreCase) : a.File == b.File;
    }

    internal void TakeTransition(VariantEdge edge) => TakeTransitions(StudioTransfer.Build(Mix, [edge], default));

    internal void TakeTransitions(StudioTransfer plan)
    {
        if (Mix != plan.Source) throw new InvalidOperationException("The draft changed. Compare the transitions again.");
        Update(plan.Result, plan.Edges.Length == 1 ? "Transition from draft" : $"{plan.Edges.Length} transitions from draft");
    }

    internal void Accept()
    {
        if (!CanUndo) return;
        _origin.StudioDraft = Mix;
        _origin.TimelineOnly = TimelineOnly;
    }
}
