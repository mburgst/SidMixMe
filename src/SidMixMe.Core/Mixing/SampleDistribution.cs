using System.Numerics;
using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    private static DjCell Signature(Clip clip, double from, int voice)
    {
        if (clip.Analysis is not { Patterns: { } grid, Bpm: > 0 } a) return default;
        int bar = (int)Math.Floor((from - a.FirstBeat) * a.Bpm.Value / 240 + 1e-6);
        return grid.Cell(bar, voice);
    }

    // Unknown patterns leave the existing key and tempo checks in force.
    private static double SampleFit(Insert pick, DjCell donor)
    {
        if (donor.Hits == 0) return 0;
        var host = pick.Space.Host;
        DjCell At(int n) => Signature(host.Clip, pick.Space.From, n);
        var pulse = At(host.Voices.Drums);
        var lead = At(host.Voices.Melody);
        double rhythm = donor.Similarity(pulse);
        if (pick.Role == VoiceRole.Drums) return rhythm;
        bool replacesLead = pick.HostVoice == host.Voices.Melody && !IsLayer(pick);
        if (replacesLead) lead = default;
        double? melodyFit = replacesLead ? null : SampleHarmony(pick, host.Voices.Melody);
        double? bassFit = pick.Role == VoiceRole.Bass ? null : SampleHarmony(pick, host.Voices.Bass);
        if (melodyFit is < -0.2 || bassFit is < -0.2) return double.NegativeInfinity;
        double crowd = lead.Height > 0 && Math.Abs(lead.Height - donor.Height) <= 4 ? donor.Similarity(lead) : 0;
        if ((melodyFit ?? bassFit) is double local)
        {
            if (melodyFit.HasValue && bassFit.HasValue) local = (local + bassFit.Value) / 2;
            return rhythm * 0.4 + 1.5 * local - crowd;
        }
        int notes = lead.Notes;
        if (pick.Role != VoiceRole.Bass) notes |= At(host.Voices.Bass).Notes;
        if (notes == 0 || donor.Notes == 0) return rhythm * 0.4;
        int shared = BitOperations.PopCount((uint)(donor.Notes & notes));
        int adjacent = ((notes << 1) | (notes >> 11) | (notes >> 1) | (notes << 11)) & 4095;
        int clashes = BitOperations.PopCount((uint)(donor.Notes & adjacent & ~notes));
        if (shared == 0 && clashes > 0 && BitOperations.PopCount((uint)notes) <= 4) return double.NegativeInfinity;
        return rhythm * 0.4 + (shared - clashes) * 0.25 - crowd;
    }

    private static bool IsLayer(Insert pick) => pick.Role is not (VoiceRole.Bass or VoiceRole.Melody) || pick.HostVoice == 0;

    // The costly donor search depends on the slot's tempo, role and key, but
    // not its absolute time. Scope the cache to one host and planning pass so
    // changing a grid, key, role or source never needs explicit invalidation.
    private readonly record struct CandidateKey(SamplePhrase Source, int Bars, double Duration, VoiceRole Prefer,
        VoiceNumbers Voices, string? Key);

    private static void Distribute(List<Clip> clips, Clip[] decks, BlendOptions options,
        HashSet<string> held, Dictionary<string, Queue<string>> ids, CancellationToken cancel)
    {
        var phrases = decks.Select(c => SamplePhrases(c).ToArray()).ToArray();
        var library = (options.LocalSamples ?? []).Where(e => e.Valid).Select(e => (Entry: e, Source: SavedPhrase(e))).ToArray();
        var ends = decks.Select(MixPlan.EndOf).ToArray();
        var reserved = clips.Where(c => c.Sample != null).Select(c => (c.Start, End: MixPlan.EndOf(c))).ToList();
        bool creative = options.Intensity == SampleIntensity.Creative ||
            options.Intensity == SampleIntensity.Balanced && options.Mode == DjMode.Creative;
        bool subtle = options.Intensity == SampleIntensity.Subtle ||
            options.Intensity == SampleIntensity.Balanced && options.Mode == DjMode.Classic;
        double gap = options.SampleGap > 0 ? options.SampleGap : subtle ? 45 : creative ? 3 : 8;
        VoiceRole[] roles = [VoiceRole.Drums, VoiceRole.Bass, VoiceRole.Arpeggio];
        var used = new Dictionary<(string File, int Song, int Voice, double From), int>();
        (string File, int Song)? last = null;
        int count = 0, lastHost = -2;
        double after = 0;
        var cache = new Dictionary<CandidateKey, Insert?>();
        for (int i = 0; i < decks.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var host = decks[i];
            if (i > 0) after = Math.Max(after, ends[i - 1]);
            if (held.Contains(host.Id) || host.Lane >= 2 || host.LockTransition || subtle && lastHost == i - 1) continue;
            double before = i + 1 < decks.Length ? decks[i + 1].Start : ends[i];
            cache.Clear();
            double room = before - Math.Max(after, host.Start);
            int budget = creative ? 2 : 1;
            if (Measured(host) && !subtle && room >= 75) budget = creative ? (room >= 135 ? 4 : 3) : 2;
            var entry = host.FadeIn?.Dj?.Style;
            var exit = i + 1 < decks.Length ? decks[i + 1].FadeIn?.Dj?.Style : null;
            // Keep a deliberate lull open. Avoid stacking a further quote
            // between two busy handovers or a pair of bass trades.
            if (options.Energy?.At((i + 0.5) / decks.Length) is < 0.2 && !creative) continue;
            if (entry is Mash or Cuts && exit is Mash or Cuts) budget = Math.Min(budget, creative ? 1 : 0);
            var existing = clips.Where(c => c.Sample?.HostId == host.Id).ToArray();
            var local = existing.Select(c => (c.Md5 ?? c.File, c.Song, SampleInfo(c).Voice, Math.Round(c.In, 3))).ToHashSet();
            var chosen = new HashSet<VoiceRole>();
            for (int pass = existing.Length; pass < budget; pass++)
            {
                var prefer = roles[(i + pass) % roles.Length];
                Insert? best = null;
                void Consider(Insert? pick, DjCell? saved = null)
                {
                    if (pick is null) return;
                    var other = pick.Source.Clip;
                    var source = (other.Md5 ?? other.File, other.Song);
                    var id = (source.Item1, source.Song, pick.Voice, Math.Round(pick.From, 3));
                    if (local.Contains(id)) return;
                    double penalty = last == source ? 0.5 : 0;
                    if (chosen.Contains(pick.Role)) penalty += 1.25;
                    if (pick.Role == VoiceRole.Bass && (entry == Bass || exit == Bass)) penalty += 1.5;
                    if (used.TryGetValue(id, out int recent))
                    {
                        if (recent == count) return;
                        penalty += 3.0 / (count - recent);
                    }
                    double score = pick.Score - penalty + SampleFit(pick, saved ?? Signature(other, pick.From, pick.Voice));
                    if (double.IsFinite(score) && (best is null || score > best.Score)) best = pick with { Score = score };
                }

                foreach (var slot in Spaces(host, phrases[i], after, before, i == 0, late: pass % 2 == 1))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (reserved.Any(r => r.Start < slot.Start + slot.Duration + gap && r.End + gap > slot.Start)) continue;
                    for (int j = Math.Max(0, i - 3); j <= Math.Min(decks.Length - 1, i + 3); j++)
                    {
                        var other = decks[j];
                        if (other.Song == host.Song && (other.File == host.File ||
                            host.Md5 is not null && other.Md5 == host.Md5)) continue;
                        foreach (var source in phrases[j])
                        {
                            var key = new CandidateKey(source, slot.Bars, slot.Duration, prefer, slot.Host.Voices, slot.Host.Key);
                            if (!cache.TryGetValue(key, out var pick))
                            {
                                pick = Choose(slot, source, prefer, options.MaxTempoPercent);
                                if (cache.Count < 4096) cache[key] = pick;
                            }
                            else if (pick != null)
                            {
                                double scale = pick.Space.Duration / slot.Duration;
                                pick = pick with { Score = pick.Score - pick.Space.Score + slot.Score,
                                    Space = slot with { Duration = pick.Space.Duration, Until = slot.From + (slot.Until - slot.From) * scale } };
                            }
                            if (pick != null) Consider(SelectCycle(pick));
                            if (creative && j < i) Consider(Recall(slot, source, options.MaxTempoPercent));
                        }
                    }
                    foreach (var item in library)
                        Consider(SavedInsert(slot, item.Entry, item.Source, options.MaxTempoPercent), item.Entry.Cell);
                }
                if (best is null) continue;
                var sample = MakeSample(best, ids.TryGetValue(host.Id, out var saved) && saved.TryDequeue(out var id) ? id : null);
                chosen.Add(best.Role);
                clips.Add(sample);
                reserved.Add((sample.Start, MixPlan.EndOf(sample)));
                last = (sample.Md5 ?? sample.File, sample.Song);
                local.Add((last.Value.File, sample.Song, best.Voice, Math.Round(best.From, 3)));
                used[(last.Value.File, sample.Song, best.Voice, Math.Round(best.From, 3))] = ++count;
                lastHost = i;
            }
        }
    }
}
