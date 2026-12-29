namespace SidMixMe.Audio;

/// <summary>Immutable interval tree over clips and individual echo taps. The
/// ordinal preserves clip and tap order even if the timeline is unsorted.</summary>
internal sealed class PlaybackIndex
{
    private readonly record struct Entry(double Start, double End, int Ordinal, double MaxEnd = 0);
    private readonly Entry[] _entries;

    internal PlaybackIndex(ClipPlan[] clips)
    {
        _entries = new Entry[clips.Length + clips.Count(c => c.EchoDelay > 0) * 3];
        int n = 0;
        for (int i = 0; i < clips.Length; i++)
        {
            ClipPlan clip = clips[i];
            _entries[n++] = new(clip.Clip.Start, clip.End, i * 4);
            if (clip.EchoDelay <= 0) continue;
            for (int tap = 1; tap <= 3; tap++)
            {
                double offset = tap * clip.EchoDelay;
                _entries[n++] = new(Math.Max(clip.EchoFrom, clip.Clip.Start) + offset,
                    clip.End + offset, i * 4 + tap);
            }
        }
        Array.Sort(_entries, static (a, b) => a.Start.CompareTo(b.Start));
        Build(0, n);
    }

    private double Build(int low, int high)
    {
        if (high <= low) return double.NegativeInfinity;
        int middle = low + (high - low) / 2;
        Entry entry = _entries[middle];
        double limit = Math.Max(entry.End, Math.Max(Build(low, middle), Build(middle + 1, high)));
        _entries[middle] = entry with { MaxEnd = limit };
        return limit;
    }

    // One plan can be read concurrently by export and playback at different rates.
    // The third echo rounds its delay three times. Pad conservatively, then let
    // the renderer use the exact sample limits it would use without an index.
    internal int Active(long frame, int frames, int rate, ref int[] scratch)
    {
        int count = 0;
        Find(0, _entries.Length, (frame - 3.0) / rate, (frame + 3.0 + frames) / rate, ref scratch, ref count);
        if (count > 1) scratch.AsSpan(0, count).Sort();
        return count;
    }

    private void Find(int low, int high, double from, double to, ref int[] scratch, ref int count)
    {
        if (high <= low || _entries[low].Start >= to) return;
        int middle = low + (high - low) / 2;
        ref readonly var entry = ref _entries[middle];
        if (entry.MaxEnd <= from) return;
        Find(low, middle, from, to, ref scratch, ref count);
        if (entry.Start >= to) return;
        if (entry.End > from)
        {
            if (scratch.Length == count) Array.Resize(ref scratch, Math.Max(16, 2 * count));
            scratch[count++] = entry.Ordinal;
        }
        Find(middle + 1, high, from, to, ref scratch, ref count);
    }
}
