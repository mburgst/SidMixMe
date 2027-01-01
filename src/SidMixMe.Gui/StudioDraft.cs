using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Each assistant starts from the same private proposal. Only the final
/// Apply hands any changes to MixDocument, which records one history step.</summary>
internal sealed class StudioDraft
{
    private sealed record Step(Mix Mix, PlanSummary Summary, bool TimelineOnly, string Name);
    private readonly List<Step> _undo = [];
    private readonly MixProposal _origin;
    private Step _current;

    internal Mix Mix => _current.Mix;
    internal PlanSummary Summary => _current.Summary;
    internal bool TimelineOnly => _current.TimelineOnly;
    internal bool CanUndo => _undo.Count != 0;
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
        Setlist = _origin.Before.Setlist
    };

    internal MixProposal Child() => new(Mix, Mix, Summary, Summary, null);

    internal void Update(Mix draft, string name, bool timelineOnly = false)
    {
        var next = Frame(draft);
        var summary = PlanSummary.Of(next, next.Options!);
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
        _current = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
    }

    internal void Accept()
    {
        if (!CanUndo) return;
        _origin.StudioDraft = Mix;
        _origin.TimelineOnly = TimelineOnly;
    }
}
