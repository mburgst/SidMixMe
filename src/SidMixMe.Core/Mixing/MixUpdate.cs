using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Audio;

namespace SidMixMe.Mixing;

/// <summary>Reconcile a fresh automatic mix with an edited timeline by occurrence, not by filename.</summary>
public static class MixUpdate
{
    private sealed record Slot(Clip Clip, Clip? Old, Clip? Draft, bool Edited, bool Fixed);

    // Repacking can change paths and checksums. Moving a block must not make it a hand edit.
    private static string Stamp(Clip clip)
    {
        Clip copy = clip.Copy();
        copy.BuiltStamp = copy.Md5 = null;
        copy.BuiltStart = null;
        copy.File = "";
        copy.Start = 0;
        copy.Locked = copy.LockTransition = false;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(copy, Mix.Json)));
    }

    public static void MarkBuilt(Clip clip)
    {
        clip.BuiltStamp = Stamp(clip);
        clip.BuiltStart = clip.Start;
    }

    internal static bool StillAutomatic(Clip clip) => clip.BuiltStart == clip.Start && clip.BuiltStamp == Stamp(clip);

    public static List<Clip> Reconcile(Mix original, List<Clip> generated, BlendOptions? options = null)
    {
        var clips = ReconcileDecks(original, generated, options);
        DjMix.ArrangeSamples(clips, options ?? original.Options?.Blend ?? new(), original.Clips);
        return clips;
    }

    internal static List<Clip> ReconcileDecks(Mix original, List<Clip> generated, BlendOptions? options)
    {
        var old = original.Decks.OrderBy(c => c.Start).ToList();
        var index = old.Index().ToDictionary(p => p.Item, p => p.Index);
        var locked = Blend.Protected(original);
        var custom = new HashSet<Clip>();
        if (options?.DjMix == true && original.ReviewedTransitions is { Count: > 0 })
        {
            // Reviewed DJ pairs survive an update while the same occurrences
            // stay adjacent. A new song or source must not inherit approval.
            var approved = Blend.Transitions(original).Where(p => p.To.FadeIn?.Dj != null &&
                p.To.SourceId != null && TransitionReview.Approved(original, p)).ToLookup(p => p.To.SourceId!);
            static bool Same(Clip a, Clip b) => a.SourceId == b.SourceId && a.Song == b.Song &&
                a.File == b.File && a.Md5 == b.Md5;
            for (int i = 1; i < generated.Count; i++)
            {
                if (generated[i].SourceId is not string id) continue;
                foreach (var pair in approved[id])
                    if (Same(pair.From, generated[i - 1]) && Same(pair.To, generated[i]))
                    {
                        custom.Add(pair.From);
                        custom.Add(pair.To);
                    }
            }
        }
        for (int i = 1; i < old.Count; i++)
            if (old[i].Transition is not null)
            {
                custom.Add(old[i - 1]);
                custom.Add(old[i]);
            }
        var linked = old.Where(c => c.SourceId is not null).ToLookup(c => c.SourceId!);
        var legacy = old.Where(c => c.SourceId is null).GroupBy(c => (c.File, c.Song))
            .ToDictionary(g => g.Key, g => new Queue<Clip>(g));
        var slots = new List<Slot>();
        var taken = new HashSet<Clip>();
        foreach (Clip next in generated.Where(c => c.Sample is null))
        {
            Clip[] matches = next.SourceId is { } source ? [.. linked[source]] : [];
            if (matches.Length == 0 && legacy.TryGetValue((next.File, next.Song), out var candidates) && candidates.TryDequeue(out Clip? migrated))
                matches = [migrated];
            if (matches.Length == 0)
            {
                slots.Add(new Slot(next.Copy(), null, next, false, false));
                continue;
            }

            foreach (Clip before in matches)
            {
                taken.Add(before);
                bool moved = before.BuiltStart.HasValue && before.BuiltStart != before.Start;
                bool keep = locked.Contains(before) || custom.Contains(before) || matches.Length > 1 || moved || before.BuiltStamp != Stamp(before);
                if (keep && before.Song != next.Song && !locked.Contains(before))
                    throw new InvalidOperationException($"The song of {before.Title} changed after editing. Keep the previous song or use Rebuild all.");
                Clip chosen = keep ? before.Copy() : next.Copy();
                chosen.Id = before.Id;
                chosen.SourceId = next.SourceId;
                if (before.Song == next.Song && before.Length == next.Length)
                    chosen.MustPlay = next.MustPlay is null ? null : [.. next.MustPlay];
                if (keep && !locked.Contains(before) && before.Sound == next.Sound)
                {
                    chosen.SkipLeveling = next.SkipLeveling;
                    chosen.LevelDb = next.LevelDb;
                    chosen.Analysis = next.Analysis;
                }
                slots.Add(new Slot(chosen, before, next, keep, locked.Contains(before)));
            }
        }

        // Timeline-only material (including manual copies and cuts) survives a setlist edit.
        // Entries deliberately removed from the setlist disappear only if still automatic.
        int after = 0;
        foreach (Clip before in old)
        {
            if (taken.Contains(before))
            {
                after = slots.FindIndex(s => s.Old == before) + 1;
                continue;
            }
            if (!locked.Contains(before) && !custom.Contains(before) && before.SourceId is not null && StillAutomatic(before))
                continue;
            slots.Insert(after++, new Slot(before.Copy(), before, null, true, true));
        }

        for (int i = 0; i < slots.Count; i++)
        {
            Slot current = slots[i];
            Clip clip = current.Clip;
            Slot? prior = i == 0 ? null : slots[i - 1];
            bool adjacent = prior?.Old is { } left && current.Old is { } right && index[right] == index[left] + 1;
            if ((clip.LockTransition || clip.Transition is not null) && !adjacent)
                throw new InvalidOperationException($"Keep the custom or locked transition into {clip.Title} together in the setlist.");

            if (!current.Fixed)
            {
                if (prior is null)
                    clip.Start = current.Edited ? current.Old!.Start : 0;
                else
                {
                    double end = MixPlan.EndOf(prior.Clip);
                    double overlap = 0;
                    if ((prior.Edited || current.Edited) && adjacent)
                        overlap = MixPlan.EndOf(prior.Old!) - current.Old!.Start;
                    else if (prior.Draft is not null && current.Draft is not null && prior.Draft != current.Draft)
                        overlap = MixPlan.EndOf(prior.Draft) - current.Draft.Start;
                    clip.Start = Math.Max(prior.Clip.Start, end - overlap);
                    // Rebuild only a changed automatic boundary. Never undo either half
                    // of a hand-drawn pair, a lock or a split within the same source.
                    if (!prior.Fixed && prior.Draft is not null && current.Draft is not null && prior.Draft != current.Draft
                        && clip.Transition is null && (prior.Edited || current.Edited)
                        && (!adjacent || (prior.Edited != current.Edited && Blend.Misaligned(prior.Clip, clip)
                            && !Blend.Misaligned(prior.Old!, current.Old!))))
                        Blend.RefreshBoundary(prior.Clip, clip, options ?? original.Options?.Blend ?? new());
                }
            }
            if (prior is not null && (clip.Start < prior.Clip.Start - 0.001 ||
                (clip.LockTransition && prior.Old is not null && Math.Abs(prior.Clip.Start - prior.Old.Start) > 0.001)))
                throw new InvalidOperationException($"No room before the protected tune {clip.Title}. Change the order or unlock it first.");
        }
        // A later boundary may have changed an earlier exit. Stamp only the final state.
        foreach (Slot slot in slots)
            if (!slot.Edited) MarkBuilt(slot.Clip);
            else if (!slot.Fixed) slot.Clip.BuiltStart = slot.Clip.Start;
        return [.. slots.Select(s => s.Clip)];
    }
}

public static partial class Blend
{
    internal static bool Misaligned(Clip old, Clip next) =>
        (old.FadeOut is not null || next.FadeIn is not null) && Describe(old, next).Kind == TransitionKind.Manual;

    internal static void RefreshBoundary(Clip old, Clip next, BlendOptions options)
    {
        TakeBack(old, next);
        if (Draw(old, next, options) is null) next.Start = MixPlan.EndOf(old);
    }
}
