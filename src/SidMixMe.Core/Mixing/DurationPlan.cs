using SidMixMe.Audio;

namespace SidMixMe.Mixing;

public static partial class AutoMix
{
    /// <summary>Fit the heard timeline, including actual fades, tempo and any edits retained by Update.
    /// Search across source lengths, never across playback speeds. Return the nearest feasible arrangement.</summary>
    public static (List<Clip> Clips, int Blended) Plan(IReadOnlyList<Clip> setlist, AutoMixOptions options,
        Mix? original, int colours, CancellationToken cancel)
        => Plan(setlist, options, original, colours, cancel, options.TargetSeconds > 0 ? new Blend.PlanCache() : null);

    internal static (List<Clip> Clips, int Blended) Plan(IReadOnlyList<Clip> setlist, AutoMixOptions options,
        Mix? original, int colours, CancellationToken cancel, Blend.PlanCache? cache)
    {
        cancel.ThrowIfCancellationRequested();
        cache?.Prepare(setlist);
        (List<Clip> Clips, int Blended) Make(IReadOnlyList<Clip> inputs)
        {
            cancel.ThrowIfCancellationRequested();
            var proposal = BuildOnce(inputs, options, cache, cancel);
            if (colours > 0)
                for (int i = 0; i < proposal.Clips.Count; i++)
                    proposal.Clips[i].Colour = i % colours;
            if (original is not null)
                proposal.Clips = MixUpdate.ReconcileDecks(original, proposal.Clips, options.Blend);
            return proposal;
        }

        var best = Make(setlist);
        if (options.TargetSeconds > 0 && setlist.Count > 0)
        {
            double wanted = options.TargetSeconds;
            double bestError = Duration(best.Clips) - wanted;
            // Do not open a gap ahead of an anchored pair by shortening its predecessors.
            int fixedThrough = -1;
            if (original is not null)
            {
                var anchors = Blend.Protected(original).Select(c => c.SourceId).ToHashSet();
                for (int i = 0; i < setlist.Count; i++)
                    if (anchors.Contains(setlist[i].Id)) fixedThrough = i;
            }
            var input = setlist.Select(c => c.Copy()).ToArray();
            int[] flexible = [.. Enumerable.Range(fixedThrough + 1, setlist.Count - fixedThrough - 1)
                .Where(i => input[i].MaxSeconds is null && !input[i].Locked)];
            int Cap(Clip clip)
            {
                double source = Math.Max(1, Math.Min(clip.Length, End(clip)) - clip.In);
                if (options.MostSeconds > 0) source = Math.Min(source, options.MostSeconds);
                return (int)Math.Min(int.MaxValue, Math.Ceiling(source));
            }
            int[] caps = [.. input.Select(Cap)];
            if (bestError > 0.25 && flexible.Length > 0)
            {
                double TryLengths()
                {
                    var proposal = Make(input);
                    double error = Duration(proposal.Clips) - wanted;
                    if (Math.Abs(error) < Math.Abs(bestError))
                    {
                        best = proposal;
                        bestError = error;
                    }
                    return error;
                }
                // Vary the common cap, then distribute a one-second step between
                // tunes so equal tempos do not all jump a phrase at the same time.
                int low = 8, high = Math.Max(low, flexible.Max(i => caps[i]));
                while (low < high && Math.Abs(bestError) > 0.25)
                {
                    int mid = low + (high - low) / 2;
                    foreach (int i in flexible) input[i].MaxSeconds = Math.Min(caps[i], mid);
                    if (TryLengths() < 0) low = mid + 1;
                    else high = mid;
                }
                int left = 0, right = flexible.Length;
                while (left <= right && Math.Abs(bestError) > 0.25)
                {
                    int count = left + (right - left) / 2;
                    for (int n = 0; n < flexible.Length; n++)
                    {
                        int i = flexible[n];
                        input[i].MaxSeconds = Math.Min(caps[i], n < count ? low : Math.Max(8, low - 1));
                    }
                    if (TryLengths() < 0) left = count + 1;
                    else right = count - 1;
                }
                // An automatic final tune may finish on the nearest beat rather than
                // cutting a whole phrase too early. Never rewrite a retained manual fade.
                if (flexible[^1] == input.Length - 1 && best.Clips[^1] is { } last &&
                    last.SourceId == input[^1].Id && !last.Locked && !last.LockTransition &&
                    (original is null || !original.Clips.Any(c => c.Id == last.Id)))
                {
                    Clip tail = input[^1];
                    double maxOut = Math.Min(End(tail), tail.In + caps[^1]);
                    double minOut = Math.Max(Math.Max(last.In + 8, last.LastHighlight), (last.FadeIn?.To ?? last.In) + 1);
                    var time = new TimeMap(last.Speed, last.Tempo);
                    double end = time.ToArranged(time.ToHeard(last.In) + Math.Max(0, wanted - last.Start));
                    if (maxOut >= minOut)
                    {
                        end = Math.Clamp(Beats.Snap(last, end), minOut, maxOut);
                        double heard = last.Start + time.ToHeard(end) - time.ToHeard(last.In);
                        if (Math.Abs(heard - wanted) < Math.Abs(bestError) && best.Clips.SkipLast(1).All(c => MixPlan.EndOf(c) <= heard))
                        {
                            double fade = Math.Min(Math.Min(last.Out - last.LastHighlight, 8), (last.Out - last.In) / 4);
                            if (last.Out < End(tail) - 1 && last.Volume.Points.Count >= 2 &&
                                last.Volume.Points[^1].At == last.Out && last.Volume.Points[^2].At == last.Out - fade)
                                last.Volume.Points.RemoveRange(last.Volume.Points.Count - 2, 2);
                            last.Out = end;
                            if (end > last.LastHighlight && end < End(tail) - 1)
                            {
                                double from = Math.Max(Math.Max(last.FadeIn?.To ?? last.In, last.LastHighlight), end - Math.Min(8, (end - last.In) / 4));
                                last.Volume.Add(from, last.Volume.At(from));
                                last.Volume.Add(end, 0);
                            }
                            if (original is not null) MixUpdate.MarkBuilt(last);
                        }
                    }
                }
            }
        }
        cancel.ThrowIfCancellationRequested();
        if (colours > 0 && original is null)
            foreach (var clip in best.Clips) MixUpdate.MarkBuilt(clip);
        DjMix.ArrangeSamples(best.Clips, options.Blend, original?.Clips, cancel);
        return best;
    }

    public static double Duration(IReadOnlyList<Clip> clips) => clips.Count == 0 ? 0 : clips.Max(MixPlan.EndOf);
}
