using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>One setlist is active in the editor. The others belong to the
/// project and travel with it, without scheduling any background analysis.</summary>
internal sealed record NamedSetlist(string Name, List<Clip> Tunes)
{
    internal NamedSetlist Copy() => new(Name, [.. Tunes.Select(c => c.Copy())]);
}

public sealed partial class Mix
{
    [JsonInclude] internal string? SetlistName { get; set; }
    [JsonInclude] internal List<NamedSetlist>? OtherSetlists { get; set; }

    [JsonIgnore] internal string ActiveName => SetlistName ?? "Main";
    [JsonIgnore] internal IEnumerable<Clip> ParkedTunes =>
        (OtherSetlists ?? []).SelectMany(s => s.Tunes);

    internal IEnumerable<NamedSetlist> Lists()
    {
        yield return new(ActiveName, Setlist);
        foreach (var list in OtherSetlists ?? []) yield return list;
    }

    private static bool GoodName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 64 && name.Trim() == name && !name.Any(char.IsControl);

    private void ValidateSetlists()
    {
        if (SetlistName == null && OtherSetlists == null) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>();
        foreach (var list in Lists())
        {
            if (list == null || !GoodName(list.Name) || !names.Add(list.Name) ||
                list.Tunes.Any(c => c == null || string.IsNullOrWhiteSpace(c.Id) || !ids.Add(c.Id)))
                throw new InvalidDataException("This project has an invalid setlist name or a repeated entry ID.");
        }
    }

    internal string AvailableName(string suggested)
    {
        var stem = new string(suggested.Where(c => !char.IsControl(c)).Take(64).ToArray()).Trim();
        if (stem.Length == 0) stem = "Setlist";
        var names = Lists().Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = stem;
        for (int i = 2; names.Contains(name); i++)
        {
            string suffix = " " + i;
            name = stem[..Math.Min(stem.Length, 64 - suffix.Length)].TrimEnd() + suffix;
        }
        return name;
    }

    internal void CheckName(string name, string? except = null)
    {
        if (!GoodName(name)) throw new ArgumentException("Enter a name of 1 to 64 characters.");
        if (Lists().Any(l => l.Name != except && l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Choose a different name. This setlist already exists.");
    }

    internal void AddList(NamedSetlist list)
    {
        CheckName(list.Name);
        (OtherSetlists ??= []).Add(new(ActiveName, Setlist));
        (SetlistName, Setlist) = (list.Name, list.Tunes);
    }

    internal void SwitchList(int index)
    {
        NamedSetlist next = OtherSetlists![index];
        OtherSetlists[index] = new(ActiveName, Setlist);
        (SetlistName, Setlist) = (next.Name, next.Tunes);
    }

    // A variant stores the active list only. A later list must not be lost
    // when an older arrangement is opened. Re-key entries moved since then.
    internal void RestoreSetlists(Mix current)
    {
        if (current.OtherSetlists == null && current.ActiveName == ActiveName) return;
        var ids = Setlist.Select(c => c.Id).ToHashSet();
        foreach (var list in current.Lists())
        {
            if (list.Name.Equals(ActiveName, StringComparison.OrdinalIgnoreCase)) continue;
            var saved = list.Copy();
            foreach (var c in saved.Tunes)
                if (!ids.Add(c.Id)) c.Id = Guid.NewGuid().ToString("N");
            (OtherSetlists ??= []).Add(saved);
        }
    }

    internal static Clip NewEntry(Clip source)
    {
        var copy = source.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.SourceId = null;
        return copy;
    }

    internal void SendEntries(int index, IReadOnlySet<string> ids, bool move)
    {
        var destination = OtherSetlists![index].Tunes;
        // Setlist order is stable even when the selection was made backwards.
        foreach (var entry in Setlist.Where(c => ids.Contains(c.Id)))
            destination.Add(move ? entry : NewEntry(entry));
        if (move) Setlist.RemoveAll(c => ids.Contains(c.Id));
    }
}
