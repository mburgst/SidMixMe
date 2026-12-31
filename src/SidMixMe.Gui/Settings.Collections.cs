using System.Text.Json.Serialization;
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
    public BrowserOrder BrowserOrder { get; set; }
    public bool BrowserDescending { get; set; }
    // Keep old JSON until migration commits, even when the new store is unavailable.
    [JsonPropertyName("Cards"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, SongCard[]>? LegacyCards { get; set; }
    [JsonPropertyName("Collections"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Crate>? LegacyLists { get; set; }
    [JsonIgnore] public List<Crate> Collections { get; private set; } = [];
    [JsonIgnore] public IReadOnlyDictionary<string, SongCard[]> Cards => Catalogue.Snapshot().ByPath();
    internal PersonalLibrary Catalogue { get; private set; } = new();
    // Local to the current browser session. Portable crates identify songs by content.
    internal string? CrateSource { get; set; }
    internal string? LibraryMessage { get; private set; }
    private bool _libraryBlocked;

    internal SongCard? Card(string file, int song) => Catalogue.Snapshot().Card(file, song);

    internal void UpdateCard(string file, SongCard card, string? content = null) =>
        Catalogue.Set(file, content ?? MixFile.Md5Of(file), card);

    internal void LoadLibrary(string? root = null)
    {
        if (!Enum.IsDefined(BrowserOrder)) BrowserOrder = BrowserOrder.Relevance;
        try
        {
            Catalogue = PersonalLibrary.Open(root ?? AppFolders.Data, out var names, out bool recovered);
            Collections = names;
            if (recovered) LibraryMessage = "The personal library was restored from its backup.";
        }
        catch (Exception e) when (PersonalLibrary.IsError(e))
        {
            _libraryBlocked = true;
            LibraryMessage = $"Library unavailable. Changes are temporary. {e.Message}";
        }
        if (LegacyCards is null && LegacyLists is null) return;
        try
        {
            foreach (var (file, cards) in LegacyCards ?? [])
            {
                if (string.IsNullOrEmpty(file)) continue;
                string? id = MixFile.Md5Of(file);
                foreach (var card in cards ?? [])
                    if (PersonalLibrary.Valid(card)) Catalogue.Set(file, id, card, merge: true);
            }
            foreach (var crate in LegacyLists ?? [])
                if (PersonalLibrary.Valid(crate) && !Collections.Any(c => c.Name == crate.Name)) Collections.Add(crate);
            SaveLibrary(root);
        }
        catch (Exception e) when (PersonalLibrary.IsError(e))
        {
            _libraryBlocked = true;
            LibraryMessage = $"Library migration paused. Original settings kept. {e.Message}";
        }
    }

    internal void SaveLibrary(string? root = null)
    {
        if (_libraryBlocked) return;
        try
        {
            Catalogue.Save(root ?? AppFolders.Data, Collections);
            LegacyCards = null;
            LegacyLists = null;
            LibraryMessage = null;
        }
        catch (Exception e) when (PersonalLibrary.IsError(e))
        {
            LibraryMessage = $"Personal library could not be saved. {e.Message}";
        }
    }

    internal void Used(Clip clip)
    {
        if (clip.Md5 is { } id) Catalogue.Observe(clip.File, id);
        var card = Card(clip.File, clip.Song) ?? new SongCard(clip.Song, clip.SourceDefault);
        UpdateCard(clip.File, card with { Uses = card.Uses == int.MaxValue ? card.Uses : card.Uses + 1,
            LastUsed = DateTimeOffset.UtcNow }, clip.Md5);
    }

    internal void RemoveCrate(Crate crate)
    {
        Collections.Remove(crate);
        if (crate.Rule is not null) return;
        Catalogue.Unlink(crate.Name);
        if (Library.Crate == crate.Name) Library = new();
    }
}
