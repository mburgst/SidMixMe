namespace SidMixMe.Mixing;

[Flags]
internal enum SetlistFields
{
    None = 0, TempoLimits = 1, Cues = 2, Level = 4, LengthAndPin = 8, All = 16
}

// An occurrence in B consumes at most one occurrence in A. This keeps intentional
// reprises and distinguishes subtunes even if the two SID files are byte-identical.
internal sealed record SetlistMatch(int? InA, int? InB, bool Verified, string Difference)
{
    internal bool Moved { get; init; }
    internal string Status => !Verified ? "Unverified" : InA == null ? "Only B" :
        InB == null ? "Only A" : Difference.Length == 0 ? "Both" : "Settings";
}

internal sealed record SetlistComparison(SetlistMatch[] Rows)
{
    internal static SetlistComparison Between(NamedSetlist a, NamedSetlist b, CancellationToken cancel)
    {
        Dictionary<string, string?> files = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string? Content(Clip clip)
        {
            cancel.ThrowIfCancellationRequested();
            if (!files.TryGetValue(clip.File, out var hash))
                files[clip.File] = hash = MixFile.Md5Of(clip.File);
            // Missing or changed sources are never silently collapsed into another occurrence.
            return clip.Md5 == null || clip.Md5.Equals(hash, StringComparison.OrdinalIgnoreCase) ? hash : null;
        }
        Dictionary<(string, int), Queue<int>> pending = [];
        bool[] matched = new bool[a.Tunes.Count];
        for (int i = 0; i < a.Tunes.Count; i++)
        {
            var c = a.Tunes[i];
            if (Content(c) is not { } hash) continue;
            var key = (hash, c.Song);
            if (!pending.TryGetValue(key, out var indices)) pending[key] = indices = new();
            indices.Enqueue(i);
        }
        List<SetlistMatch> rows = [];
        for (int i = 0; i < b.Tunes.Count; i++)
        {
            var c = b.Tunes[i];
            var hash = Content(c);
            if (hash != null && pending.TryGetValue((hash, c.Song), out var indices) && indices.TryDequeue(out int j))
            {
                matched[j] = true;
                rows.Add(new(j, i, true, Differences(a.Tunes[j], c)));
            }
            else rows.Add(new(null, i, hash != null, ""));
        }
        for (int i = 0; i < a.Tunes.Count; i++)
            if (!matched[i]) rows.Add(new(i, null, Content(a.Tunes[i]) != null, ""));
        // Compare ranks among common occurrences, ignoring insertions and deletions.
        var positions = rows.Where(r => r.InA != null).Select(r => r.InA!.Value).Order().ToArray();
        int rank = 0;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].InA is int slot && slot != positions[rank++])
                rows[i] = rows[i] with { Moved = true };
        return new([.. rows]);
    }

    private static string Differences(Clip a, Clip b)
    {
        List<string> changes = [];
        if (a.Length != b.Length || a.MaxSeconds != b.MaxSeconds || a.In != b.In || a.Out != b.Out) changes.Add("length");
        if (a.Pinned != b.Pinned) changes.Add("pin");
        if (a.SkipLeveling != b.SkipLeveling || a.Gain != b.Gain || a.LevelDb != b.LevelDb || !a.Volume.Points.SequenceEqual(b.Volume.Points)) changes.Add("level");
        if (a.TempoLimit != b.TempoLimit || a.Directional != b.Directional || a.ProtectTempo != b.ProtectTempo ||
            a.Speed != b.Speed || !a.Tempo.Points.SequenceEqual(b.Tempo.Points)) changes.Add("tempo");
        if (a.GridByHand != b.GridByHand || a.GridByHand && (a.Bpm != b.Bpm || a.FirstBeat != b.FirstBeat) ||
            !(a.GridAnchors ?? []).SequenceEqual(b.GridAnchors ?? [])) changes.Add("beat grid");
        if (!a.Cues.SequenceEqual(b.Cues) || !(a.HotCues ?? []).SequenceEqual(b.HotCues ?? [])) changes.Add("cues");
        if (!(a.MustPlay ?? []).SequenceEqual(b.MustPlay ?? [])) changes.Add("Must Play");
        if (a.Transition != b.Transition || a.LockTransition != b.LockTransition || a.Locked != b.Locked) changes.Add("transition or lock");
        if (a.Sound != b.Sound || a.Semitones != b.Semitones || a.KeepPitch != b.KeepPitch) changes.Add("sound");
        return string.Join(", ", changes);
    }

    // Always use fresh identities, including the copies of A in a new merged list.
    internal IEnumerable<Clip> MissingFromA(NamedSetlist b, IReadOnlySet<int>? selected = null)
    {
        foreach (var row in Rows)
            if (row.InA == null && row.InB is int index && (selected == null || selected.Contains(index)))
                yield return Mix.NewEntry(b.Tunes[index]);
    }

    internal NamedSetlist Merge(string name, NamedSetlist a, NamedSetlist b,
        IReadOnlyDictionary<int, SetlistFields>? fromB = null, bool orderByB = false)
    {
        Clip Copy(SetlistMatch row)
        {
            if (row.InA is not int i) return Mix.NewEntry(b.Tunes[row.InB!.Value]);
            var c = Mix.NewEntry(a.Tunes[i]);
            if (row.InB is not int j || !row.Verified || fromB == null ||
                !fromB.TryGetValue(j, out var fields)) return c;
            var other = b.Tunes[j];
            if (fields.HasFlag(SetlistFields.All)) return Mix.NewEntry(other);
            if (fields.HasFlag(SetlistFields.TempoLimits))
                Blend.SetListTempoPolicy(c, other.ProtectTempo, other.TempoLimit, other.Directional);
            if (fields.HasFlag(SetlistFields.Cues))
            {
                c.Cues = [.. other.Cues];
                c.HotCues = other.HotCues == null ? null : [.. other.HotCues];
            }
            if (fields.HasFlag(SetlistFields.Level))
            {
                c.SkipLeveling = other.SkipLeveling;
                c.LevelDb = other.LevelDb;
                c.Gain = other.Gain;
                c.Volume = other.Volume.Copy();
            }
            if (fields.HasFlag(SetlistFields.LengthAndPin))
            {
                c.MaxSeconds = other.MaxSeconds;
                c.Pinned = other.Pinned;
            }
            return c;
        }
        // Rows arrive in B order followed by the unmatched occurrences of A.
        IEnumerable<SetlistMatch> ordered = orderByB ? Rows : Rows.OrderBy(x => x.InA ?? int.MaxValue);
        return new(name, [.. ordered.Select(Copy)]);
    }
}
