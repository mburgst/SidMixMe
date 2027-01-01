using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Audio;

namespace SidMixMe.Mixing;

public sealed partial class Mix
{
    // Optional on older projects. These describe the last build, never a playback instruction.
    public SetlistState? AppliedSetlist { get; set; }
    public Dictionary<string, string>? ReviewedTransitions { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal Dictionary<string, ReviewedWarning>? ReviewedAudio { get; set; }
}

/// <summary>Remember the inputs, since the timeline may have been trimmed, split or edited independently.</summary>
public sealed record SetlistState(AutoMixOptions? Options, Dictionary<string, SetlistChoice> Choices)
{
    internal static SetlistState Capture(Mix mix)
    {
        Dictionary<string, SetlistChoice> choices = [];
        foreach (Clip c in mix.Setlist) choices[c.Id] = SetlistChoice.Of(c);
        return new(mix.Options, choices);
    }
}

public sealed record SetlistChoice(int Song, double Length, int? Limit, bool SkipLeveling, double? ManualTempo, double Origin)
{
    public string? Guides { get; init; }
    public int? TempoLimit { get; init; }
    public TempoBounds? Directional { get; init; }
    public bool? ProtectTempo { get; init; }
    public TransitionSettings? Transition { get; init; }
    internal static string? GuideStamp(Clip c) => c.MustPlay != null ?
        JsonSerializer.Serialize(new { c.HotCues, c.GridAnchors, c.MustPlay }) : c.HotCues is null && c.GridAnchors is null ? null :
        JsonSerializer.Serialize(new { c.HotCues, c.GridAnchors });
    internal static SetlistChoice Of(Clip c) => new(c.Song, c.Length, c.MaxSeconds, c.SkipLeveling,
        c.GridByHand ? c.Bpm : null, c.GridByHand ? c.FirstBeat : 0)
        { Guides = GuideStamp(c), TempoLimit = c.TempoLimit, Directional = c.Directional,
            ProtectTempo = c.ProtectTempo ? true : null, Transition = c.Transition };
}

internal sealed record EntryLink(Clip? First, bool Moved, bool Changed, bool Locked, string? Warning)
{
    internal bool Pending => First is null || Moved || Changed;
    internal string Status => First is null ? "+" : Changed ? "Δ" : Moved ? "↕" : Warning is not null ? "!" : "✓";
    internal string Explain => First is null ? "Not on the timeline yet." :
        $"Timeline {TimeSpan.FromSeconds(Math.Clamp(First.Start, 0, 1e9)):hh\\:mm\\:ss}. Double-click to reveal." +
        (Moved ? " Order differs." : "") + (Changed ? " Settings differ." : "") +
        (Locked ? " Protected on the timeline." : "") + (Warning is not null ? $" {Warning}" : "");
}

internal sealed record SetlistLinks(Dictionary<string, EntryLink> Entries, int Removed, bool OptionsChanged)
{
    public int Pending => Entries.Values.Count(e => e.Pending) + Removed;
    public bool NeedsUpdate => OptionsChanged || Pending > 0;
    public string Summary => string.Join(" · ", new[]
    {
        Count(Entries.Values.Count(e => e.First is null), "new"),
        Count(Entries.Values.Count(e => e.Changed), "changed"),
        Count(Entries.Values.Count(e => e.Moved), "reordered"),
        Count(Removed, "removed"),
        OptionsChanged ? "project settings changed" : ""
    }.Where(s => s.Length > 0));

    private static string Count(int n, string text) => n > 0 ? $"{n} {text}" : "";

    internal static SetlistLinks Of(Mix mix, IReadOnlyList<TransitionInfo> pairs)
    {
        var issues = pairs.Where(p => p.HasIssue).ToDictionary(p => p.To, p => p.Reason);
        var locked = Blend.Protected(mix);
        var ordered = mix.Decks.OrderBy(c => c.Start).ToList();
        var byId = ordered.Where(c => c.SourceId is not null).ToLookup(c => c.SourceId!);
        // As in MixUpdate, use one legacy occurrence per row. A repeated filename alone
        // is not enough to merge explicitly linked occurrences.
        var legacy = ordered.Where(c => c.SourceId is null).GroupBy(c => (c.File, c.Song))
            .ToDictionary(g => g.Key, g => new Queue<Clip>(g));
        var input = mix.AppliedSetlist;
        var ids = mix.Setlist.Select(c => c.Id).ToHashSet();
        int removed = ordered.Select(c => c.SourceId).OfType<string>()
            .Where(id => !ids.Contains(id) && (input is null || input.Choices.ContainsKey(id))).Distinct().Count();
        Dictionary<string, EntryLink> links = [];
        Dictionary<Clip, string> owners = [];
        foreach (var c in mix.Setlist)
        {
            var linked = byId[c.Id];
            var first = linked.FirstOrDefault();
            if (first is null && legacy.TryGetValue((c.File, c.Song), out var candidates))
                candidates.TryDequeue(out first);
            if (first is not null) owners[first] = c.Id;
            bool changed = first is not null && (first.Song != c.Song || first.File != c.File ||
                (input?.Choices.GetValueOrDefault(c.Id) is { } choice && SetlistChoice.Of(c) != choice));
            links[c.Id] = new(first, false, changed, first is not null && (locked.Contains(first) || linked.Any(locked.Contains)),
                first is null ? null : issues.GetValueOrDefault(first));
        }
        // Compare only common occurrences. Inserting a row does not move all later titles.
        var common = ordered.Where(owners.ContainsKey).Select(c => owners[c]).ToArray();
        int n = 0;
        foreach (var c in mix.Setlist)
            if (links[c.Id].First is not null && (n >= common.Length || c.Id != common[n++]))
                links[c.Id] = links[c.Id] with { Moved = true };
        // An energy goal guides the sort only. Until the user accepts a new
        // order it does not change any setting applied by Build or Update.
        static AutoMixOptions? Playback(AutoMixOptions? options) => options is null ? null : options with { Energy = null };
        return new(links, removed, input is not null && Playback(input.Options) != Playback(mix.Options) && mix.Setlist.Count != 0);
    }
}

/// <summary>Approve the actual pair. Edits invalidate only the affected approvals. Undo restores them.</summary>
internal static class TransitionReview
{
    // Bind approval to the two decks plus the layers and echo tails in
    // their handover. Cosmetic labels, paths and colours do not change it.
    private static Clip Source(Clip clip)
    {
        var copy = clip.Copy();
        copy.File = "";
        copy.Colour = null;
        copy.Locked = copy.LockTransition = false;
        copy.BuiltStart = null;
        copy.BuiltStamp = null;
        return copy;
    }

    private static string Digest(object data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data, Mix.Json)));

    private static Clip Audible(Clip clip)
    {
        var copy = Source(clip);
        copy.Author = copy.Title = "";
        copy.Pinned = false;
        copy.Lane = 0;
        return copy;
    }

    internal static string Surroundings(Mix mix, TransitionInfo pair)
    {
        double oldEnd = MixPlan.EndOf(pair.From);
        double start = Math.Min(oldEnd, pair.To.Start) - 0.25;
        double end = Math.Max(oldEnd, pair.To.Start) + 0.25;
        bool solo = mix.Clips.Any(c => c.Solo);
        List<Clip> extra = [];
        foreach (var clip in mix.Clips)
        {
            if (clip == pair.From || clip == pair.To || clip.Mute || solo && !clip.Solo || clip.Start > end) continue;
            // Even the slowest allowed tempo and three full echo taps cannot
            // bring a distant clip into this overlap. Avoid constructing its map.
            if (clip.Start + (clip.Out - clip.In) / TimeMap.MinTempo + 2.5 < start) continue;
            if (MixPlan.LastFrameExclusive(clip) <= start * Player.SampleRate) continue;
            var copy = Audible(clip);
            copy.Start = Math.Round(copy.Start - pair.To.Start, 9);
            extra.Add(copy);
        }
        return extra.Count == 0 && !solo && mix.Gain == 1 ? "" : Digest(new { extra, solo, mix.Gain });
    }

    private static string Signature(TransitionInfo pair, string surroundings) =>
        "2:" + Digest(new[] { Audible(pair.From), Audible(pair.To) }) + surroundings;

    public static bool Approved(Mix mix, TransitionInfo pair)
    {
        if (mix.ReviewedTransitions?.TryGetValue(pair.To.Id, out var stamp) != true) return false;
        string context = Surroundings(mix, pair);
        // Keep legacy approvals for plain two-deck handovers only.
        return stamp == Signature(pair, context) || context == "" && stamp is { Length: 64 } &&
            stamp == Digest(new[] { Source(pair.From), Source(pair.To) });
    }

    public static void Set(Mix mix, TransitionInfo pair, bool approve)
    {
        if (approve) (mix.ReviewedTransitions ??= [])[pair.To.Id] = Signature(pair, Surroundings(mix, pair));
        else mix.ReviewedTransitions?.Remove(pair.To.Id);
        if (mix.ReviewedTransitions?.Count == 0) mix.ReviewedTransitions = null;
    }
}
