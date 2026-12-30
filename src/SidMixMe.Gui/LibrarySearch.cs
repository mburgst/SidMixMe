using System.Text.Json.Serialization;
using SidMixMe.Library;

namespace SidMixMe.Gui;

internal sealed record LibraryCriteria(int View = 0, string Composer = "", int? Minimum = null, int? Maximum = null, string Key = "",
    int Rating = 0, string Tag = "", bool Unused = false, string? Crate = null)
{
    [JsonIgnore] public bool HasMusic => Minimum.HasValue || Maximum.HasValue || !string.IsNullOrWhiteSpace(Key);
    [JsonIgnore] public bool HasCards => Rating > 0 || !string.IsNullOrWhiteSpace(Tag) || Unused || Crate is not null;
    [JsonIgnore] public bool HasFilter => HasMusic || HasCards || !string.IsNullOrWhiteSpace(Composer);
}

/// <summary>One snapshot per search. Filter the entire index before ranking the first page.</summary>
internal sealed class LibrarySearch(Settings settings, TuneFacts facts, int page = 0, HashSet<string>? attempted = null)
{
    public const int PageSize = 400;
    public const int BatchSize = 200;
    public int Page { get; set; } = page;
    public int Total { get; set; }
    public LibraryCriteria Criteria { get; } = settings.Library;
    public string[] Personal { get; } = settings.Library.View switch
    {
        1 => [.. settings.Favourites], 2 => [.. settings.ListeningHistory],
        3 => [.. settings.Cards.Where(p => p.Value.Any(c => c.Matches(settings.Library))).Select(p => p.Key)], _ => []
    };
    public Dictionary<string, int> Songs { get; } = new(settings.Songs);
    private readonly Dictionary<string, SongCard[]> _cards = settings.Library.HasCards ? new(settings.Cards) : [];
    internal readonly Dictionary<string, int[]> Matches = [];
    public List<string> Pending { get; } = [];
    public int Unknown { get; private set; }

    public static string FullPath(FoundTune tune, string? root) => Path.GetFullPath(root is null
        ? tune.Path : Path.Combine(root, tune.Path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));

    public bool Includes(FoundTune tune, string? root)
    {
        if (!string.IsNullOrWhiteSpace(Criteria.Composer) && !tune.Author.Contains(Criteria.Composer, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Criteria.HasMusic && !Criteria.HasCards) return true;
        string file = FullPath(tune, root);
        int selected = Songs.GetValueOrDefault(file);
        if (!Criteria.HasCards) return Music(file, selected);
        var known = _cards.GetValueOrDefault(file) ?? [];
        if (selected == 0 && known.Length > 0) selected = known[0].DefaultSong;
        var candidates = known.AsEnumerable();
        if (!known.Any(c => c.Song == selected)) candidates = candidates.Append(new(selected, selected));
        int[] matched = [.. candidates.Where(c => c.Matches(Criteria) && Music(file, c.Song)).Select(c => c.Song)];
        if (matched.Length == 0) return false;
        Matches[file] = matched;
        return true;
    }

    private bool Music(string file, int song)
    {
        if (!Criteria.HasMusic) return true;
        if (facts.Get(file, song) is not { } fact)
        {
            if (Pending.Count < BatchSize && attempted?.Contains(file) != true && !Pending.Contains(file))
            {
                Pending.Add(file);
                Songs[file] = song;
            }
            Unknown++;
            return false;
        }
        double? bpm = fact.Bpm is { } value ? Math.Round(value) : null;
        return (!Criteria.Minimum.HasValue || bpm >= Criteria.Minimum)
            && (!Criteria.Maximum.HasValue || bpm <= Criteria.Maximum)
            && (string.IsNullOrWhiteSpace(Criteria.Key) || string.Equals(fact.Key, Criteria.Key, StringComparison.OrdinalIgnoreCase));
    }
}
