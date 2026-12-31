using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;
using Avalonia.Media;

namespace SidMixMe.Gui;

/// <summary>A tune in the browser's list.</summary>
internal sealed class TuneItem(string file, string title, string detail) : ViewModel, IEquatable<TuneItem>
{
    private string _facts = "";
    private bool _fits;
    private TuneFact? _fact;
    private double? _bpm;
    private string? _key;
    private SongCard? _card;
    private double? _energy;

    public string File => file;
    public string Title => title;
    public string Detail => detail;
    private bool _favourite, _used;
    private int _song;
    public int Song => _song;
    public int? FixedSong { get; init; }
    public string Caption => (_used ? "✓ " : "") + (_song > 0 ? $"#{_song} " : "") + title;
    public IBrush Star => _favourite ? Brushes.Gold : Brushes.SlateGray;
    public string Tip => $"{title}  ·  {detail}\n{file}" + (_used ? "\nAlready in the setlist or timeline" : "") +
        (_card == null ? "" : $"\nRating {_card.Stars}/5  ·  Added {_card.Uses} times  ·  {_card.Tags}".TrimEnd(' ', '·')) +
        (_energy == null ? "" : $"\nEnergy {_energy:P0}") + "\nRight-click to choose a song. Ctrl+Shift+B for group actions.";

    public void ShowDetails(SongCard? card, double? energy)
    {
        Set(ref _card, card, nameof(Tip));
        Set(ref _energy, energy, nameof(Tip));
    }
    public void ShowFlags(bool favourite, bool used, int song)
    {
        if (Set(ref _favourite, favourite, nameof(Star))) Raise(nameof(Tip));
        if (Set(ref _used, used, nameof(Caption))) Raise(nameof(Tip));
        if (Set(ref _song, song, nameof(Song))) Raise(nameof(Caption));
    }

    /// <summary>Tempo and key, empty until they are known.</summary>
    public string Facts { get => _facts; private set => Set(ref _facts, value); }

    /// <summary>It would go well with the tune chosen in the mix.</summary>
    public bool Fits { get => _fits; private set => Set(ref _fits, value); }

    /// <summary>Smaller goes better: tempo and key, then one of them, then the rest.</summary>
    public int Rank { get; private set; } = 3;

    public void Show(TuneFact? fact, double? bpm, string? key)
    {
        // The window checks all rows twice a second, even while the mix is idle.
        if (fact == _fact && bpm == _bpm && key == _key)
            return;
        if (fact != _fact)
            Facts = fact?.Bpm is double found
                ? (fact.Key is null ? $"{found:F0} BPM" : $"{found:F0} BPM  {fact.Key}")
                : fact?.Key ?? "";
        (_fact, _bpm, _key) = (fact, bpm, key);
        bool tempo = fact?.Bpm is double own && bpm is double wanted && Math.Abs(Beats.Fold(wanted / own) - 1) <= 0.08;
        bool keys = MusicKey.Fits(fact?.Key, key);
        Fits = tempo && keys;
        Rank = Fits ? 0 : tempo ? 1 : keys ? 2 : 3;
    }

    public bool Equals(TuneItem? other) => other is not null && (File, Title, Detail, FixedSong) == (other.File, other.Title, other.Detail, other.FixedSong);
    public override bool Equals(object? other) => Equals(other as TuneItem);
    public override int GetHashCode() => HashCode.Combine(File, Title, Detail);
}

/// <summary>Searches HVSC and the user's own folders together.</summary>
internal sealed partial class TuneBrowser(Settings settings) : IDisposable
{
    private HvscSearch? _hvsc;
    private readonly Lock _gate = new();
    private TuneIndex?[] _folders = [];
    private int _pending;
    private CancellationTokenSource _cancel = new();
    internal readonly record struct Row(FoundTune Tune, string File, int? Song);
    private sealed record Results(string Query, LibrarySearch Search, List<Row> Rows, string[] Notes);
    private Results? _sorted;
    private int _generation;

    /// <summary>Raised on a background thread when more can be found than before.</summary>
    public event Action? Grown;

    public bool IsBusy
    {
        get { lock (_gate) return _pending > 0 || _hvsc is { IsComplete: false, Failed: false }; }
    }

    public void Load()
    {
        _cancel.Cancel();
        _cancel = new CancellationTokenSource();
        CancellationToken cancel = _cancel.Token;
        _hvsc?.Dispose();
        HvscSearch? hvsc = null;
        if (settings.HvscFolder is { } root)
        {
            string lengths = Path.Combine(root, "DOCUMENTS", "Songlengths.md5"), stil = Path.Combine(root, "DOCUMENTS", "STIL.txt");
            if (File.Exists(lengths))
                hvsc = new HvscSearch(root, lengths, File.Exists(stil) ? stil : null);
        }
        // Results must follow the configured order, regardless of which disk finishes first.
        string[] folders = [.. settings.Folders.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)];
        lock (_gate)
        {
            _sorted = null;
            _live = null;
            ++_generation;
            _hvsc = hvsc;
            _folders = new TuneIndex?[folders.Length];
            _pending = folders.Length;
        }
        hvsc?.Prepare().ContinueWith(_ => Grown?.Invoke(), cancel, TaskContinuationOptions.None, TaskScheduler.Default);
        foreach ((int slot, string folder) in folders.Index())
        {
            Task.Run(() =>
            {
                TuneIndex? index = null;
                try { index = TuneIndex.FromFolder(folder, cancel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
                lock (_gate)
                {
                    if (cancel.IsCancellationRequested)
                        return;
                    _folders[slot] = index;
                    _pending--;
                }
                Grown?.Invoke();
            }, cancel);
        }
    }

    /// <summary>Bridge selection considers the entire indexed library, independent of the current search page.</summary>
    internal IEnumerable<string> BridgeFiles(CancellationToken cancel)
    {
        HvscSearch? hvsc;
        TuneIndex[] folders;
        lock (_gate)
        {
            hvsc = _hvsc;
            folders = [.. _folders.OfType<TuneIndex>()];
        }
        var matches = new TuneIndex.Matches("", int.MaxValue);
        foreach (var index in folders) matches.Search(index);
        if (hvsc?.Index is { } collection) matches.Search(collection, hvsc.Root);
        else if (hvsc is not null) matches.AddPaths(hvsc.Paths, hvsc.Root);
        foreach (var (tune, root) in matches.Shown)
        {
            cancel.ThrowIfCancellationRequested();
            yield return LibrarySearch.FullPath(tune, root);
        }
    }

    /// <summary>May take a moment; call it on a background thread.</summary>
    public (List<TuneItem> Items, string Status) Find(string query, LibrarySearch? filter = null, bool allPages = false,
        CancellationToken cancel = default, bool paging = false, bool refresh = false, bool allowLive = true)
    {
        cancel.ThrowIfCancellationRequested();
        const int size = LibrarySearch.PageSize;
        int page = Math.Clamp(filter?.Page ?? 0, 0, int.MaxValue / size - 1);
        HvscSearch? hvsc;
        TuneIndex[] folders;
        int pending, failed, generation;
        Results? prior;
        LiveOrder? live;
        lock (_gate)
        {
            prior = _sorted;
            live = _live;
            generation = _generation;
            hvsc = _hvsc;
            folders = [.. _folders.OfType<TuneIndex>()];
            pending = _pending;
            failed = _folders.Length - pending - folders.Length;
        }
        (List<TuneItem>, string) LivePage(LiveOrder order, List<Row> data)
        {
            page = filter!.Page;
            List<string> labels = [.. order.Notes];
            if (filter.Unknown > 0) labels.Add($"{filter.Unknown} without analysis");
            return Show(data, filter.Total, false, labels);
        }
        if (allowLive && (paging || refresh) && !allPages && filter != null && live?.Matches(query, filter) == true &&
            live.Page(filter, cancel) is { } updated)
        {
            filter.Reused = true;
            return LivePage(live, updated);
        }
        if (paging && !allPages && filter is not null && prior is not null &&
            prior.Query == query && filter.SameOrder(prior.Search))
        {
            filter.Reused = true;
            return Show(prior.Rows, prior.Rows.Count, true, [.. prior.Notes]);
        }
        // Keep disk access and search outside the lock so the window can reload immediately.
        bool personal = filter?.Criteria.View is 1 or 2 or 3;
        if (personal)
        {
            folders = [TuneIndex.FromFiles(filter!.PersonalFiles(cancel), cancel)];
            hvsc = null;
            pending = failed = 0;
        }
        TuneIndex? collection = hvsc?.Index;
        bool incremental = allowLive && !personal && !allPages && pending == 0 && failed == 0 && (hvsc is null || collection != null)
            && filter is { Criteria.HasCards: false } && (filter.Criteria.HasMusic ||
                filter.Order is BrowserOrder.BPM or BrowserOrder.Key or BrowserOrder.Energy);
        bool global = incremental || allPages || filter is { Order: not BrowserOrder.Relevance } or { Criteria.HasCards: true };
        bool Include(FoundTune tune, string? root) => incremental
            ? string.IsNullOrWhiteSpace(filter!.Criteria.Composer) || tune.Author.Contains(filter.Criteria.Composer, StringComparison.OrdinalIgnoreCase)
            : filter!.Includes(tune, root);
        var matches = new TuneIndex.Matches(query, global ? int.MaxValue : (page + 1) * size,
            filter is { Criteria.HasFilter: true } ? Include : null, cancel);
        void Search(bool guess)
        {
            foreach (TuneIndex index in folders)
                matches.Search(index, guess: guess);
            if (collection is not null && hvsc is not null)
                matches.Search(collection, hvsc.Root, guess);
        }
        Search(guess: false);
        var notes = new List<string>();
        if (pending > 0) notes.Add("reading folders…");
        if (failed > 0) notes.Add($"{failed} unavailable under Folders…");
        if (hvsc is not null && collection is null)
        {
            try
            {
                matches.AddPaths(hvsc.Paths, hvsc.Root);
                if (hvsc.Note is { Length: > 0 } note) notes.Add(note);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { notes.Add("HVSC unavailable"); }
        }
        else if (hvsc is null && !personal)
        {
            if (settings.HvscFolder is not null) notes.Add("HVSC unavailable");
            else if (folders.Length + pending + failed == 0) notes.Add("choose a folder under Folders…");
        }
        if (matches.Total == 0 && filter?.Unknown is null or 0)
        {
            Search(guess: true);
            if (matches.Total > 0) notes.Add("similar spellings");
        }
        if (incremental)
        {
            var order = new LiveOrder(query, filter!, [.. notes]);
            foreach (var (tune, root) in matches.Shown)
            {
                cancel.ThrowIfCancellationRequested();
                order.Add(tune, LibrarySearch.FullPath(tune, root));
            }
            if (order.Page(filter!, cancel) is { } slice)
            {
                lock (_gate)
                    if (generation == _generation && !cancel.IsCancellationRequested)
                        (_live, _sorted) = (order, null);
                return LivePage(order, slice);
            }
            return Find(query, filter, allPages, cancel, paging, refresh, allowLive: false);
        }
        page = Math.Clamp(page, 0, Math.Max(0, matches.Total - 1) / size);
        List<Row> rows = [];
        foreach ((FoundTune tune, string? root) in global ? matches.Shown : matches.Shown.Skip(page * size).Take(size))
        {
            cancel.ThrowIfCancellationRequested();
            string path = LibrarySearch.FullPath(tune, root);
            if (filter?.Matches.TryGetValue(path, out var songs) == true)
                foreach (int song in songs) rows.Add(new(tune, path, song));
            else rows.Add(new(tune, path, null));
        }
        if (filter is { Order: not BrowserOrder.Relevance })
            rows = filter.Sorted(rows, r => (r.File, r.Song, filter.Order == BrowserOrder.Title ? Title(r) : ""), cancel);
        if (!allPages)
        {
            // Retain a single stable order. Never cache incomplete searches or a growing index.
            bool keep = global && rows.Count > size && pending == 0 && failed == 0 && (hvsc is null || collection != null)
                && filter is { Unknown: 0, Stable: true };
            lock (_gate)
                if (generation == _generation && !cancel.IsCancellationRequested)
                {
                    _live = null;
                        _sorted = keep ? new(query, filter!, rows, [.. notes]) : null;
                }
        }
        if (filter?.Unknown > 0) notes.Add($"{filter.Unknown} without analysis");
        return Show(rows, global ? rows.Count : matches.Total, global, notes);

        (List<TuneItem>, string) Show(List<Row> data, int total, bool complete, List<string> labels)
        {
            if (complete && !allPages && filter?.Anchor is { } anchor &&
                data.FindIndex(r => r.File == anchor.File && r.Song == anchor.Song) is >= 0 and var rank)
                page = rank / size;
            page = Math.Clamp(page, 0, Math.Max(0, total - 1) / size);
            var items = new List<TuneItem>(allPages ? data.Count : Math.Min(data.Count, size));
            int start = complete && !allPages ? page * size : 0;
            int end = allPages ? data.Count : Math.Min(data.Count, start + size);
            for (int i = start; i < end; i++)
            {
                cancel.ThrowIfCancellationRequested();
                Row row = data[i];
                items.Add(new(row.File, Title(row), row.Tune.Credits is { Length: > 0 } credits ? credits :
                    Path.GetFileName(Path.GetDirectoryName(row.File) ?? "").Replace('_', ' ')) { FixedSong = row.Song });
            }
            if (filter != null) (filter.Page, filter.Total) = (page, total);
            string count = total == 1 ? "1 tune" : $"{total:N0} tunes";
            if (total > size && !allPages) count += $", {page * size + 1:N0}–{page * size + items.Count:N0} shown";
            return (items, labels.Count == 0 ? count : $"{count} ({string.Join(", ", labels)})");
        }
    }

    private static string Title(Row row) => row.Tune.Title.Length > 0 ? row.Tune.Title :
        Path.GetFileNameWithoutExtension(row.File).Replace('_', ' ');

    public void Dispose()
    {
        _cancel.Cancel();
        _hvsc?.Dispose();
    }
}
