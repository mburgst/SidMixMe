using System.Text.Json.Serialization;
using SidMixMe.Library;

namespace SidMixMe.Gui;

internal enum BrowserOrder { Relevance, Title, BPM, Key, Energy, Rating, Uses, LastUsed }

internal sealed record LibraryCriteria(int View = 0, string Composer = "", int? Minimum = null, int? Maximum = null, string Key = "",
    int Rating = 0, string Tag = "", bool Unused = false, string? Crate = null)
{
    [JsonIgnore] public bool HasMusic => Minimum.HasValue || Maximum.HasValue || !string.IsNullOrWhiteSpace(Key);
    [JsonIgnore] public bool HasCards => Rating > 0 || !string.IsNullOrWhiteSpace(Tag) || Unused || Crate is not null;
    [JsonIgnore] public bool HasFilter => HasMusic || HasCards || !string.IsNullOrWhiteSpace(Composer);
}

/// <summary>One snapshot per search. Filter the entire index before ranking the first page.</summary>
internal sealed class LibrarySearch(Settings settings, TuneFacts facts, int page = 0,
    HashSet<(string File, int Song)>? attempted = null)
{
    public const int PageSize = 400;
    public const int BatchSize = 200;
    public int Page { get; set; } = page;
    public int Total { get; set; }
    public LibraryCriteria Criteria { get; } = settings.Library;
    internal BrowserOrder Order { get; init; } = settings.BrowserOrder;
    internal bool Descending { get; init; } = settings.BrowserDescending;
    private readonly string[] _personal = settings.Library.View switch
    {
        1 => [.. settings.Favourites], 2 => [.. settings.ListeningHistory],
        _ => []
    };
    private readonly string? _preferred = settings.CrateSource;
    // Keep the selected copy when a package, another folder or a backup contains
    // the same SID. Pick an existing fallback without removing any missing links.
    public string[] Personal => Criteria.View != 3 ? _personal :
        [.. _cards.Files.Where(p => _cards.Records.TryGetValue(p.Value, out var songs) && songs.Any(c => c.Matches(Criteria)))
            .OrderByDescending(p => p.Key == _preferred).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Where(p => File.Exists(p.Key)).DistinctBy(p => p.Value).Select(p => p.Key)];
    public Dictionary<string, int> Songs { get; } = new(settings.Songs);
    private readonly CardIndex _cards = settings.Catalogue.Snapshot();
    internal readonly Dictionary<string, int[]> Matches = [];
    public List<(string File, int Song)> Pending { get; } = [];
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
        var known = _cards.Songs(file, facts.Content(file));
        if (known.Length == 0 && (Criteria.Rating > 0 || !string.IsNullOrWhiteSpace(Criteria.Tag) || Criteria.Crate != null))
            return false;
        if (selected == 0 && known.Length > 0) selected = known[0].DefaultSong;
        var candidates = known.AsEnumerable();
        if (!known.Any(c => c.Song == selected)) candidates = candidates.Append(new(selected, selected));
        int[] matched = [.. candidates.Where(c => c.Matches(Criteria) && Music(file, c.Song)).Select(c => c.Song)];
        if (matched.Length == 0) return false;
        Matches[file] = matched;
        return true;
    }

    internal List<TuneItem> Sorted(IEnumerable<TuneItem> items)
    {
        int Song(TuneItem item) => item.FixedSong ?? Songs.GetValueOrDefault(item.File);
        SongCard? Card(TuneItem item) => _cards.Card(item.File, Song(item), facts.Content(item.File));
        IComparable? Value(TuneItem item) => Order switch
        {
            BrowserOrder.Title => item.Title,
            BrowserOrder.BPM => facts.Get(item.File, Song(item))?.Bpm,
            BrowserOrder.Key => facts.Get(item.File, Song(item))?.Key,
            BrowserOrder.Energy => facts.Energy(item.File, Song(item)),
            BrowserOrder.Rating => Card(item)?.Stars ?? 0,
            BrowserOrder.Uses => Card(item)?.Uses ?? 0,
            BrowserOrder.LastUsed => Card(item)?.LastUsed,
            _ => null
        };
        if (Order == BrowserOrder.Relevance) return [.. items];
        var known = items.Select(item => (Row: item, SortKey: Value(item))).OrderBy(x => x.SortKey == null);
        var sorted = Descending ? known.ThenByDescending(x => x.SortKey) : known.ThenBy(x => x.SortKey);
        return [.. sorted.Select(x => x.Row)];
    }

    private bool Music(string file, int song)
    {
        if (!Criteria.HasMusic) return true;
        if (facts.Get(file, song) is not { } fact)
        {
            if (Pending.Count < BatchSize && attempted?.Contains((file, song)) != true && !Pending.Contains((file, song)))
                Pending.Add((file, song));
            Unknown++;
            return false;
        }
        double? bpm = fact.Bpm is { } value ? Math.Round(value) : null;
        return (!Criteria.Minimum.HasValue || bpm >= Criteria.Minimum)
            && (!Criteria.Maximum.HasValue || bpm <= Criteria.Maximum)
            && (string.IsNullOrWhiteSpace(Criteria.Key) || string.Equals(fact.Key, Criteria.Key, StringComparison.OrdinalIgnoreCase));
    }
}
