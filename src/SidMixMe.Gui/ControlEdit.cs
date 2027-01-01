using System.Text.Json;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>A local inverse has no paths, arrangement, markers or analysis.
/// Applying it preserves any measurements delivered during a drag.</summary>
internal sealed record ControlEdit(string? Id, byte[] Payload, long SavedAt, bool WasDirty)
{
    internal int Bytes => 64 + (Id?.Length ?? 0) * 2 + Payload.Length;
    private sealed record Values(double Gain, bool Mute, bool Solo, double Pitch, bool KeepPitch, double Filter,
        Curve Volume, Curve FilterCurve, Band Bass, Band Mid, Band Treble, List<Track> Tracks);
    internal static byte[] Read(Mix mix, Clip? clip) => clip == null ? BitConverter.GetBytes(mix.Gain) :
        JsonSerializer.SerializeToUtf8Bytes(new Values(clip.Gain, clip.Mute, clip.Solo, clip.Semitones, clip.KeepPitch,
            clip.Filter, clip.Volume, clip.FilterCurve, clip.Bass, clip.Mid, clip.Treble, clip.Tracks));

    internal Clip? Target(Mix mix) => Id == null ? null : mix.Clips.First(c => c.Id == Id);

    internal void Restore(Mix mix)
    {
        if (Target(mix) is not { } c) { mix.Gain = BitConverter.ToDouble(Payload); return; }
        var state = JsonSerializer.Deserialize<Values>(Payload)!;
        (c.Gain, c.Mute, c.Solo, c.Semitones, c.KeepPitch, c.Filter) =
            (state.Gain, state.Mute, state.Solo, state.Pitch, state.KeepPitch, state.Filter);
        (c.Volume, c.FilterCurve, c.Bass, c.Mid, c.Treble, c.Tracks) =
            (state.Volume, state.FilterCurve, state.Bass, state.Mid, state.Treble, state.Tracks);
    }
}

internal sealed partial class MixDocument
{
    private ControlEdit? _local;
    private long _saveNumber;
    private bool? _localDirty;
    private readonly Dictionary<string, byte[]> _originals = [];
    internal long ViewVersion { get; private set; }

    private void InvalidateState()
    {
        _snapshot = null;
        _localDirty = null;
        _originals.Clear();
        ViewVersion++;
    }

    private void Saved(string text)
    {
        _saved = text;
        _saveNumber++;
        _localDirty = null;
        _originals.Clear();
    }

    internal void BeginControl(Clip? clip, string action)
    {
        if (IsEditing) return;
        _local = new(clip?.Id, ControlEdit.Read(Mix, clip), _saveNumber, IsModified);
        _action = action;
        _before = ""; // a local edit needs no serialized project
    }

    internal void EditControl(Clip clip, Action change, string name, bool structural = false)
    {
        if (structural) { Edit(change, name); return; }
        BeginControl(clip, name);
        change();
        End();
    }

    private void FinishControl(ControlEdit previous, bool cancel)
    {
        _local = null;
        _before = null;
        _snapshot = null;
        ViewVersion++;
        if (cancel) previous.Restore(Mix);
        byte[] current = ControlEdit.Read(Mix, previous.Target(Mix));
        if (current.AsSpan().SequenceEqual(previous.Payload))
            _localDirty = previous.SavedAt == _saveNumber ? previous.WasDirty : null;
        else
        {
            _revision++;
            History.Record(previous, _action);
            // Returning all controls to their saved positions clears the star
            // even when a user moves a fader back manually rather than using Undo.
            if (previous.SavedAt != _saveNumber) _localDirty = null;
            else if (!previous.WasDirty || _originals.Count != 0)
            {
                string key = previous.Id == null ? "master" : "clip:" + previous.Id;
                _originals.TryAdd(key, previous.Payload);
                if (current.AsSpan().SequenceEqual(_originals[key])) _originals.Remove(key);
                _localDirty = _originals.Count != 0;
                // A long session can touch more clips than the undo stack retains.
                // Discard the optional shortcuts rather than pinning those buffers.
                if (_originals.Count > EditHistory.Limit ||
                    _originals.Values.Sum(data => data.LongLength) > 8 * 1024 * 1024)
                    _originals.Clear();
            }
            else _localDirty = true;
        }
        RefreshPlan(previous);
    }

    private void Travel(int offset)
    {
        bool structural = false;
        var single = Math.Abs(offset) == 1 ? History.PeekLocal(offset) : null;
        while (offset != 0)
        {
            int direction = Math.Sign(offset);
            if (History.PeekLocal(direction) is { } target)
            {
                var inverse = new ControlEdit(target.Id, ControlEdit.Read(Mix, target.Target(Mix)), _saveNumber, IsModified);
                target.Restore(Mix);
                History.SwapLocal(direction, inverse);
                InvalidateState();
                if (target.SavedAt == _saveNumber) _localDirty = target.WasDirty;
                offset -= direction;
                continue;
            }

            // Jump over an entire run of structural edits in one decode.
            int steps = History.SnapshotSteps(offset);
            string state = History.Move(steps, Snapshot, trim: false);
            Mix = Mix.FromJson(state);
            InvalidateState();
            _snapshot = state;
            offset -= steps;
            structural = true;
        }
        History.FinishMove();
        _revision++;
        if (!structural) { RefreshPlan(single); return; }
        foreach (Clip clip in Mix.ProjectTunes) MixFile.Locate(clip, _settings.HvscFolder);
        RestoreAnalysis(undo: true);
        Touch();
    }
}
