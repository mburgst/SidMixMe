using System.Text.Json.Serialization;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

/// <summary>Local measurements use original SID seconds and one-based oscillator numbers.</summary>
public sealed record TuneSection(double From, double To, double? Bpm, double FirstBeat, double Confidence, VoiceRoles? Roles)
{
    [JsonIgnore]
    public bool Stable => Bpm.HasValue && Confidence >= 0.65;
}

public sealed record TuneSections(TuneSection[] Items)
{
    public bool Equals(TuneSections? other) => other is not null && Items.AsSpan().SequenceEqual(other.Items);
    public override int GetHashCode() => Items.Length;

    internal bool Valid(double length)
    {
        if (Items is null || Items.Length == 0) return false;
        double end = 0;
        foreach (var item in Items)
        {
            if (item is null || item.From != end || !(item.To > end && item.To <= length + 0.1)
                || !double.IsFinite(item.FirstBeat) || item.Confidence is < 0 or > 1
                || item.Bpm is < Beats.MinBpm or > Beats.MaxBpm
                || item.Roles is { Bass: < 1 or > 9 } or { Melody: < 1 or > 9 } or { Drums: < 1 or > 9 })
                return false;
            end = item.To;
        }
        return true;
    }

    public TuneSection? At(double sourceSeconds)
    {
        int lo = 0, hi = Items.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Items[mid].To <= sourceSeconds) lo = mid + 1;
            else hi = mid;
        }
        return lo < Items.Length && Items[lo].From <= sourceSeconds ? Items[lo] : null;
    }

    // Treat normal frame-to-frame jitter as the same beat. Do not mask a
    // change of pulse, or bridge a break with no confident grid.
    internal static bool SameTempo(double a, double b) => Math.Abs(a / b - 1) <= 0.015;

    internal int Changes()
    {
        int changes = 0;
        double? prior = null;
        foreach (var part in Items)
        {
            if (!part.Stable || part.Bpm is not double bpm) continue;
            if (prior is double old && !SameTempo(old, bpm)) changes++;
            prior = bpm;
        }
        return changes;
    }
}

public sealed partial record TuneAnalysis
{
    // One linear pass across the entire recording, including the tail after
    // the 90-second browser scan. Carry oscillator state across boundaries.
    internal static TuneSections AnalyseSections(SidRecording recording, double latency, CancellationToken cancel)
    {
        const double window = 12;
        double duration = recording.Seconds;
        int n = recording.Chips.Count * 3;
        var frequency = new int[n];
        var control = new byte[n];
        var since = new double[n];
        var noise = new int[n];
        var strikes = new int[n];
        var played = new double[n];
        var pitch = new double[n];
        var onsets = new List<double>();
        var parts = new List<TuneSection>();
        int cursor = 0;
        void Note(int i, double now)
        {
            if (now > since[i] && (control[i] & 0x81) == 1 && (control[i] & 0x70) != 0 && frequency[i] > 100)
            {
                double weight = now - since[i];
                played[i] += weight;
                pitch[i] += weight * (69 + 12 * Math.Log2(frequency[i] * recording.CpuHz / (1 << 24) / 440));
            }
            since[i] = Math.Max(0, now);
        }
        for (double from = 0; from < duration; from += window)
        {
            cancel.ThrowIfCancellationRequested();
            double to = Math.Min(duration, from + window);
            if (duration - to < 0.1) to = duration;
            Array.Clear(played);
            Array.Clear(pitch);
            Array.Clear(noise);
            Array.Clear(strikes);
            onsets.Clear();
            int attacks = 0;
            while (cursor < recording.Writes.Length)
            {
                if ((cursor & 4095) == 0) cancel.ThrowIfCancellationRequested();
                ref readonly var write = ref recording.Writes[cursor];
                double now = (write.Cycle - recording.StartCycle) / recording.CpuHz;
                if (now >= to) break;
                cursor++;
                int voice = write.Register / 7, offset = write.Register % 7;
                if (voice >= 3 || offset is not (0 or 1 or 4)) continue;
                int i = write.Chip * 3 + voice;
                Note(i, now);
                if (offset == 0) frequency[i] = (frequency[i] & 0xff00) | write.Value;
                else if (offset == 1) frequency[i] = (frequency[i] & 0xff) | (write.Value << 8);
                else
                {
                    if ((write.Value & 0x80) != 0 && (control[i] & 0x80) == 0) noise[i]++;
                    if (now >= 0 && (write.Value & 1) != 0 && (control[i] & 1) == 0)
                    {
                        strikes[i]++;
                        if (onsets.Count == 0 || now - onsets[^1] >= 0.04) attacks++;
                        onsets.Add(now);
                    }
                    control[i] = write.Value;
                }
            }
            for (int i = 0; i < n; i++) Note(i, to);
            // Bound the search even with a driver modulating the gate every frame.
            if (onsets.Count > 512)
                onsets = [.. Enumerable.Range(0, 512).Select(i => onsets[(int)(i * (onsets.Count - 1L) / 511)])];
            var (tempo, beat, confidence) = attacks >= 8 && onsets[^1] - onsets[0] >= (to - from) / 2
                ? Grid(onsets, 8) : (null, 0d, 0d);
            VoiceRoles? roles = strikes.Sum() > 0 || played.Sum() > 0.01 ? DetectRoles(noise, strikes, played, pitch) : null;
            parts.Add(new TuneSection(from, to, tempo, tempo.HasValue ? beat + latency : from, confidence, roles));
            if (to == duration) break;
        }
        return new TuneSections([.. parts]);
    }
}
