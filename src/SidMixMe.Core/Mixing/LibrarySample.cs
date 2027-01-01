using SidMixMe.Audio;
using SidMixMe.Library;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

// A local bookmark, never a stored recording. Inserted clips carry their own
// source and automation, so sharing a project never requires this library.
internal sealed record LibrarySample(string Id, string File, string Md5, int Song, int Chips, double Length,
    string Name, int Voice, VoiceRole Role, double From, double Period, double Bpm, string? Key,
    double Semitones, double Tuning, ChipSound? Sound, DjCell Cell, bool Favourite = false, int Rating = 0,
    bool ProtectTempo = false, int? TempoLimit = null, string Collection = "", string Tags = "", TempoBounds? Directional = null)
{
    internal bool Valid => Guid.TryParse(Id, out _) && !string.IsNullOrWhiteSpace(File) && Path.IsPathFullyQualified(File)
        && Md5 is { Length: 32 } && Md5.All(Uri.IsHexDigit) && Song > 0 && Chips is >= 1 and <= 3
        && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 80 && Voice >= 1 && Voice <= 3 * Chips
        && Enum.IsDefined(Role) && double.IsFinite(Length) && From >= 0 && Period is >= 0.1 and <= 24
        && From + Period <= Length + 1e-6 && Bpm is >= Beats.MinBpm and <= Beats.MaxBpm
        && Collection is { Length: <= 60 } && Tags is { Length: <= 240 } && Key is not { Length: > 32 }
        && !Collection.Any(char.IsControl) && !Tags.Any(char.IsControl)
        && double.IsFinite(Semitones) && double.IsFinite(Tuning) && Sound is not { IsValid: false }
        && Cell is { Notes: < 4096, Height: <= 108 } && Rating is >= 0 and <= 5 && Directional is not { Valid: false } && TempoLimit is not (< 0 or >= 100);

    internal static LibrarySample[] Available(IEnumerable<LibrarySample> entries, CancellationToken cancel)
    {
        var result = new List<LibrarySample>();
        foreach (var group in entries.Where(e => e is { Valid: true }).GroupBy(e => e.File))
        {
            cancel.ThrowIfCancellationRequested();
            RepairCandidate source;
            try { source = RepairCandidate.Read(group.Key); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException) { continue; }
            result.AddRange(group.Where(e => string.Equals(e.Md5, source.Md5, StringComparison.OrdinalIgnoreCase) && e.Chips == source.Header.Chips &&
                e.Song <= source.Header.Songs));
        }
        return [.. result];
    }

    internal static LibrarySample[] Repair(IReadOnlyList<LibrarySample> entries, IEnumerable<string> roots, CancellationToken cancel)
    {
        var known = Available(entries, cancel).Select(e => e.Id).ToHashSet();
        var problems = entries.Where(e => !known.Contains(e.Id)).GroupBy(e => (e.File, e.Md5))
            .ToDictionary(g => g.Key, g => new SourceProblem(g.Key.File, g.Key.Md5,
                [.. g.Select(e => e.Song).Distinct()], System.IO.File.Exists(g.Key.File)));
        ProjectRepair.Search([.. problems.Values], roots, token: cancel);
        var result = new List<LibrarySample>();
        foreach (var old in entries)
        {
            cancel.ThrowIfCancellationRequested();
            if (problems.TryGetValue((old.File, old.Md5), out var issue) &&
                issue.Selection is { } choice && issue.Exact(choice))
                result.Add(old with { File = choice.File });
        }
        // Verify bytes and subtunes again, including changes during a long scan.
        return Available(result, cancel);
    }
}

internal static partial class DjMix
{
    internal static LibrarySample Capture(Clip clip, int voice, VoiceRole role, double arranged, double bars, string name)
    {
        var source = RepairCandidate.Read(clip.File);
        if (clip.Md5 is not null && !string.Equals(source.Md5, clip.Md5, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This SID has changed. Repair its source first.");
        double position = clip.ToTune(arranged);
        var grid = Beats.Grid(clip, position);
        var part = clip.Analysis?.Sections?.At(position);
        if (!clip.GridByHand && clip.GridAnchors is not { Length: > 0 } && part is { Stable: true })
            grid = (part.FirstBeat, part.Bpm, part.To);
        if (grid.Bpm is not > 0) throw new InvalidOperationException("Set the source BPM first.");
        double bpm = grid.Bpm.Value, bar = 240 / bpm;
        double from = grid.Origin + Math.Floor((position - grid.Origin) / bar + 1e-6) * bar;
        if (from < 0) from += bar;
        double period = bars * bar;
        if (clip.Sample != null)
        {
            var info = SampleInfo(clip);
            (voice, from, period) = (info.Voice, clip.In, info.Length);
        }
        else if (from + period > grid.Until + 1e-6)
            throw new InvalidOperationException("Choose a shorter loop inside one tempo grid.");
        var entry = new LibrarySample(Guid.NewGuid().ToString("N"), Path.GetFullPath(clip.File), source.Md5, clip.Song,
            source.Header.Chips, clip.Length, name.Trim(), voice, role, from, period, bpm, part?.Key ?? clip.Key, clip.Semitones,
            clip.Tuning, clip.Sound, Signature(clip, from, voice), ProtectTempo: clip.ProtectTempo, TempoLimit: clip.TempoLimit, Directional: clip.Directional);
        if (!entry.Valid || clip.Song > source.Header.Songs || TrackIndex(voice) >= clip.Tracks.Count)
            throw new InvalidOperationException("Check the name, voice and loop length against this SID.");
        return entry;
    }

    internal static Clip SampleSource(LibrarySample e) => new()
    {
        File = e.File, Md5 = e.Md5, Song = e.Song, Length = e.Length, Title = e.Name,
        In = e.From, Out = e.From + e.Period, Bpm = e.Bpm, FirstBeat = e.From, Key = e.Key, GridByHand = true,
        Sound = e.Sound, Semitones = e.Semitones, Tuning = e.Tuning, ProtectTempo = e.ProtectTempo, TempoLimit = e.TempoLimit, Directional = e.Directional,
        Tracks = [.. Enumerable.Range(0, e.Chips * Clip.TracksPerChip).Select(i => new Track { Mute = i != TrackIndex(e.Voice) })]
    };

    // Solo audition can follow the local playback tempo even where a permanent
    // insert would be blocked by another clip, an overlap or a protected cue.
    internal static Clip SampleAtTempo(Mix mix, LibrarySample entry, double seconds, int limit)
    {
        Clip sample = SampleSource(entry);
        var host = mix.Decks.FirstOrDefault(c => c.Start <= seconds && seconds < MixPlan.EndOf(c));
        if (host is null) throw new InvalidOperationException("Move the playhead onto a tune first.");
        var map = new TimeMap(host.Speed, host.Tempo);
        double at = map.ToArranged(map.ToHeard(host.In) + seconds - host.Start);
        if (Beats.Tempo(host, at) is not double bpm)
            throw new InvalidOperationException("Set a tempo for the tune at the playhead first.");
        double speed = bpm * map.TempoAt(at) / entry.Bpm;
        if (!double.IsFinite(speed) || Math.Abs(speed - 1) > Math.Min(0.15, sample.LimitFor(limit, speed)) + 1e-8)
            throw new InvalidOperationException("The tempo at the playhead is outside the sample's speed limit.");
        sample.Speed = Math.Abs(speed - 1) < 1e-8 ? 1 : speed;
        sample.KeepPitch = Math.Abs(speed - 1) > 0.00055;
        return sample;
    }

    private static SamplePhrase SavedPhrase(LibrarySample e) => new(SampleSource(e),
        new(0, e.Length, e.Bpm, e.From, 1, null), 240 / e.Bpm, e.From, default);

    private static Insert? SavedInsert(Slot space, LibrarySample e, SamplePhrase source, int limit, int? manual = null)
    {
        var host = space.Host;
        if (host.Clip.Song == e.Song && (host.Clip.File == e.File || host.Clip.Md5 == e.Md5)) return null;
        // Manual slots already contain the chosen number of repetitions.
        double fraction = manual.HasValue ? 1.0 / space.Bars : e.Period / source.Bar / space.Bars;
        int plays = manual ?? Math.Min(8, (int)Math.Floor(Math.Min(1 / fraction, (e.Length - e.From) / e.Period) + 1e-6));
        if (plays is < 2 or > 8 || e.From + e.Period * plays > e.Length + 1e-6) return null;
        double shift = Math.Abs(e.Period / (space.Duration * fraction) - 1);
        if (shift > Math.Min(0.15, source.Clip.LimitFor(limit, e.Period / (space.Duration * fraction))) + 1e-8) return null;
        if (e.Role != VoiceRole.Drums &&
            (!MusicKey.Fits(host.Key, e.Key) || Math.Abs(host.Clip.Semitones - e.Semitones) >= 0.1)) return null;
        var h = host.Voices;
        int replace = h[e.Role];
        if (e.Role == VoiceRole.Melody && replace != 0 && (replace == h.Bass || replace == h.Drums)) return null;
        if (e.Role != VoiceRole.Melody && replace == h.Melody)
        {
            if (e.Role == VoiceRole.Bass && replace != 0) return null;
            replace = 0;
        }
        var actual = space with { Duration = space.Duration * fraction * plays, Bars = plays,
            Until = space.From + (space.Until - space.From) * fraction * plays };
        return new(actual, source, e.From, e.Period, e.Voice, e.Role, replace,
            space.Score + 1 + (e.Favourite ? 1 : 0) + e.Rating * 0.25 - 12 * shift);
    }

    // Shared by drag/drop, keyboard insertion and the in-context preview.
    internal static Clip PlaceLibrarySample(Mix mix, LibrarySample entry, double seconds, int plays, int limit)
    {
        var host = mix.Decks.FirstOrDefault(c => c.Start <= seconds && seconds < MixPlan.EndOf(c));
        if (!entry.Valid || host is null || host.Lane >= 2 || Blend.Protected(mix).Contains(host))
            throw new InvalidOperationException("Choose an unlocked tune on lane 1 or 2.");
        var time = new TimeMap(host.Speed, host.Tempo);
        double at = time.ToArranged(time.ToHeard(host.In) + seconds - host.Start);
        var phrase = SamplePhrases(host).FirstOrDefault(p => p.Part.From <= at && at < p.Part.To);
        if (phrase is null) throw new InvalidOperationException("Choose a stable, analysed section with a beat grid.");
        double from = phrase.Align(Math.Max(at - phrase.Bar / 2, Math.Max(host.In, phrase.Part.From)));
        double until = from + phrase.Bar * entry.Period * entry.Bpm / 240 * plays;
        double start = host.Start + time.ToHeard(from) - time.ToHeard(host.In);
        double duration = time.ToHeard(until) - time.ToHeard(from);
        if (from < (host.FadeIn?.Tempo?.To ?? host.FadeIn?.To ?? host.In) ||
            until > Math.Min(phrase.Part.To, host.FadeOut?.Tempo?.From ?? host.FadeOut?.From ?? host.Out) + 1e-6 ||
            host.CoversHighlight(from, until) || Math.Abs(time.TempoAt(from) - time.TempoAt(until)) > 0.001 ||
            host.Tempo.Points.Any(p => p.At > from && p.At < until) ||
            mix.Clips.Any(c => c != host && c.Start < start + duration - 1e-6 && MixPlan.EndOf(c) > start + 1e-6))
            throw new InvalidOperationException("Choose a free section away from transitions and protected passages.");
        var slot = new Slot(phrase, from, until, start, duration, plays, 0);
        var pick = SavedInsert(slot, entry, SavedPhrase(entry), limit, plays);
        if (pick is null || !double.IsFinite(SampleFit(pick, entry.Cell)))
            throw new InvalidOperationException("Try another tune, voice or length. Check key, pitch and tempo limits.");
        var sample = MakeSample(pick, null);
        sample.BuiltStart = null;
        sample.BuiltStamp = null;
        return sample;
    }
}
