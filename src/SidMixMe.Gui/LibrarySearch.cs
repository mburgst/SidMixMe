using System.Text.Json.Serialization;
using SidMixMe.Library;

namespace SidMixMe.Gui;

internal sealed record LibraryCriteria(int View = 0, string Composer = "", int? Minimum = null, int? Maximum = null, string Key = "")
{
    [JsonIgnore] public bool HasMusic => Minimum.HasValue || Maximum.HasValue || !string.IsNullOrWhiteSpace(Key);
    [JsonIgnore] public bool HasFilter => HasMusic || !string.IsNullOrWhiteSpace(Composer);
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
        1 => [.. settings.Favourites], 2 => [.. settings.ListeningHistory], _ => []
    };
    public Dictionary<string, int> Songs { get; } = new(settings.Songs);
    public List<string> Pending { get; } = [];
    public int Unknown { get; private set; }

    public static string FullPath(FoundTune tune, string? root) => Path.GetFullPath(root is null
        ? tune.Path : Path.Combine(root, tune.Path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));

    public bool Includes(FoundTune tune, string? root)
    {
        if (!string.IsNullOrWhiteSpace(Criteria.Composer) && !tune.Author.Contains(Criteria.Composer, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Criteria.HasMusic) return true;
        string file = FullPath(tune, root);
        if (facts.Get(file, Songs.GetValueOrDefault(file)) is not { } fact)
        {
            if (Pending.Count < BatchSize && attempted?.Contains(file) != true) Pending.Add(file);
            Unknown++;
            return false;
        }
        double? bpm = fact.Bpm is { } value ? Math.Round(value) : null;
        return (!Criteria.Minimum.HasValue || bpm >= Criteria.Minimum)
            && (!Criteria.Maximum.HasValue || bpm <= Criteria.Maximum)
            && (string.IsNullOrWhiteSpace(Criteria.Key) || string.Equals(fact.Key, Criteria.Key, StringComparison.OrdinalIgnoreCase));
    }
}
