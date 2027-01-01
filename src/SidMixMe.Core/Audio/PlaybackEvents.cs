namespace SidMixMe.Audio;

internal readonly record struct OutputLoss(int Count, uint? Missing);
internal enum PlaybackSource { Timeline, Preview, Browser }

internal readonly record struct PlaybackGap(DateTime Utc, long Frame, PlaybackSource Source, string Device,
    int Callbacks, uint? Frames, int Queued, int Target, int Renders, int Analysis, int Exports, long Revision)
{
    internal double? Milliseconds => Frames * (1000d / Player.SampleRate);
    internal double Seconds => Frame / (double)Player.SampleRate;
}

// The device callback only updates its native atomic counters. The single
// producer thread writes fixed-size observations here, never waiting on a
// UI reader. The reader retries a torn snapshot outside the audio thread.
internal sealed class PlaybackEvents
{
    internal const int Capacity = 128;
    private readonly PlaybackGap[] _entries = new PlaybackGap[Capacity];
    private int _version, _at, _count;
    private long _criticalUntil, _lowUntil;
    private uint _missing;

    internal int Pressure(long now) => now < Interlocked.Read(ref _criticalUntil) ? 2 :
        now < Interlocked.Read(ref _lowUntil) ? 1 : 0;

    // React before the existing automatic buffer has to grow. Use a short
    // hold at critical pressure, then recover in stages to avoid oscillation.
    internal void Observe(int frames, int targetMs, long now)
    {
        int wanted = Player.SampleRate * targetMs / 1000;
        if (frames * 3 >= wanted * 2) return;
        Interlocked.Exchange(ref _lowUntil, now + 1500);
        if (frames * 3 < wanted) Interlocked.Exchange(ref _criticalUntil, now + 500);
    }

    internal void Record(long now, OutputLoss total, int missed, long frame, PlaybackSource source,
        string device, int queued, int target, RenderBudget? budget)
    {
        Interlocked.Exchange(ref _criticalUntil, now + 1000);
        Interlocked.Exchange(ref _lowUntil, now + 3000);
        uint? frames = total.Missing is uint latest ? unchecked(latest - _missing) : null;
        _missing = total.Missing ?? 0;
        int analysis = budget?.Analysing ?? 0;
        PlaybackGap entry = new(DateTime.UtcNow, Math.Max(0, frame), source, device, missed,
            frames, queued, target, Math.Max(0, (budget?.Active ?? 0) - analysis), analysis, budget?.Exports ?? 0,
            budget?.Revision ?? -1);
        Interlocked.Increment(ref _version);
        _entries[_at] = entry;
        _at = (_at + 1) % Capacity;
        if (_count < Capacity) _count++;
        Interlocked.Increment(ref _version);
    }

    internal PlaybackGap[] Snapshot()
    {
        while (true)
        {
            int before = Volatile.Read(ref _version);
            if ((before & 1) != 0) { Thread.Yield(); continue; }
            var result = new PlaybackGap[_count];
            int at = _at;
            for (int i = 0; i < result.Length; i++)
                result[i] = _entries[(at + Capacity - 1 - i) % Capacity];
            Thread.MemoryBarrier();
            if (before == Volatile.Read(ref _version)) return result;
        }
    }
}
