using SidMixMe.Mixing;

namespace SidMixMe.Gui;

// Local browser metadata, independent of automatic analysis and mix snapshots.
internal sealed record SongCard(int Song, int DefaultSong, int Stars = 0, string Tags = "", string Notes = "",
    string[]? Crates = null, int Uses = 0, DateTimeOffset? LastUsed = null)
{
    internal bool Matches(LibraryCriteria rule) => Stars >= rule.Rating && (!rule.Unused || Uses == 0) &&
        (string.IsNullOrEmpty(rule.Crate) || Crates?.Contains(rule.Crate, StringComparer.OrdinalIgnoreCase) == true) &&
        (string.IsNullOrWhiteSpace(rule.Tag) || Tags.Split(',', StringSplitOptions.TrimEntries)
            .Contains(rule.Tag, StringComparer.OrdinalIgnoreCase));
}

internal sealed record Crate(string Name, LibraryCriteria? Rule = null, string Query = "")
{
    public override string ToString() => (Rule is null ? "Crate · " : "Smart · ") + Name;
}

internal sealed partial class Settings
{
    public Dictionary<string, SongCard[]> Cards { get; set; } = [];
    public List<Crate> Collections { get; set; } = [];

    internal SongCard? Card(string file, int song) =>
        Cards.TryGetValue(file, out var cards) ? cards.FirstOrDefault(c => c.Song == (song > 0 ? song : c.DefaultSong)) : null;

    internal void UpdateCard(string file, SongCard card) =>
        Cards[file] = [.. (Cards.GetValueOrDefault(file) ?? []).Where(c => c.Song != card.Song).Append(card).OrderBy(c => c.Song)];

    internal void Used(Clip clip)
    {
        var card = Card(clip.File, clip.Song) ?? new SongCard(clip.Song, clip.SourceDefault);
        UpdateCard(clip.File, card with { Uses = card.Uses + 1, LastUsed = DateTimeOffset.UtcNow });
    }

    internal void RemoveCrate(Crate crate)
    {
        Collections.Remove(crate);
        if (crate.Rule is not null) return;
        foreach (var (file, cards) in Cards.ToArray())
            foreach (var c in cards)
                if (c.Crates?.Contains(crate.Name) == true)
                    UpdateCard(file, c with { Crates = [.. c.Crates.Where(n => n != crate.Name)] });
        if (Library.Crate == crate.Name) Library = new();
    }
}
