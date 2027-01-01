using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <summary>One mixed signal per original SID. Analysis and stem workers
/// pull from independent cursors, each computing only blocks still missing.
/// Live residuals and arranged clips are never published into this cache.</summary>
internal sealed class OriginalPcm
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = [];
    private long _stamp, _bytes;
    internal long Budget { get; set; } = Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 32, 8L << 20, 128L << 20);
    internal int Hits { get; private set; }
    internal long Bytes { get { lock (_gate) return _bytes; } }

    internal sealed class Entry(string key, int chips, int frames)
    {
        internal readonly string Key = key;
        internal readonly Channel[] Channels = [.. Enumerable.Range(0, chips).Select(_ => new Channel(frames))];
        internal readonly long Size = (long)frames * sizeof(short) * chips;
        internal int Users;
        internal long Stamp;
        internal bool Drop;
    }

    internal sealed class Channel(int frames)
    {
        private readonly Lock _gate = new();
        private readonly short[] _samples = new short[frames];
        private ManagedChip.Reader? _reader;
        private int _filled;
        internal bool Finished { get; private set; }

        internal int Read(SidRecording source, int chip, int start, Span<short> output, CancellationToken token)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                int through = Math.Min(start + output.Length, _samples.Length);
                if (!Finished && through > _filled)
                {
                    _reader ??= new(source, chip, 7, LoudnessMeter.Rate);
                    // A client may stop while another still needs this block.
                    // Only cancel between blocks so the shared cursor is exact.
                    _filled += _reader.Read(_samples.AsSpan(_filled, through - _filled), CancellationToken.None);
                    if (_filled < through || _filled == _samples.Length)
                    {
                        Finished = true;
                        _reader = null;
                    }
                }
                int count = Math.Min(_filled - start, output.Length);
                _samples.AsSpan(start, count).CopyTo(output);
                return count;
            }
        }
    }

    private sealed class Cursor(Channel channel, SidRecording source, int chip) : IChipReader
    {
        private int _at;
        public int Read(Span<short> output, CancellationToken cancel)
        {
            int read = channel.Read(source, chip, _at, output, cancel);
            _at += read;
            return read;
        }
    }

    internal sealed class Lease(OriginalPcm owner, Entry entry, SidRecording source, bool playback) : IDisposable
    {
        private int _disposed;
        internal IChipReader Reader(int chip) => new Cursor(entry.Channels[chip], source, chip);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (owner._gate)
            {
                // A completed stem render is available through the verified
                // disk cache. Incomplete readers must not pin bus recordings.
                entry.Drop |= playback;
                if (--entry.Users == 0 && (entry.Drop || !entry.Channels.All(c => c.Finished)))
                    owner.Remove(entry);
            }
        }
    }

    internal Lease? Acquire(string key, SidRecording source, bool playback, bool create = true)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var item)) Hits++;
            else
            {
                long frames = (long)Math.Ceiling(source.Seconds * LoudnessMeter.Rate * 1.003) + 64;
                long bytes = frames * sizeof(short) * source.Chips.Count;
                if (!create || bytes > Budget || frames > int.MaxValue) return null;
                while (_bytes + bytes > Budget)
                {
                    var oldest = _entries.Values.Where(e => e.Users == 0).MinBy(e => e.Stamp);
                    if (oldest == null) return null;
                    Remove(oldest);
                }
                item = new(key, source.Chips.Count, (int)frames);
                _entries.Add(key, item);
                _bytes += bytes;
            }
            item.Stamp = ++_stamp;
            item.Users++;
            return new(this, item, source, playback);
        }
    }

    private void Remove(Entry item)
    {
        if (_entries.Remove(item.Key)) _bytes -= item.Size;
    }

    internal void Clear()
    {
        lock (_gate)
            foreach (var item in _entries.Values.ToArray())
                if (item.Users == 0) Remove(item);
                else item.Drop = true;
    }
}

internal interface IChipReader
{
    int Read(Span<short> output, CancellationToken cancel);
}
