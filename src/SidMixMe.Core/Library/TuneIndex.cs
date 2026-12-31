using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace SidMixMe.Library;

/// <summary>A tune the search found: its HVSC path and what its header says.</summary>
public sealed record FoundTune(string Path, string Title, string Author, string Released)
{
    /// <summary>"Rob Hubbard, 1985 Elite", empty when the header is not known.</summary>
    public string Credits => Author.Length == 0 ? Released : Released.Length == 0 ? Author : $"{Author}, {Released}";
}

/// <summary>
/// The whole collection by title, author, year, STIL text and path. The headers are
/// read once per HVSC release, tens of thousands of small files, and kept in one
/// file beside the settings.
/// </summary>
public sealed class TuneIndex
{
    private const int FormatVersion = 1;
    private const int HeaderLength = 0x76;
    private const int BlockSize = 5000;

    // A tune's texts as they are searched, best first: a hit in the title or the
    // file name counts more than one in a folder or in STIL.
    private const int Name = 0, Author = 1, Rest = 2, Stil = 3, Fields = 4;

    private readonly FoundTune[] _tunes;
    private readonly string[][] _keys;
    private readonly int[] _years;
    private readonly Lazy<string[]> _words;

    private TuneIndex(FoundTune[] tunes, Dictionary<string, string> stil, CancellationToken cancel = default)
    {
        _tunes = tunes;
        _keys = new string[tunes.Length][];
        _years = new int[tunes.Length];
        Parallel.For(0, tunes.Length, new ParallelOptions { CancellationToken = cancel }, i =>
        {
            FoundTune tune = tunes[i];
            int slash = tune.Path.LastIndexOf('/');
            _keys[i] =
            [
                Key($"{tune.Title} {Path.GetFileNameWithoutExtension(tune.Path[(slash + 1)..])}"),
                Key(tune.Author),
                Key($"{tune.Released} {tune.Path[..Math.Max(slash, 0)]}"),
                stil.TryGetValue(tune.Path, out string? text) ? Key(text) : " ",
            ];
            _years[i] = tune.Released.Length >= 4 && int.TryParse(tune.Released.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int year) ? year : 0;
        });
        _words = new Lazy<string[]>(() => [.. _keys.SelectMany(keys => (keys[Name] + keys[Author]).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(word => word.Length > 3).Distinct()]);
    }

    public int Count => _tunes.Length;

    // ---- finding -----------------------------------------------------------

    /// <param name="Field">The one field it has to be in, -1 for any.</param>
    /// <param name="Texts">Any of these will do; one with blanks around it is a whole word.</param>
    /// <param name="Guesses">Words one typing error away, looked for in names alone.</param>
    private sealed record Term(int Field, string[] Texts, string[] Guesses);

    /// <summary>
    /// The tunes with every word of the query, best matches first. author:, title:
    /// and stil: tie a word to a field; year:1987 and 1985-1989 look at the year
    /// alone. A Roman number finds its digit and the other way round. When nothing
    /// matches, words one typing error away count as well.
    /// </summary>
    public (List<FoundTune> Shown, int Total) Find(string query, int max)
    {
        var matches = new Matches(query, max);
        matches.Search(this);
        if (matches.Total == 0)
            matches.Search(this, guess: true);
        return ([.. matches.Shown.Select(hit => hit.Tune)], matches.Total);
    }

    private static (List<Term> Terms, int From, int To) Parse(string query)
    {
        List<Term> terms = [];
        int from = 0, to = int.MaxValue;
        foreach (string word in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = word.IndexOf(':');
            string prefix = colon > 0 ? word[..colon].ToLowerInvariant() : string.Empty;
            string value = word[(colon + 1)..];
            if ((prefix is "year" or "" || colon <= 0) && Years(value, needRange: prefix != "year") is (int first, int last))
            {
                (from, to) = (Math.Max(from, first), Math.Min(to, last));
                continue;
            }

            int field = prefix switch { "title" or "name" => Name, "author" or "by" => Author, "stil" => Stil, _ => -1 };
            foreach (string part in Key(field >= 0 || prefix == "year" ? value : word).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                terms.Add(new Term(field, Spellings(part), []));
        }

        return (terms, from, to);
    }

    /// <summary>One ranking across the collection and all personal folders.
    /// Only try spelling suggestions if the query itself found nothing anywhere.</summary>
    internal sealed class Matches(string query, int max, Func<FoundTune, string?, bool>? include = null, CancellationToken cancel = default)
    {
        private readonly (List<Term> Terms, int From, int To) _query = Parse(query);

        // A SID title has at most 32 characters. Shorter matches first, then
        // author, path and STIL. Keep ties in the order of the library, without
        // collecting and sorting tens of thousands of hits for a single letter.
        private const int Longest = 32;
        internal readonly record struct Hit(FoundTune Tune, string? Root);
        private readonly List<Hit>?[] _ranks = new List<Hit>?[Longest + Fields];
        public int Total { get; private set; }
        public IEnumerable<Hit> Shown => _ranks.OfType<List<Hit>>().SelectMany(r => r).Take(max);

        public void AddPaths(HvscPathList paths, string root)
        {
            (List<string> shown, int total) = paths.Find(query, include is null ? max : int.MaxValue, cancel);
            if (include is null) Total += total;
            foreach (string path in shown)
            {
                cancel.ThrowIfCancellationRequested();
                var tune = new FoundTune(path, "", "", "");
                if (include is not null)
                {
                    if (!include(tune, root)) continue;
                    Total++;
                }
                Add(tune, root, Longest + Rest);
            }
        }

        private void Add(FoundTune tune, string? root, int rank)
        {
            var group = _ranks[rank] ??= [];
            if (group.Count < max)
                group.Add(new Hit(tune, root));
        }

        private static int TitleRank(FoundTune tune)
        {
            int length = tune.Title.Length;
            if (length == 0)
                length = Path.GetFileNameWithoutExtension(tune.Path.AsSpan()).Length;
            return Math.Min(length, Longest);
        }

        public void Search(TuneIndex index, string? root = null, bool guess = false)
        {
            cancel.ThrowIfCancellationRequested();
            (List<Term> terms, int from, int to) = _query;
            if (guess)
            {
                terms = [.. terms.Select(term => term.Field > Author ? term : term with { Guesses = [.. index.Similar(term.Texts[0])] })];
                if (!terms.Any(t => t.Guesses.Length != 0))
                    return;
            }
            if (terms.Count == 0 && from == 0 && to == int.MaxValue)
            {
                if (include is not null)
                {
                    foreach (FoundTune tune in index._tunes)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!include(tune, root)) continue;
                        Total++;
                        Add(tune, root, 0);
                    }
                    return;
                }
                Total += index.Count;
                for (int i = 0; i < Math.Min(index.Count, max); i++)
                {
                    if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
                    Add(index._tunes[i], root, 0);
                }
                return;
            }

            byte[] found = ArrayPool<byte>.Shared.Rent(index.Count);
            try
            {
                // Guesses at a misspelt word can mean hundreds of comparisons per tune.
                if (index.Count < 1024)
                    Scan(0, index.Count);
                else
                    Parallel.ForEach(Partitioner.Create(0, index.Count),
                        new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = 8 }, part => Scan(part.Item1, part.Item2));

                void Scan(int start, int end)
                {
                    for (int i = start; i < end; i++)
                    {
                        if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
                        found[i] = (byte)index.RankOf(i, terms, from, to);
                    }
                }

                for (int i = 0; i < index.Count; i++)
                {
                    if ((i & 255) == 0) cancel.ThrowIfCancellationRequested();
                    int rank = found[i];
                    if (rank == Fields)
                        continue;
                    FoundTune tune = index._tunes[i];
                    if (include is not null && !include(tune, root)) continue;
                    Total++;
                    int group = rank == Name ? TitleRank(tune) : Longest + rank;
                    Add(tune, root, terms.Count == 0 ? 0 : group);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(found); }
        }
    }

    /// <summary>The field that holds the tune's worst word, <see cref="Fields"/> when one is missing.</summary>
    private int RankOf(int tune, List<Term> terms, int from, int to)
    {
        if ((from > 0 || to < int.MaxValue) && (_years[tune] == 0 || _years[tune] < from || _years[tune] > to))
            return Fields;

        int rank = 0;
        foreach (Term term in terms)
        {
            rank = Math.Max(rank, FieldOf(_keys[tune], term));
            if (rank == Fields)
                break;
        }
        return rank;
    }

    private static int FieldOf(string[] keys, Term term)
    {
        for (int field = Math.Max(term.Field, 0); field < (term.Field < 0 ? Fields : term.Field + 1); field++)
        {
            foreach (string text in term.Texts)
            {
                if (keys[field].Contains(text, StringComparison.Ordinal))
                    return field;
            }
            if (field > Author)
                continue;
            foreach (string text in term.Guesses)
            {
                if (keys[field].Contains(text, StringComparison.Ordinal))
                    return field;
            }
        }
        return Fields;
    }

    /// <summary>"1987" or "1985-1989"; a bare year without a range stays a word, for a title may hold it.</summary>
    private static (int First, int Last)? Years(string text, bool needRange)
    {
        static int? Year(string s) => s.Length == 4 && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int year) ? year : null;

        string[] ends = text.Split('-');
        return ends.Length == 2 && Year(ends[0]) is int first && Year(ends[1]) is int last ? (first, last)
            : !needRange && Year(text) is int only ? (only, only)
            : null;
    }

    private static readonly string[] Roman = ["", "", "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix"];

    private static string[] Spellings(string word)
    {
        int roman = Array.IndexOf(Roman, word, 2);
        return roman > 0 ? [word, $" {roman} "]
            : word.Length == 1 && word[0] is >= '2' and <= '9' ? [$" {word} ", $" {Roman[word[0] - '0']} "]
            : [word];
    }

    private IEnumerable<string> Similar(string word) =>
        word.Length < 4 || word.Contains(' ') ? [] : _words.Value.Where(other => OneErrorApart(word, other)).Select(other => $" {other} ");

    /// <summary>One letter wrong, missing or too many, or two neighbours swapped.</summary>
    internal static bool OneErrorApart(string a, string b)
    {
        if (a.Length > b.Length)
            (a, b) = (b, a);
        if (b.Length - a.Length > 1)
            return false;

        int i = a.AsSpan().CommonPrefixLength(b);
        ReadOnlySpan<char> restA = a.AsSpan(i), restB = b.AsSpan(i);
        if (a.Length < b.Length)
            return restA.SequenceEqual(restB[1..]);
        return restA.Length == 0 || restA[1..].SequenceEqual(restB[1..])
            || (restA.Length > 1 && restA[0] == restB[1] && restA[1] == restB[0] && restA[2..].SequenceEqual(restB[2..]));
    }

    /// <summary>Lower-case words between single blanks, without accents and punctuation.</summary>
    private static string Key(string text)
    {
        var key = new StringBuilder(" ", text.Length + 2);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
                key.Append(char.ToLowerInvariant(c));
            else if (c != '\'' && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && key[^1] != ' ')
                key.Append(' ');
        }
        if (key[^1] != ' ')
            key.Append(' ');
        return key.ToString();
    }

    // ---- building ----------------------------------------------------------

    /// <summary>
    /// Reads the index of a collection from its file, or builds it from the tunes and
    /// writes that file. <paramref name="progress"/> hears how much is done, 0 to 1.
    /// </summary>
    public static TuneIndex Load(string root, string songLengthsPath, string? stilPath, Action<double>? progress, CancellationToken cancel, string? cacheFile = null)
    {
        cancel.ThrowIfCancellationRequested();
        cacheFile ??= Path.Combine(AppFolders.Data, "hvsc-index.bin");
        var info = new FileInfo(songLengthsPath);
        string stamp = $"{FormatVersion}|{Path.GetFullPath(root)}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";

        FoundTune[] tunes = ReadCache(cacheFile, stamp) ?? [];
        HvscPathList paths = HvscDatabaseIndex.GetPathList(songLengthsPath);
        while (tunes.Length < paths.Count)
        {
            // Files not read lately come at a few hundred a second where a virus
            // scanner looks at each, minutes for all of HVSC. What is read is saved
            // block by block, so a player closed meanwhile goes on from there.
            tunes = [.. tunes, .. ReadHeaders(root, paths, tunes.Length, Math.Min(BlockSize, paths.Count - tunes.Length), progress, cancel)];
            WriteCache(cacheFile, stamp, tunes);
        }
        cancel.ThrowIfCancellationRequested();
        var index = new TuneIndex(tunes, stilPath is null ? [] : ReadStil(stilPath));
        cancel.ThrowIfCancellationRequested();
        _ = index._words.Value;   // here, in the background: the first misspelt word waited a second for them
        return index;
    }

    /// <summary>The index of an ordinary folder. Its tunes carry their full file names.</summary>
    public static TuneIndex FromFolder(string folder, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        string[] files = [.. Directory.EnumerateFiles(folder, "*.sid", options).Select(file =>
        {
            cancel.ThrowIfCancellationRequested();
            return file.Replace('\\', '/');
        })];
        var tunes = new FoundTune[files.Length];
        Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel },
            () => new byte[HeaderLength], (i, _, header) =>
            {
                tunes[i] = ReadHeader(string.Empty, files[i], header);
                return header;
            }, _ => { });
        return new TuneIndex(tunes, []);
    }

    internal static TuneIndex FromFiles(IEnumerable<string> paths, CancellationToken cancel = default)
    {
        var buffer = new byte[HeaderLength];
        List<FoundTune> files = [];
        foreach (string path in paths)
        {
            cancel.ThrowIfCancellationRequested();
            if (File.Exists(path)) files.Add(ReadHeader("", path.Replace('\\', '/'), buffer));
        }
        return new TuneIndex([.. files], [], cancel);
    }

    private static FoundTune[] ReadHeaders(string root, HvscPathList paths, int first, int count, Action<double>? progress, CancellationToken cancel)
    {
        var tunes = new FoundTune[count];
        int done = 0;

        // The files are what takes the time, and the music must not wait for them.
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel };
        Parallel.For(0, tunes.Length, options, () => new byte[HeaderLength], (i, _, header) =>
        {
            tunes[i] = ReadHeader(root, paths[first + i], header);
            int read = Interlocked.Increment(ref done);
            if (read % 100 == 0)
                progress?.Invoke((double)(first + read) / paths.Count);
            return header;
        }, _ => { });
        return tunes;
    }

    private static FoundTune ReadHeader(string root, string path, byte[] header)
    {
        try
        {
            using var file = new FileStream(root.Length == 0 ? path : Path.Combine(root, path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            if (file.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false) == HeaderLength && header.AsSpan(1).StartsWith("SID"u8))
                return new FoundTune(path, Text(header, 0x16), Text(header, 0x36), Text(header, 0x56));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Found by its path alone.
        }
        return new FoundTune(path, string.Empty, string.Empty, string.Empty);
    }

    private static string Text(byte[] header, int start)
    {
        ReadOnlySpan<byte> field = header.AsSpan(start, 32);
        int end = field.IndexOf((byte)0);
        return SidCharset.ForDisplay(Encoding.Latin1.GetString(end < 0 ? field : field[..end])).Trim();
    }

    /// <summary>Each tune's STIL entry by its path; folder comments are left out.</summary>
    private static Dictionary<string, string> ReadStil(string stilPath)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            string? path = null;
            var text = new StringBuilder();
            foreach (string line in File.ReadLines(stilPath, SidCharset.HvscDocuments).Append("/"))
            {
                if (!HvscDatabaseIndex.IsStilEntryBoundary(line))
                {
                    text.Append(line).Append(' ');
                    continue;
                }
                if (path is not null)
                    entries.TryAdd(path, text.ToString());
                text.Clear();
                path = line.TrimEnd() is ['/', .., not '/'] tune ? tune : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The search goes without it.
        }
        return entries;
    }

    private static FoundTune[]? ReadCache(string file, string stamp)
    {
        try
        {
            using var reader = new BinaryReader(new BufferedStream(File.OpenRead(file), 1 << 16));
            if (reader.ReadString() != stamp)
                return null;
            var tunes = new FoundTune[reader.ReadInt32()];
            for (int i = 0; i < tunes.Length; i++)
                tunes[i] = new FoundTune(reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString());
            return tunes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    private static void WriteCache(string file, string stamp, FoundTune[] tunes)
    {
        string temporary = $"{file}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var writer = new BinaryWriter(new BufferedStream(File.Create(temporary), 1 << 16)))
            {
                writer.Write(stamp);
                writer.Write(tunes.Length);
                foreach (FoundTune tune in tunes)
                {
                    writer.Write(tune.Path);
                    writer.Write(tune.Title);
                    writer.Write(tune.Author);
                    writer.Write(tune.Released);
                }
            }
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Built again next time.
            try { File.Delete(temporary); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
        }
    }
}
