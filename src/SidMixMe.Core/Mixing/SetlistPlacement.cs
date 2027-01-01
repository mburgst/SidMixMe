using SidMixMe.Sid;

namespace SidMixMe.Mixing;

// Map raw drop boundaries to the shorter list left after lifting a selection.
// Rank every slot in one pass. Plan only the position the listener asks for.
internal sealed class SetlistPlacement
{
    internal sealed record Slot(int Index, int? Entry, int? Exit, double Seconds, bool Eligible, bool Current)
    {
        internal int Fit => Math.Min(Entry ?? 100, Exit ?? 100);
    }
    internal sealed record Trial(Mix Mix, TransitionInfo? Incoming, TransitionInfo? Outgoing,
        TransitionRating? In, TransitionRating? Out, double Seconds)
    {
        internal Clip? Entry => Incoming?.To;
        internal Clip? Exit => Outgoing?.To;
        internal (Clip? Left, Clip? Right, TransitionRating? Score) Edge(bool exit) =>
            exit ? (Outgoing?.From, Exit, Out) : (Incoming?.From, Entry, In);

        internal string Summary(bool exit)
        {
            var (a, b, score) = Edge(exit);
            string label = exit ? "Out" : "In";
            if (a == null || b == null || score == null) return $"{label}   ·   No neighbour";
            static string Bpm(double? value) => value?.ToString("0.#") ?? "—";
            return $"{label} {score.Score}/100   ·   {Bpm(a.Bpm)} → {Bpm(b.Bpm)} BPM   ·   {MusicKey.OfClip(a) ?? "—"} → {MusicKey.OfClip(b) ?? "—"}";
        }
    }

    private readonly Clip[] _original, _rest, _block;
    private readonly AutoMixOptions _options;
    private readonly int[] _atBoundary;
    internal Slot[] Slots { get; }
    internal int Best { get; } = -1;
    internal double Baseline { get; }
    internal Clip First => _block[0];
    internal Clip Last => _block[^1];
    internal int Count => _block.Length;
    internal Clip? Before(int slot) => slot == 0 ? null : _rest[slot - 1];
    internal Clip? After(int slot) => _rest.ElementAtOrDefault(slot);
    internal int AtBoundary(int index) => _atBoundary[Math.Clamp(index, 0, _original.Length)];
    internal int Boundary(int slot) => Array.IndexOf(_atBoundary, slot);
    internal Clip[] Order(int slot) => [.. _rest.Take(slot), .. _block, .. _rest.Skip(slot)];

    internal SetlistPlacement(IReadOnlyList<Clip> list, IReadOnlySet<string> ids, AutoMixOptions options,
        double currentSeconds = 0, IReadOnlySet<string>? locked = null)
    {
        _options = options;
        _original = [.. list.Select(c => c.Copy())];
        _rest = [.. _original.Where(c => !ids.Contains(c.Id))];
        _block = [.. _original.Where(c => ids.Contains(c.Id))];
        if (_block.Length == 0 || _block.Length != ids.Count)
            throw new ArgumentException("Select tunes in this setlist.", nameof(ids));
        _atBoundary = new int[_original.Length + 1];
        int low = 0, high = _rest.Length;
        int originalSlot = Array.IndexOf(_original, First);
        bool contiguous = Array.IndexOf(_original, Last) - originalSlot + 1 == _block.Length;
        for (int i = 0; i < _original.Length; i++)
        {
            Clip c = _original[i];
            bool selected = ids.Contains(c.Id);
            int before = _atBoundary[i];
            _atBoundary[i + 1] = before + (selected ? 0 : 1);
            // Suggest only moves that preserve every fixed row's absolute slot.
            // A deliberate manual drag retains the usual setlist behaviour.
            if (!c.Pinned && !c.Locked && !c.LockTransition && locked?.Contains(c.Id) != true) continue;
            if (selected) { low = Math.Max(low, before); high = Math.Min(high, before); }
            else if (before == i) low = Math.Max(low, before + 1);
            else if (before + Count == i) high = Math.Min(high, before);
            else high = -1;
        }

        // Fast, provisional values while dragging. The exact preview uses
        // AutoMix.Build, including target time, samples and custom transitions.
        AutoMix.Level(_original, options);
        var facts = _original.ToDictionary(c => c, c =>
        {
            int cap = c.MaxSeconds ?? options.MostSeconds;
            double end = c.Analysis is { MusicEnd: > 0 } a && a.MusicEnd > c.In ? a.MusicEnd : c.Length;
            double length = Math.Max(0, Math.Max(c.LastHighlight - c.In, Math.Min(end - c.In, cap > 0 ? cap : end)));
            return (Length: length / c.Speed, Key: MusicKey.OfClip(c), Limits: c.TempoLimits(options.MaxTempoPercent));
        });
        (int? Score, double Overlap) Pair(Clip? a, Clip? b)
        {
            if (a == null || b == null) return (null, 0);
            var left = facts[a];
            var right = facts[b];
            double room = Math.Min(left.Length, right.Length) * 0.5;
            double bars = b.Transition?.Bars ?? options.Bars;
            double wanted = 240 * bars / (a.Bpm ?? b.Bpm ?? 120);
            double penalty = MusicKey.Distance(left.Key, right.Key) is int d ? 2 * d : 12;
            if (a.Bpm is double x && b.Bpm is double y)
            {
                double ratio = Beats.Fold(x / y);
                penalty += 85 * Math.Abs(Math.Log2(ratio));
                if (ratio * (1 - left.Limits.Down) > 1 + right.Limits.Up + 1e-9 ||
                    ratio * (1 + left.Limits.Up) < 1 - right.Limits.Down - 1e-9) penalty += 60;
            }
            else penalty += 40;
            penalty += 30 * Math.Clamp(1 - room / wanted, 0, 1);
            if (a.Analysis?.Loudness is double la && b.Analysis?.Loudness is double lb)
                penalty += Math.Min(30, 2 * Math.Abs(la + a.LevelDb - lb - b.LevelDb));
            string source = a.Analysis?.ContentId ?? a.Md5 ?? a.File;
            if (a.Song == b.Song && source.Length != 0 && source == (b.Analysis?.ContentId ?? b.Md5 ?? b.File)) penalty = 100;
            return ((int)Math.Clamp(Math.Round(100 - penalty), 0, 100), Math.Min(room, wanted));
        }
        double Overlaps(Clip[] sequence) => sequence.Zip(sequence.Skip(1), (a, b) => Pair(a, b).Overlap).Sum();
        double overlaps = Overlaps(_original);
        Baseline = currentSeconds > 0 ? currentSeconds : Math.Max(0, facts.Values.Sum(x => x.Length) - overlaps);
        double common = Baseline + overlaps - Overlaps(_rest) - Overlaps(_block);
        Slots = new Slot[_rest.Length + 1];
        double best = double.NegativeInfinity;
        for (int i = 0; i < Slots.Length; i++)
        {
            var entry = Pair(Before(i), First);
            var exit = Pair(Last, After(i));
            var removed = Pair(Before(i), After(i));
            var slot = Slots[i] = new(i, entry.Score, exit.Score,
                Math.Max(0, common - entry.Overlap - exit.Overlap + removed.Overlap),
                i >= low && i <= high, contiguous && i == originalSlot);
            // Preserve a good existing pair rather than always favouring
            // an end position with only one neighbour to satisfy.
            double merit = (entry.Score ?? 100) + (exit.Score ?? 100) - (removed.Score ?? 100) + slot.Fit;
            if (slot.Eligible && (merit > best || merit == best && slot.Current))
                (Best, best) = (i, merit);
        }
    }

    internal Trial Preview(int slot, CancellationToken token)
    {
        var mix = new Mix { Clips = AutoMix.Build(Order(slot), _options, token).Clips };
        var pairs = Blend.Transitions(mix);
        TransitionInfo? incoming = pairs.FirstOrDefault(p => p.To.SourceId == First.Id);
        TransitionInfo? outgoing = pairs.FirstOrDefault(p => p.From.SourceId == Last.Id);
        return new(mix, incoming, outgoing,
            incoming == null ? null : AutoMix.Rate(incoming, _options),
            outgoing == null ? null : AutoMix.Rate(outgoing, _options), AutoMix.Duration(mix.Clips));
    }
}
