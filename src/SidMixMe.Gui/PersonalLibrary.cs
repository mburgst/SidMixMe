using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SidMixMe.Gui;

// Read-only search snapshots share the maps. A single rating change replaces
// only its SID's short song array. Aliases never duplicate the song records.
internal readonly record struct CardIndex(ImmutableDictionary<string, string> Files,
    ImmutableDictionary<string, SongCard[]> Records)
{
    internal SongCard[] Songs(string path, string? content = null) =>
        (content ?? Files.GetValueOrDefault(path)) is { } id && Records.TryGetValue(id, out var songs) ? songs : [];

    internal SongCard? Card(string path, int song, string? content = null)
    {
        foreach (var c in Songs(path, content))
            if (c.Song == (song > 0 ? song : c.DefaultSong)) return c;
        return null;
    }

    internal Dictionary<string, SongCard[]> ByPath()
    {
        var records = Records;
        return Files.ToDictionary(k => k.Key, k => records.GetValueOrDefault(k.Value) ?? []);
    }
}

internal sealed record PortableLibrary(int Version, Dictionary<string, SongCard[]> Records, Crate[] Lists);

// The local file uses SQLite transactions. Only plain, validated metadata
// crosses machines. A portable import can never instruct us to read a path.
internal sealed class PersonalLibrary
{
    internal const string FileName = "library.sqlite";
    private ImmutableDictionary<string, string> _files = ImmutableDictionary.Create<string, string>(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private ImmutableDictionary<string, SongCard[]> _records = ImmutableDictionary<string, SongCard[]>.Empty;
    private readonly HashSet<string> _links = [];
    private readonly HashSet<string> _changed = [];
    private Crate[] _saved = [];

    internal CardIndex Snapshot() => new(_files, _records);
    internal int Unresolved => _records.Keys.Count(k => k.StartsWith(':'));
    internal static bool IsError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or SqliteException or ArgumentException;

    internal static bool Valid(SongCard c) => c is { Song: > 0 and <= 256, Stars: >= 0 and <= 5,
        Tags: { Length: <= 4096 }, Notes: { Length: <= 16384 }, Uses: >= 0 } &&
        (c.Crates is null || c.Crates.All(n => n is { Length: > 0 and <= 48 }));

    internal static bool Valid(Crate c) => c is { Name.Length: > 0 and <= 48, Query: not null } &&
        !string.IsNullOrWhiteSpace(c.Name) && (c.Rule is null ||
        c.Rule is { View: >= 0 and <= 2, Rating: >= 0 and <= 5, Tag: not null, Key: not null, Composer: not null });

    private static bool Content(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigit);

    internal void Set(string file, string? content, SongCard card, bool merge = false)
    {
        string id = content ?? _files.GetValueOrDefault(file) ?? ":" + file;
        if (content is not null) Observe(file, id);
        Change(id, card, merge);
        Link(file, id);
    }

    private void Change(string id, SongCard card, bool merge)
    {
        var songs = _records.GetValueOrDefault(id) ?? [];
        if (merge && songs.FirstOrDefault(c => c.Song == card.Song) is { } old)
        {
            string Join(string a, string b, char separator, int limit)
            {
                string combined = string.Join(separator == ',' ? ", " : "\n", a.Split(separator).Concat(b.Split(separator))
                    .Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
                if (combined.Length > limit) throw new InvalidDataException("Combined notes or tags are too long.");
                return combined;
            }
            card = old with
            {
                Tags = Join(old.Tags, card.Tags, ',', 4096), Notes = Join(old.Notes, card.Notes, '\n', 16384),
                Crates = [.. (old.Crates ?? []).Union(card.Crates ?? [], StringComparer.OrdinalIgnoreCase)],
                Uses = Math.Max(old.Uses, card.Uses), Stars = Math.Max(old.Stars, card.Stars),
                LastUsed = old.LastUsed is null || card.LastUsed > old.LastUsed ? card.LastUsed : old.LastUsed
            };
        }
        _records = _records.SetItem(id, [.. songs.Where(s => s.Song != card.Song).Append(card).OrderBy(s => s.Song)]);
        _changed.Add(id);
    }

    internal void Unlink(string name)
    {
        foreach (var (id, cards) in _records)
            foreach (var c in cards)
                if (c.Crates?.Contains(name, StringComparer.OrdinalIgnoreCase) == true)
                    Change(id, c with { Crates = [.. c.Crates.Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase))] }, false);
    }

    private void Link(string file, string id)
    {
        if (_files.GetValueOrDefault(file) == id) return;
        _files = _files.SetItem(file, id);
        _links.Add(file);
    }

    // Hash comes from the same bytes as the analysis. A replacement at the
    // old path must neither inherit the rating nor erase the old SID's data.
    internal void Observe(string file, string hash)
    {
        string? previous = _files.GetValueOrDefault(file);
        if (hash == previous) return;
        if (previous != null && previous.StartsWith(':') && _records.TryGetValue(previous, out var missing))
        {
            // An unusually large pair of notes must not crash the background
            // scanner. Leave this alias unresolved and preserve both originals.
            var before = _records;
            try { foreach (var c in missing) Change(hash, c, true); }
            catch (InvalidDataException) { _records = before; return; }
            _records = _records.Remove(previous);
            _changed.Add(previous);
        }
        if (_records.ContainsKey(hash)) Link(file, hash);
        else if (previous != null) { _files = _files.Remove(file); _links.Add(file); }
    }

    private static SqliteConnection Connect(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 1
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    internal static PersonalLibrary Open(string root, out List<Crate> names, out bool recovered)
    {
        recovered = false;
        string path = Path.Combine(root, FileName);
        if (!File.Exists(path) && !File.Exists(path + ".bak")) { names = []; return new(); }
        PersonalLibrary store;
        try { store = Read(path); }
        catch (Exception e) when ((e is InvalidDataException or JsonException or SqliteException { SqliteErrorCode: 11 or 26 }
            || !File.Exists(path)) && File.Exists(path + ".bak"))
        {
            store = Read(path + ".bak");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(path + ".bak", temp);
                if (File.Exists(path)) File.Replace(temp, path, path + "." + Guid.NewGuid().ToString("N") + ".damaged");
                else File.Move(temp, path);
                recovered = true;
            }
            finally { File.Delete(temp); }
        }
        names = [.. store._saved];
        return store;
    }

    private static PersonalLibrary Read(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException();
        if (new FileInfo(path).Length == 0) throw new InvalidDataException("Empty library.");
        using var db = Connect(path);
        using var q = db.CreateCommand();
        q.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(q.ExecuteScalar()) > 1) throw new IOException("This library requires a newer SidMixMe.");
        q.CommandText = "PRAGMA quick_check";
        if (q.ExecuteScalar() as string != "ok") throw new InvalidDataException("Invalid library.");
        q.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('songs','files','lists')";
        if (Convert.ToInt32(q.ExecuteScalar()) != 3) throw new InvalidDataException("Incomplete library.");
        var result = new PersonalLibrary();
        q.CommandText = "SELECT content, songs FROM songs";
        using (var rows = q.ExecuteReader())
            while (rows.Read())
            {
                string id = rows.GetString(0);
                if (JsonSerializer.Deserialize<SongCard[]>(rows.GetString(1)) is not { } songs || !songs.All(Valid))
                    throw new InvalidDataException("Invalid song data.");
                result._records = result._records.SetItem(id, songs);
            }
        q.CommandText = "SELECT file, content FROM files";
        using (var rows = q.ExecuteReader())
            while (rows.Read()) result._files = result._files.SetItem(rows.GetString(0), rows.GetString(1));
        q.CommandText = "SELECT data FROM lists WHERE id=1";
        if (q.ExecuteScalar() is string lists)
        {
            result._saved = JsonSerializer.Deserialize<Crate[]>(lists) ?? [];
            if (!result._saved.All(Valid)) throw new InvalidDataException("Invalid playlist.");
        }
        return result;
    }

    internal void Save(string root, List<Crate> lists)
    {
        if (_links.Count + _changed.Count == 0 && _saved.SequenceEqual(lists)) return;
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, FileName);
        using var db = Connect(path);
        using var transaction = db.BeginTransaction();
        using var q = db.CreateCommand();
        q.Transaction = transaction;
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS songs(content TEXT PRIMARY KEY, songs TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS files(file TEXT PRIMARY KEY, content TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS lists(id INTEGER PRIMARY KEY, data TEXT NOT NULL);
            PRAGMA user_version=1;
            """;
        q.ExecuteNonQuery();
        void Store(string table, string key, string value, IEnumerable<string> dirty, Func<string, string?> get)
        {
            using var change = db.CreateCommand();
            change.Transaction = transaction;
            change.CommandText = $"INSERT OR REPLACE INTO {table}({key},{value}) VALUES ($key,$value)";
            var k = change.Parameters.Add("$key", SqliteType.Text);
            var v = change.Parameters.Add("$value", SqliteType.Text);
            foreach (string entry in dirty)
            {
                if (get(entry) is { } data)
                {
                    k.Value = entry;
                    v.Value = data;
                    change.ExecuteNonQuery();
                }
                else
                {
                    q.CommandText = $"DELETE FROM {table} WHERE {key}=$key";
                    q.Parameters.Clear();
                    q.Parameters.AddWithValue("$key", entry);
                    q.ExecuteNonQuery();
                }
            }
        }
        Store("songs", "content", "songs", _changed, id => _records.TryGetValue(id, out var a) ? JsonSerializer.Serialize(a) : null);
        Store("files", "file", "content", _links, _files.GetValueOrDefault);
        if (!_saved.SequenceEqual(lists))
        {
            q.CommandText = "INSERT OR REPLACE INTO lists(id, data) VALUES (1,$value)";
            q.Parameters.Clear();
            q.Parameters.AddWithValue("$value", JsonSerializer.Serialize(lists));
            q.ExecuteNonQuery();
        }
        transaction.Commit();
        _links.Clear();
        _changed.Clear();
        _saved = [.. lists];

        // A consistent snapshot once per day, never a copy of an open journal.
        string backup = path + ".bak";
        if (File.GetLastWriteTimeUtc(backup) >= DateTime.UtcNow.AddDays(-1)) return;
        string temp = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var dest = Connect(temp)) db.BackupDatabase(dest);
            File.Move(temp, backup, true);
        }
        finally { File.Delete(temp); }
    }

    internal PortableLibrary Export(List<Crate> lists) => new(1,
        _records.Where(p => Content(p.Key)).ToDictionary(), [.. lists]);

    internal static PortableLibrary ReadPortable(Stream input)
    {
        if (input.Length > 128L * 1024 * 1024) throw new InvalidDataException("Library file is too large.");
        var data = JsonSerializer.Deserialize<PortableLibrary>(input);
        if (data is not { Version: 1, Lists: not null, Records: not null } || !data.Lists.All(Valid) ||
            !data.Records.All(p => Content(p.Key) && p.Value is { Length: > 0 and <= 256 } && p.Value.All(Valid)))
            throw new InvalidDataException("Invalid SidMixMe library.");
        return data;
    }

    internal void Merge(PortableLibrary data, List<Crate> lists)
    {
        var before = _records;
        try
        {
            foreach (var (hash, songs) in data.Records)
                foreach (var song in songs) Change(hash.ToLowerInvariant(), song, true);
        }
        catch { _records = before; throw; }
        foreach (var c in data.Lists)
            if (!lists.Any(v => v.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase))) lists.Add(c);
    }
}
