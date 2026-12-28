using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

/// <summary>A tune in the browser's list.</summary>
internal sealed class TuneItem(string file, string title, string detail) : ViewModel, IEquatable<TuneItem>
{
    private string _facts = "";
    private bool _fits;

    public string File => file;
    public string Title => title;
    public string Detail => detail;

    /// <summary>Tempo and key, empty until they are known.</summary>
    public string Facts { get => _facts; private set => Set(ref _facts, value); }

    /// <summary>It would go well with the tune chosen in the mix.</summary>
    public bool Fits { get => _fits; private set => Set(ref _fits, value); }

    /// <summary>Smaller goes better: tempo and key, then one of them, then the rest.</summary>
    public int Rank { get; private set; } = 3;

    public void Show(TuneFact? fact, double? bpm, string? key)
    {
        Facts = fact is null ? "" : string.Join("  ", new[] { fact.Bpm is double found ? $"{found:F0} BPM" : null, fact.Key }.OfType<string>());
        bool tempo = fact?.Bpm is double own && bpm is double wanted && Math.Abs(Beats.Fold(wanted / own) - 1) <= 0.08;
        bool keys = MusicKey.Fits(fact?.Key, key);
        Fits = tempo && keys;
        Rank = Fits ? 0 : tempo ? 1 : keys ? 2 : 3;
    }

    public bool Equals(TuneItem? other) => other is not null && (File, Title, Detail) == (other.File, other.Title, other.Detail);
    public override bool Equals(object? other) => Equals(other as TuneItem);
    public override int GetHashCode() => HashCode.Combine(File, Title, Detail);
}

/// <summary>Searches HVSC and the user's own folders together.</summary>
internal sealed class TuneBrowser(Settings settings) : IDisposable
{
    private const int MaxShown = 400;

    private HvscSearch? _hvsc;
    private readonly Dictionary<string, TuneIndex?> _folders = [];
    private CancellationTokenSource _cancel = new();


    /// <summary>Raised on a background thread when more can be found than before.</summary>
    public event Action? Grown;

    public bool IsBusy => _hvsc is { IsComplete: false, Failed: false };

    public void Load()
    {
        _cancel.Cancel();
        _cancel = new CancellationTokenSource();
        CancellationToken cancel = _cancel.Token;
        _hvsc?.Dispose();
        _hvsc = null;
        lock (_folders) _folders.Clear();

        if (settings.HvscFolder is { } root)
        {
            string lengths = Path.Combine(root, "DOCUMENTS", "Songlengths.md5"), stil = Path.Combine(root, "DOCUMENTS", "STIL.txt");
            if (File.Exists(lengths))
            {
                _hvsc = new HvscSearch(root, lengths, File.Exists(stil) ? stil : null);
                _hvsc.Prepare().ContinueWith(_ => Grown?.Invoke(), cancel, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
        foreach (string folder in settings.Folders)
        {
            Task.Run(() =>
            {
                TuneIndex? index = null;
                try { index = TuneIndex.FromFolder(folder, cancel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                if (cancel.IsCancellationRequested)
                    return;
                lock (_folders) _folders[folder] = index;
                Grown?.Invoke();
            }, cancel);
        }
    }

    /// <summary>May take a moment; call it on a background thread.</summary>
    public (List<TuneItem> Items, string Status) Find(string query)
    {
        var items = new List<TuneItem>();
        int total = 0;
        lock (_folders)
        {
            foreach (TuneIndex index in _folders.Values.OfType<TuneIndex>())
            {
                (List<FoundTune> shown, int count) = index.Find(query, MaxShown);
                total += count;
                items.AddRange(shown.Select(tune => Item(tune, tune.Path)));
            }
        }
        string note = "";
        if (_hvsc is { } hvsc)
        {
            (List<FoundTune> shown, int count) = hvsc.Find(query, MaxShown);
            total += count;
            items.AddRange(shown.Select(tune => Item(tune, Path.Combine(hvsc.Root, tune.Path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)))));
            note = hvsc.Note;
        }
        else
            note = "no HVSC yet: choose it under Folders…";
        string count2 = total > items.Count || items.Count > MaxShown ? $"{total:N0} tunes, the first {Math.Min(items.Count, MaxShown)} shown" : $"{total:N0} tunes";
        return ([.. items.Take(MaxShown)], note.Length > 0 ? $"{count2} ({note})" : count2);
    }

    private static TuneItem Item(FoundTune tune, string file) => new(file,
        tune.Title.Length > 0 ? tune.Title : Path.GetFileNameWithoutExtension(file).Replace('_', ' '),
        tune.Credits.Length > 0 ? tune.Credits : Path.GetFileName(Path.GetDirectoryName(file) ?? "").Replace('_', ' '));

    public void Dispose()
    {
        _cancel.Cancel();
        _hvsc?.Dispose();
    }
}
