using System.Text.Json.Serialization;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

public enum SectionKind { Main, Intro, Break, Outro }

/// <summary>Local measurements use original SID seconds and one-based oscillator numbers.</summary>
public sealed record TuneSection(double From, double To, double? Bpm, double FirstBeat, double Confidence, VoiceRoles? Roles)
{
    public double? Energy { get; init; }
    public string? Key { get; init; }
    public double LeadActivity { get; init; }
    public double BassActivity { get; init; }
    public double? Loudness { get; init; }
    public SectionKind Kind { get; init; }
    public double? RepeatOf { get; init; }
    public double StructureConfidence { get; init; }
    [JsonInclude] internal VoiceEvidence? VoiceEvidence { get; init; }

    // Signed displacement from the closest beat. A tempo change also
    // changes phase, so the editor reports both independently.
    internal double? Drift(double? bpm, double origin)
    {
        if (!Stable || bpm is not > 0) return null;
        double pulse = 60 / bpm.Value, beats = (FirstBeat - origin) / pulse;
        return (beats - Math.Round(beats)) * pulse;
    }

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
                || item.Energy is not (>= 0 and <= 1) || item.Loudness is < -100 or > 30
                || item.LeadActivity is not (>= 0 and <= 1) || item.BassActivity is not (>= 0 and <= 1)
                || item.Key is { } key && !MusicKey.Fits(key, key)
                || !Enum.IsDefined(item.Kind) || item.StructureConfidence is < 0 or > 1
                || item.RepeatOf is double repeat && (repeat < 0 || repeat >= item.From)
                || item.Bpm is < Beats.MinBpm or > Beats.MaxBpm || item.VoiceEvidence is { Valid: false }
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
    internal static TuneSections AnalyseSections(SidRecording recording, double latency, CancellationToken cancel,
        double[]? powers = null, double tuning = 0)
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
        var chroma = new double[12];
        var arps = new ArpeggioEvidence[n];
        var onsets = new List<double>();
        var parts = new List<TuneSection>();
        var patterns = new Dictionary<string, double>();
        var motif = new List<(double At, int Voice, int Pitch)>();
        int cursor = 0;
        void Note(int i, double now)
        {
            if (now > since[i] && (control[i] & 0x81) == 1 && (control[i] & 0x70) != 0 && frequency[i] > 100)
            {
                double weight = now - since[i];
                played[i] += weight;
                double note = 69 + 12 * Math.Log2(frequency[i] * recording.CpuHz / (1 << 24) / 440);
                pitch[i] += weight * note;
                arps[i].Note(since[i], weight, note);
                chroma[((int)Math.Round(note - tuning) % 12 + 12) % 12] += weight;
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
            Array.Clear(chroma);
            Array.Clear(arps);
            Array.Clear(noise);
            Array.Clear(strikes);
            onsets.Clear();
            motif.Clear();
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
                        if (motif.Count < 256)
                            motif.Add((now, i, (write.Value & 0x80) != 0 ? -1 : frequency[i] / 128));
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
                ? Grid(onsets, 8, cancel) : (null, 0d, 0d);
            VoiceRoles? roles = strikes.Sum() > 0 || played.Sum() > 0.01 ? DetectRoles(noise, strikes, played, pitch) : null;
            double rate = Math.Min(1, strikes.Sum() / ((to - from) * 4 * n));
            double activity = Math.Min(1, played.Sum() / ((to - from) * n));
            double percussion = Math.Min(1, noise.Sum() / (4 * (to - from)));
            double intensity = Math.Clamp(0.55 * rate + 0.35 * activity + 0.1 * percussion, 0, 1);
            double? lufs = null;
            if (powers is { Length: > 0 })
            {
                int begin = Math.Min(powers.Length - 1, (int)Math.Round(from * powers.Length / duration));
                int stop = Math.Clamp((int)Math.Round(to * powers.Length / duration), begin + 1, powers.Length);
                double mean = 0;
                for (int j = begin; j < stop; j++) mean += powers[j];
                lufs = mean > 0 ? Math.Clamp(LoudnessMeter.ToLufs(mean / (stop - begin)), -100, 30) : -100;
            }
            // Compare only multi-note motifs. Quantisation absorbs tiny frame
            // differences without mistaking any two sustained notes for a repeat.
            double? repeated = null;
            if (motif.Count >= 8 && motif.Select(m => m.Pitch).Distinct().Take(2).Count() >= 2)
            {
                string key = string.Join(';', motif.Select(m => $"{Math.Round((m.At - motif[0].At) * 20)}/{m.Voice}/{m.Pitch}"));
                if (!patterns.TryAdd(key, from)) repeated = patterns[key];
            }
            // A lone oscillator should not be counted as both a bass and a lead.
            // Register occupancy estimates activity, not the actual voice level.
            double Occupied(int voice) => Math.Clamp(played[voice - 1] / (to - from), 0, 1);
            bool bassOnly = roles != null && roles.Bass == roles.Melody &&
                pitch[roles.Bass - 1] < 52 * played[roles.Bass - 1];
            parts.Add(new TuneSection(from, to, tempo, tempo.HasValue ? beat + latency : from, confidence, roles)
            {
                Energy = intensity, Loudness = lufs, RepeatOf = repeated,
                VoiceEvidence = roles is null ? null : VoiceEvidence.Measure(roles, noise, strikes, played, pitch, arps),
                Key = chroma.Count(v => v >= 0.1) >= 3 ? FindKey(chroma) : null,
                LeadActivity = roles == null || bassOnly ? 0 : Occupied(roles.Melody),
                BassActivity = roles != null && (bassOnly || roles.Bass != roles.Melody) ? Occupied(roles.Bass) : 0
            });
            if (to == duration) break;
        }
        // Compare with this tune's own busy passages. A sparse one-voice
        // piece need not be a break because it has fewer notes than a 3SID.
        double maximum = parts.Select(p => p.Energy ?? 0).DefaultIfEmpty().Max();
        double loud = parts.Select(p => p.Loudness ?? -100).DefaultIfEmpty(-100).Max();
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            double ratio = maximum > 0 ? (part.Energy ?? 0) / maximum : 0;
            bool quiet = part.Loudness is double level && level < loud - 9;
            bool sparse = ratio < 0.4 && (maximum > 0 || quiet) || quiet && ratio < 0.8;
            SectionKind kind = !sparse ? SectionKind.Main : i == 0 ? SectionKind.Intro :
                i == parts.Count - 1 ? SectionKind.Outro : SectionKind.Break;
            double certainty = maximum == 0 ? 0 : sparse ? 0.4 + (quiet ? 0.25 : 0) + 0.3 * (1 - ratio)
                : 0.4 * ratio + 0.35 * part.Confidence + (part.RepeatOf is null ? 0 : 0.2);
            parts[i] = part with { Kind = kind, StructureConfidence = Math.Clamp(certainty, 0, 1) };
        }
        return new TuneSections([.. parts]);
    }
}
