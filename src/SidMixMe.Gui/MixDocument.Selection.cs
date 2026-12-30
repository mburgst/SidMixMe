using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MixDocument
{
    private readonly HashSet<string> _selection = [];
    private string? _selectionAnchor;

    public bool IsSelected(Clip clip) => _selection.Contains(clip.Id);
    public int SelectionCount => _selection.Count;
    public IEnumerable<Clip> Selection => Mix.Clips.Where(IsSelected);

    private void PruneSelection()
    {
        if (_selection.Count == 0) return;
        _selection.IntersectWith(Mix.Clips.Select(c => c.Id));
        if (SelectedId is null || !_selection.Contains(SelectedId)) SelectedId = _selection.FirstOrDefault();
        if (_selectionAnchor is null || !_selection.Contains(_selectionAnchor)) _selectionAnchor = SelectedId;
    }

    public void SelectMany(IEnumerable<Clip> clips, Clip? primary = null, bool keepAnchor = false)
    {
        var ids = clips.Select(c => c.Id).ToArray();
        _selection.Clear();
        _selection.UnionWith(ids);
        SelectedId = primary is not null && _selection.Contains(primary.Id) ? primary.Id : ids.LastOrDefault();
        if (!keepAnchor || _selectionAnchor is null || !_selection.Contains(_selectionAnchor))
            _selectionAnchor = SelectedId;
        Changed?.Invoke();
    }

    public void ToggleSelection(Clip clip) =>
        SelectMany(IsSelected(clip) ? Selection.Where(c => c != clip) : Selection.Append(clip), clip);

    public void SelectThrough(Clip clip)
    {
        var sorted = Mix.Clips.OrderBy(c => c.Start).ToList();
        int anchor = sorted.FindIndex(c => c.Id == _selectionAnchor), end = sorted.IndexOf(clip);
        if (anchor < 0 || end < 0) { Select(clip); return; }
        SelectMany(sorted.GetRange(Math.Min(anchor, end), Math.Abs(anchor - end) + 1), clip, keepAnchor: true);
    }

    public void LockSelection(bool locked)
    {
        Edit(() =>
        {
            foreach (var clip in Selection) clip.Locked = locked;
        }, locked ? "Lock selection" : "Unlock selection");
    }

    public TimelineBlock? SelectedBlock(Clip clip) =>
        SelectionCount > 1 && IsSelected(clip) ? new TimelineBlock(Mix, Selection) : null;

    public void Translate(Clip clip, double seconds, int lanes)
    {
        if (SelectedBlock(clip) is { } group)
        {
            if (group.Protected) { Failed?.Invoke("Unlock the selected tunes and transitions first."); return; }
            Edit(() =>
            {
                group.Translate(seconds, lanes);
                group.KeepReviews(Mix);
            }, "Move selection");
        }
        else Edit(() => (clip.Start, clip.Lane) = (Math.Max(0, clip.Start + seconds), Math.Max(0, clip.Lane + lanes)),
            seconds == 0 ? "Change lane" : "Nudge tune");
    }

    public void RemoveSelection(Clip clip, bool closeGap)
    {
        if (!closeGap && SelectionCount <= 1) { Edit(() => Mix.Clips.Remove(clip), "Remove tune"); return; }
        var group = SelectedBlock(clip) ?? new TimelineBlock(Mix, [clip]);
        if (group.Protected) { Failed?.Invoke("Unlock the selected tunes and transitions first."); return; }
        if (closeGap && !group.Contiguous(Mix)) { Failed?.Invoke("Select consecutive tunes to close a gap."); return; }
        Edit(() => group.Remove(Mix, closeGap), closeGap ? "Remove and close gap" : "Remove selection");
    }
}
