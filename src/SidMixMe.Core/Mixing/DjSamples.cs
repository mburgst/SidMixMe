using System.Text.Json.Serialization;
using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

// Only generated inserts carry this link. An ordinary clip on lane 3 is still a deck.
internal sealed record DjSample(string HostId, int HostVoice, double At, double Until)
{
    // The association survives switching between a layer and a voice exchange.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Layer { get; init; }

    internal bool Valid => !string.IsNullOrEmpty(HostId) && HostVoice is >= 0 and <= 9
        && double.IsFinite(At) && double.IsFinite(Until) && Until > At;
}

public sealed partial class Clip
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal DjSample? Sample { get; set; }
}

public sealed partial class Mix
{
    [JsonIgnore] internal IEnumerable<Clip> Decks => Clips.Where(c => c.Sample is null);
}

internal static partial class DjMix
{
    private sealed record SamplePhrase(Clip Clip, TuneSection Part, double Bar, double Beat, VoiceNumbers Voices)
    {
        public double Align(double from) => Beat + Math.Ceiling((from - Beat) / Bar - 1e-8) * Bar;
        public string? Key => Part.Key ?? Clip.Key;
    }

    private static IEnumerable<SamplePhrase> SamplePhrases(Clip clip)
    {
        if (clip.Analysis is not { } analysis || clip.Loop is not null || clip.Locked || clip.Mute ||
            clip.Gain <= 0 || clip.RoleMap is { Active: true } || clip.Tracks.Any(t => t.Solo)) yield break;

        var map = clip.RoleMap ?? VoiceMap.Detect(clip);
        TuneSection[] sections = analysis.Sections?.Items ??
            [new(0, clip.Length, clip.Bpm, clip.FirstBeat, analysis.Confidence, analysis.Roles)];
        foreach (var part in sections)
        {
            if (part.Roles is not { } roles || part.Loudness < -48 || part.Energy < 0.04) continue;
            var grid = Beats.Grid(clip, part.From);
            bool manual = clip.GridByHand || clip.GridAnchors is { Length: > 0 };
            double? bpm = manual ? grid.Bpm : part.Stable ? part.Bpm : null;
            if (bpm is not > 0) continue;
            var region = map?.Regions[map.IndexAt(part.From)];
            int Audible(VoiceRole role, int fallback)
            {
                int n = region?.Number(role) ?? fallback;
                return n is >= 1 and <= 9 && TrackIndex(n) < clip.Tracks.Count &&
                    clip.Tracks[TrackIndex(n)] is { Mute: false, Gain: > 0, Loop: null or { Dj: true } } ? n : 0;
            }
            yield return new(clip, part with { To = Math.Min(part.To, grid.Until) },
                240 / bpm.Value, manual ? grid.Origin : part.FirstBeat,
                new(Audible(VoiceRole.Bass, roles.Bass), Audible(VoiceRole.Drums, roles.Drums),
                    Audible(VoiceRole.Melody, roles.Melody), Audible(VoiceRole.Arpeggio, 0)));
        }
    }

    private sealed record Slot(SamplePhrase Host, double From, double Until, double Start, double Duration, int Bars, double Score);

    // Stay inside one measured section and outside both overlaps, including the tempo recovery.
    private static IEnumerable<Slot> Spaces(Clip clip, SamplePhrase[] phrases, double after, double before, bool opening, bool late = false)
    {
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double offset = clip.Start - time.ToHeard(clip.In);
        double lo = Math.Max(clip.In, clip.FadeIn?.Tempo?.To ?? clip.FadeIn?.To ?? clip.In);
        double hi = Math.Min(clip.Out - 1, clip.FadeOut?.Tempo?.From ?? clip.FadeOut?.From ?? clip.Out);
        foreach (var p in phrases)
        {
            // Establish the opening tune on its own. Leave at least one bar of
            // the new groove on either side of an insert after a handover.
            if (opening && p.Part.Kind == SectionKind.Intro) continue;
            double rest = opening ? 4 : 1;
            double from = p.Align(Math.Max(lo + rest * p.Bar, p.Part.From));
            double room = Math.Min(hi - p.Bar, p.Part.To) - from;
            int bars = room >= 8 * p.Bar ? 8 : room >= 4 * p.Bar ? 4 : 2;
            if (room < bars * p.Bar) continue;
            if (late) from += Math.Floor((room - bars * p.Bar) / p.Bar) * p.Bar;
            double to = from + bars * p.Bar;
            if (clip.CoversHighlight(from, to)) continue;
            double start = offset + time.ToHeard(from), end = offset + time.ToHeard(to);
            if (start < after || end > before || Math.Abs(time.TempoAt(from) - time.TempoAt(to)) > 0.001 ||
                clip.Tempo.Points.Any(pt => pt.At > from && pt.At < to)) continue;
            double score = (p.Part.Kind == SectionKind.Break ? 3 : 0) + (bars >= 4 ? 1 : 0)
                - p.Part.LeadActivity - (p.Part.Energy ?? 0.5);
            if (Measured(clip))
            {
                var grid = clip.Analysis!.Patterns!;
                int first = (int)Math.Floor(BeatAt(clip, from) / 4 + 1e-6);
                int last = (int)Math.Ceiling(BeatAt(clip, to) / 4 - 1e-6);
                int rests = 0, refrain = 0;
                for (int i = first; i < last; i++)
                {
                    if (grid.Part(i) == DjPart.Break) rests++;
                    if (grid.Part(i) == DjPart.Refrain) refrain++;
                }
                score += (3.0 * rests - 4.0 * refrain) / Math.Max(1, last - first);
            }
            yield return new(p, from, to, start, end - start, bars, score);
        }
    }

    private sealed record Insert(Slot Space, SamplePhrase Source, double From, double Period, int Voice,
        VoiceRole Role, int HostVoice, double Score);

    private static Insert? Choose(Slot space, SamplePhrase source, VoiceRole prefer, int limit,
        double length = 1, int voiceFilter = 0)
    {
        var host = space.Host;
        var clip = source.Clip;
        // A two-beat cell works at double time, too. Never force a distant tempo.
        double heardBar = space.Duration / space.Bars / length;
        double period = source.Bar;
        // In the same 3:4 case as the main transition, count three beats of the
        // slower tune against four fast ones. Keep both SID players at native speed.
        if (Math.Abs(period * 0.75 / heardBar - 1) < 0.002) period *= 0.75;
        else if (Math.Abs(heardBar * 0.75 / period - 1) < 0.002)
        {
            space = space with { Duration = space.Duration * 0.75,
                Until = space.From + (space.Until - space.From) * 0.75 };
            heardBar *= 0.75;
        }
        else if (period / heardBar > 1.65) period /= 2;
        else if (period / heardBar < 0.65) period *= 2;
        double shift = Math.Abs(period / heardBar - 1);
        if (shift > Math.Min(0.15, clip.LimitFor(limit, period / heardBar)) + 1e-8) return null;
        period *= length;
        double from = source.Align(source.Part.From);
        if (from + period > source.Part.To || from + period * space.Bars > clip.Length) return null;

        var v = source.Voices;
        var h = host.Voices;
        bool fits = MusicKey.Fits(host.Key, source.Key) && Math.Abs(host.Clip.Semitones - clip.Semitones) < 0.1;
        Insert? best = null;
        void Try(VoiceRole role, int voice, int replace, bool tonal)
        {
            if (voiceFilter > 0 && voice != voiceFilter) return;
            if (voice == 0 || voice == v.Melody || tonal && !fits) return;
            if (replace == h.Melody) replace = 0;
            if (role == VoiceRole.Bass && h.Bass != 0 && replace == 0) return;
            double score = space.Score + (role == prefer ? 1 : 0) + (replace > 0 ? 0.4 : 0)
                + (source.Part.Energy ?? 0.5) - 12 * shift;
            double pickFrom = from;
            // The editor offers its own downbeat choices. For automatic inserts,
            // measure the actual oscillator instead of taking the first bar of a
            // twelve-second section (which may still be a rest or another role).
            if (voiceFilter == 0 && !clip.GridByHand && clip.GridAnchors is not { Length: > 0 } &&
                clip.Analysis is { Patterns: { } grid, Bpm: > 0 } scan)
            {
                double bar = 240 / scan.Bpm.Value;
                if (Math.Abs(source.Bar / bar - 1) < 0.005)
                {
                    int first = Math.Max(0, (int)Math.Ceiling((source.Part.From - scan.FirstBeat) / bar));
                    double quality = double.NegativeInfinity;
                    for (int j = first; j < grid.Pulse.Length; j++)
                    {
                        double at = scan.FirstBeat + j * bar;
                        if (at + period > source.Part.To || at + period * space.Bars > clip.Length) break;
                        var cell = grid.Cell(j, voice);
                        if (cell.Hits < 2 || grid.Pulse[j] < 50) continue;
                        if (clip.RoleMap is not { Edited: true } && (role switch
                        {
                            VoiceRole.Bass => cell.Height is 0 or > 55,
                            VoiceRole.Drums => cell.Noise == 0 && cell.Notes != 0,
                            _ => cell.Height < 45 || cell.Notes == 0
                        })) continue;
                        double value = cell.Similarity(grid.Cell(j + 1, voice)) + Math.Min(1, cell.Hits / 8.0);
                        if (grid.Part(j) == DjPart.Motif) value += 0.35;
                        if (grid.Part(j) == DjPart.Break) value -= 0.5;
                        if (value > quality) (quality, pickFrom) = (value, at);
                    }
                    if (!double.IsFinite(quality)) return;
                    score += quality - 1;
                }
            }
            if (best is null || score > best.Score)
                best = new(space, source, pickFrom, period, voice, role, replace, score);
        }
        // A drum and a bass often share one SID oscillator. A borrowed bass
        // belongs on the bass fader even if its first attack sounds like a kick.
        if (v.Drums != v.Bass) Try(VoiceRole.Drums, v.Drums, h.Drums, v.Drums == v.Arpeggio);
        Try(VoiceRole.Bass, v.Bass, h.Bass, true);
        if (v.Arpeggio != v.Bass) Try(VoiceRole.Arpeggio, v.Arpeggio, h.Arpeggio, true);
        return best;
    }

    private static Clip MakeSample(Insert pick, string? id)
    {
        var src = pick.Source.Clip;
        double from = pick.From, bar = pick.Period, to = from + bar * pick.Space.Bars;
        int track = TrackIndex(pick.Voice);
        string label = $"{pick.Role} V{pick.Voice}";
        double speed = (to - from) / pick.Space.Duration;
        bool layer = IsLayer(pick);
        var sample = new Clip
        {
            Sample = new(pick.Space.Host.Clip.Id, pick.HostVoice, pick.Space.From, pick.Space.Until) { Layer = layer },
            File = src.File, Md5 = src.Md5, Song = src.Song, Length = src.Length, Author = src.Author,
            Title = $"{src.Title} / {label}", Sound = src.Sound, Analysis = src.Analysis, RoleMap = src.RoleMap,
            ProtectTempo = src.ProtectTempo, TempoLimit = src.TempoLimit, Directional = src.Directional,
            LevelDb = src.LevelDb, SkipLeveling = src.SkipLeveling, Tuning = src.Tuning, Key = pick.Source.Key,
            Bpm = 240 / pick.Source.Bar, FirstBeat = pick.Source.Beat, GridByHand = true,
            Semitones = src.Semitones, Speed = Math.Abs(speed - 1) < 1e-8 ? 1 : speed,
            // A sub-cent change needs only a tiny rate adjustment. Reuse the
            // original stems instead of rendering a whole pitch-corrected SID.
            KeepPitch = Math.Abs(speed - 1) > 0.00055,
            In = from, Out = to, Start = pick.Space.Start, Lane = 2, Colour = 7,
            HotCues = [new(0, from, label, 7, HotCueKind.Loop)],
            Tracks = [.. src.Tracks.Select((_, i) => i != track ? new Track { Mute = true }
                : new Track { Loop = new VoiceLoop(from, from + bar, to) { CrossfadeMs = 4 } })]
        };
        if (id is not null) sample.Id = id;
        var volume = sample.Volume;
        double gain = layer ? pick.Role == VoiceRole.Arpeggio ? 0.55 : 0.68 : 0.9;
        if (layer && pick.Space.Host.Part.Loudness is double bed && pick.Source.Part.Loudness is double loop)
        {
            // Section levels are full-SID estimates. Only attenuate a loud
            // donor, never boost a quiet section on the strength of the estimate.
            double excess = loop + src.LevelDb - bed - pick.Space.Host.Clip.LevelDb;
            gain *= Math.Pow(10, -Math.Clamp(excess, 0, 6) / 20);
        }
        volume.Add(from, 0);
        volume.Add(from + 0.012, layer ? gain * 0.6 : gain);
        if (layer) volume.Add(from + bar / 2, gain);
        volume.Add(to - bar / 2, gain);
        // Leave an upbeat of space for the original part to return.
        if (pick.Role == VoiceRole.Drums)
        {
            volume.Add(to - bar * 0.30, 0);
            volume.Add(to - bar * 0.25, gain);
        }
        volume.Add(to - bar / 8, 0);
        volume.Add(to, 0);
        MixUpdate.MarkBuilt(sample);
        return sample;
    }

    private static bool Edited(Clip sample) =>
        sample.Locked || sample.LockTransition || !MixUpdate.StillAutomatic(sample);

    // Reblending a single pair can move every later tune. Reuse the saved
    // positions on the original grid, even before analysis finishes on reload.
    internal static void Follow(Mix mix, BlendOptions options)
    {
        if (!mix.Clips.Any(c => c.Sample is not null)) return;
        var hosts = mix.Decks.ToLookup(c => c.Id);
        mix.Clips.RemoveAll(c => c.Sample is { } link && !Edited(c) &&
            hosts[link.HostId].FirstOrDefault() is { } host && !Align(c, host, options));
    }

    private static bool Align(Clip sample, Clip host, BlendOptions options)
    {
        var link = sample.Sample!;
        if (link.At < host.In || link.Until > host.Out ||
            link.At < host.FadeIn?.To || link.Until > host.FadeOut?.From) return false;
        var time = new TimeMap(host.Speed, host.Tempo);
        double start = time.ToHeard(link.At);
        double speed = (sample.Out - sample.In) / (time.ToHeard(link.Until) - start);
        if (!double.IsFinite(speed) || Math.Abs(speed - 1) > Math.Min(0.15, sample.LimitFor(options.MaxTempoPercent, speed)) + 1e-8)
            return false;
        sample.Start = host.Start + start - time.ToHeard(host.In);
        sample.Speed = Math.Abs(speed - 1) < 1e-8 ? 1 : speed;
        sample.KeepPitch = Math.Abs(speed - 1) > 0.00055;
        MixUpdate.MarkBuilt(sample);
        return true;
    }

    internal static void ArrangeSamples(List<Clip> clips, BlendOptions options,
        IReadOnlyList<Clip>? previous = null, CancellationToken cancel = default)
    {
        var old = (previous ?? clips).Where(c => c.Sample is not null).ToArray();
        if (!options.DjMix && old.Length == 0) return;
        clips.RemoveAll(c => c.Sample is not null);
        var decks = clips.OrderBy(c => c.Start).ToArray();
        var hosts = decks.ToLookup(c => c.Id);
        var held = new HashSet<string>();
        var ids = new Dictionary<string, Queue<string>>();
        foreach (var sample in old)
        {
            string host = sample.Sample!.HostId;
            if (Edited(sample))
            {
                clips.Add(previous is null ? sample : sample.Copy());
            }
            else if (options.DjMix && hosts[host].FirstOrDefault() is { } deck &&
                (deck.Analysis is null || deck.Locked || deck.LockTransition))
            {
                var kept = previous is null ? sample : sample.Copy();
                if (Align(kept, deck, options)) clips.Add(kept);
                held.Add(host);
            }
            else
            {
                if (!ids.TryGetValue(host, out var saved)) ids[host] = saved = new();
                saved.Enqueue(sample.Id);
            }
        }
        if (options.DjMix && (decks.Length > 1 || options.LocalSamples?.Length > 0))
            Distribute(clips, decks, options, held, ids, cancel);
    }

    // Only the private playback plan gets the complementary envelope. Muting or deleting
    // an insert therefore restores the original voice, even after a project reload.
    internal static void DuckSamples(List<ClipPlan> plans)
    {
        Dictionary<string, ClipPlan>? hosts = null;
        foreach (var insert in plans)
        {
            var sample = insert.Clip;
            if (sample.Sample is not { Layer: false, HostVoice: >= 1 and <= 9 } link || sample.Gain <= 0 ||
                !insert.Tracks.Any(t => t.Audible && t.FollowsVoices is null && t.Settings.Gain > 0)) continue;
            if (hosts == null)
            {
                hosts = [];
                foreach (var plan in plans)
                    if (plan.Clip.Sample == null) hosts.TryAdd(plan.Clip.Id, plan);
            }
            var host = hosts.GetValueOrDefault(link.HostId);
            int index = TrackIndex(link.HostVoice);
            if (host is null || index >= host.Tracks.Length || host.Clip.RoleMap is { Active: true } ||
                sample.Start < host.Clip.Start || insert.End > host.End) continue;
            var volume = host.Tracks[index].Settings.Volume;
            if (volume.Points.Any(p => p.Dj == DjSide.None)) continue;
            double Position(double at) => host.Time.ToArranged(host.HeardIn + sample.Start - host.Clip.Start
                + insert.Time.ToHeard(at) - insert.HeardIn);
            double from = Position(sample.In), to = Position(sample.Out);
            if (from < host.Clip.FadeIn?.To || to > host.Clip.FadeOut?.From) continue;
            volume.Add(from, 1);
            foreach (var point in sample.Volume.Points)
                if (point.At > sample.In && point.At < sample.Out)
                    volume.Add(Position(point.At), Math.Clamp(1 - point.Value * sample.Gain, 0, 1));
            volume.Add(to, 1);
        }
    }
}
