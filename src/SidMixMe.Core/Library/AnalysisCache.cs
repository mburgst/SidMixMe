using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Library;

/// <summary>Compact, verified register scans for browsing. Full sections and
/// loudness are independent, lazily opened records. Neither store contains
/// personal ratings, manual beat grids, hot cues or other project data.</summary>
internal sealed class AnalysisCache
{
    internal const int Version = 4;
    internal sealed record Key(string Content, int Song, double Length, bool Full, ChipSound? Sound);
    private sealed record Row(Key Id, TuneAnalysis Result);
    internal sealed record FileSongs(string File, string Content)
    {
        internal readonly List<(int Song, double Seconds, TuneAnalysis Grid)> Items = [];
    }
    private readonly ConcurrentDictionary<Key, Task<TuneAnalysis>> _results = new();
    private readonly Lock _write = new();
    internal Task<List<FileSongs>> Loaded { get; }
    internal string Folder { get; }
    internal string Index => Path.Combine(Folder, "songs.idx");

    internal AnalysisCache(string machine, string? root = null)
    {
        Folder = Path.Combine(root ?? AppFolders.Data, $"analysis-{Version}-{machine}");
        Loaded = Task.Run(Load);
    }

    public async Task<TuneAnalysis> Find(string file, Key id, Func<Task<TuneAnalysis>> analyse, bool requireEnergy = false,
        Func<TuneAnalysis, Task<TuneAnalysis>>? upgrade = null)
    {
        await Loaded.ConfigureAwait(false);
        if (_results.TryGetValue(id, out var saved))
        {
            // Version 4 grids from older installations remain useful for BPM
            // and key. Upgrade them only on an explicit library scan.
            if (!requireEnergy || !saved.IsCompletedSuccessfully || saved.Result.GridEnergy.HasValue)
                return await saved.ConfigureAwait(false);
            _results.TryRemove(new KeyValuePair<Key, Task<TuneAnalysis>>(id, saved));
        }

        var ready = new TaskCompletionSource<TuneAnalysis>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<TuneAnalysis> shared = _results.GetOrAdd(id, ready.Task);
        if (shared == ready.Task)
        {
            try
            {
                var hit = id.Full ? ReadDetails(id) : null;
                if (hit is not null && (hit.Patterns is not { MeasuredBeats: false } || upgrade is null))
                    ready.SetResult(hit);
                else if (id.Full && upgrade != null && (hit ?? ReadDetails(id, legacy: true)) is { } prior)
                {
                    // The old record already contains the measured beat, sections and
                    // loudness. Only the original SID writes are needed for the bars.
                    var migrated = await upgrade(prior).ConfigureAwait(false);
                    Write(file, id, migrated);
                    ready.SetResult(migrated);
                }
                else
                {
                    var result = (await analyse().ConfigureAwait(false)) with { ContentId = id.Content };
                    Write(file, id, result);
                    ready.SetResult(result);
                }
            }
            catch (Exception e)
            {
                _results.TryRemove(id, out _);
                ready.SetException(e);
            }
        }
        return await shared.ConfigureAwait(false);
    }

    internal bool Contains(Key key) => _results.ContainsKey(key);

    internal TuneAnalysis? Peek(Key key) =>
        _results.TryGetValue(key, out var saved) && saved.IsCompletedSuccessfully ? saved.Result : null;

    private static bool Valid(Key id, TuneAnalysis t) =>
        id is { Content.Length: 32, Song: > 0, Length: > 0, Sound: not { IsValid: false } }
        && double.IsFinite(id.Length) && id.Content == t.ContentId && t.Bpm is null or >= Beats.MinBpm and <= Beats.MaxBpm
        && t.Key is null or { Length: <= 3 } && t.Tuning is >= -0.5 and <= 0.5
        && t.GridEnergy is null or >= 0 and <= 1 && t.Confidence is >= 0 and <= 1 && t.Peak is >= 0 and <= 2 && t.Loudness is null or >= -70 and <= 20
        && t.Entry >= 0 && t.Entry <= t.Exit && t.Exit <= t.MusicEnd && t.MusicEnd <= id.Length + 0.1
        && (!id.Full || t.MusicEnd > 0 && t.Sections?.Valid(id.Length) == true && t.Patterns is not { Valid: false });

    private string DetailPath(Key id, bool legacy = false) => Path.Combine(Folder,
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(id))) + (legacy ? ".detail" : ".bars.detail"));

    private static bool IsDetail(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        if (stem.EndsWith(".bars", StringComparison.Ordinal)) stem = stem[..^5];
        return stem.Length == 64 && stem.All(Uri.IsHexDigit);
    }

    private TuneAnalysis? ReadDetails(Key id, bool legacy = false)
    {
        string path = DetailPath(id, legacy);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is < 33 or > (32 << 20)) return null;
            byte[] data = File.ReadAllBytes(path);
            if (data.Length <= 32 || !SHA256.HashData(data.AsSpan(32)).AsSpan().SequenceEqual(data.AsSpan(0, 32))) return null;
            if (JsonSerializer.Deserialize<Row>(data.AsSpan(32)) is { Result: { } t } row && row.Id == id && Valid(id, t)
                && !t.Sections!.Items.Any(p => p.Roles != null && p.VoiceEvidence == null))
            {
                if (info.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                return t;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    private void Write(string file, Key id, TuneAnalysis result)
    {
        try
        {
            lock (_write)
            {
                Directory.CreateDirectory(Folder);
                if (!id.Full)
                {
                    using var writer = LockIndex();
                    using var stream = new FileStream(Index, FileMode.Append, FileAccess.Write, FileShare.Read);
                    WriteGrid(stream, file, id, result);
                    return;
                }
                string path = DetailPath(id), tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    byte[] data = JsonSerializer.SerializeToUtf8Bytes(new Row(id, result));
                    using (var stream = File.Create(tmp))
                    {
                        stream.Write(SHA256.HashData(data));
                        stream.Write(data);
                    }
                    File.Move(tmp, path, overwrite: true);
                }
                finally { File.Delete(tmp); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // The writer lock must be independent of the file being replaced. Windows
    // can reject a rename over an open destination even with delete sharing.
    private FileStream LockIndex() => new(Index + ".lock", FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

    // Size and per-record digest allow a bad row to be skipped independently.
    internal static void WriteGrid(Stream stream, string file, Key id, TuneAnalysis result)
    {
        using var buffer = new MemoryStream(256);
        using var record = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        record.Write(file);
        record.Write(Convert.FromHexString(id.Content));
        record.Write(id.Song);
        record.Write(id.Length);
        record.Write(result.Bpm ?? 0);
        record.Write(result.FirstBeat);
        record.Write(result.Key ?? "");
        record.Write(result.Tuning);
        record.Write(result.Confidence);
        record.Write((byte)(result.Roles?.Bass ?? 0));
        record.Write((byte)(result.Roles?.Drums ?? 0));
        record.Write((byte)(result.Roles?.Melody ?? 0));
        if (result.GridEnergy is double energy) record.Write(energy);
        var payload = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(payload.Length);
        writer.Write(SHA256.HashData(payload));
        writer.Write(payload);
    }

    private List<FileSongs> Load()
    {
        var files = new Dictionary<string, FileSongs>();
        bool stale = false;
        try
        {
            if (!File.Exists(Index)) return [];
            using var stream = new FileStream(Index, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
            long size = stream.Length;
            using var reader = new BinaryReader(stream);
            byte[] digest = new byte[32], actual = new byte[32], data = new byte[65536];
            long complete = 0;
            while (stream.Position < size)
            {
                if (size - stream.Position < 36) break;
                int length = reader.ReadInt32();
                if (length is < 1 or > 65536 || size - stream.Position < length + 32) break;
                stream.ReadExactly(digest);
                stream.ReadExactly(data.AsSpan(0, length));
                complete = stream.Position;
                SHA256.HashData(data.AsSpan(0, length), actual);
                if (!actual.AsSpan().SequenceEqual(digest)) { stale = true; continue; }

                using var record = new BinaryReader(new MemoryStream(data, 0, length, writable: false));
                string file = record.ReadString();
                string hash = Convert.ToHexStringLower(record.ReadBytes(16));
                int song = record.ReadInt32();
                double seconds = record.ReadDouble(), bpm = record.ReadDouble(), first = record.ReadDouble();
                string key = record.ReadString();
                double tuning = record.ReadDouble(), confidence = record.ReadDouble();
                int bass = record.ReadByte(), drums = record.ReadByte(), melody = record.ReadByte();
                var id = new Key(hash, song, seconds, false, null);
                var result = new TuneAnalysis(bpm == 0 ? null : bpm, first, key.Length == 0 ? null : key, tuning)
                {
                    ContentId = hash, Confidence = confidence, Roles = bass == 0 ? null : new(bass, drums, melody),
                    GridEnergy = length - record.BaseStream.Position >= sizeof(double) ? record.ReadDouble() : null
                };
                if (string.IsNullOrWhiteSpace(file) || !Valid(id, result)) { stale = true; continue; }
                if (!files.TryGetValue(file, out var entry) || entry.Content != hash)
                {
                    stale |= entry != null;
                    files[file] = entry = new FileSongs(file, hash);
                }
                int previous = entry.Items.FindIndex(item => item.Song == song && item.Seconds == seconds);
                if (previous >= 0) { entry.Items.RemoveAt(previous); stale = true; }
                entry.Items.Add((song, seconds, result));
                _results[id] = Task.FromResult(result);
            }
            reader.Close();
            if (stale) Compact(files.Values, size);
            else if (complete < size)
            {
                // A short write at EOF needs only a truncate, not a rewrite
                // of a whole collection. A concurrent append wins.
                using var writer = LockIndex();
                using var repair = new FileStream(Index, FileMode.Open, FileAccess.Write, FileShare.Read);
                if (repair.Length == size) repair.SetLength(complete);
            }
            // Old, unused detail files can be regenerated. User settings and
            // queue recovery are outside this versioned directory.
            foreach (var old in new DirectoryInfo(Folder).EnumerateFiles("*.detail"))
                if (IsDetail(old.Name) && old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-90)) old.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidDataException) { }
        return [.. files.Values];
    }

    private void Compact(IEnumerable<FileSongs> files, long size)
    {
        string tmp = Index + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(tmp))
                foreach (var group in files)
                    foreach (var item in group.Items)
                        WriteGrid(output, group.File, new(group.Content, item.Song, item.Seconds, false, null), item.Grid);
            // Do not lose rows added by another instance during startup.
            using var writer = LockIndex();
            if (new FileInfo(Index).Length == size) File.Move(tmp, Index, true);
        }
        finally { File.Delete(tmp); }
    }

    internal void Clear()
    {
        lock (_write)
        {
            if (Directory.Exists(Folder))
            {
                using var writer = LockIndex();
                File.Delete(Index);
                foreach (string path in Directory.EnumerateFiles(Folder, "*.detail"))
                    if (IsDetail(path))
                        File.Delete(path);
            }
            foreach (var pair in _results)
                if (pair.Value.IsCompleted) _results.TryRemove(pair);
        }
    }
}
