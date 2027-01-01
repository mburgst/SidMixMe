using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>A completed master scan. Use the same stems, automation, block
/// boundaries and saved effect/limiter history to audition short passages.</summary>
internal sealed partial record MixInspection(MixPlan Plan, MasterReport Report, ExportReuse Reuse)
{
    internal string Context(double at)
    {
        // Do not store clip titles in the shared level cache. Resolve them
        // against the current arrangement, including any previous echo tail.
        var active = Plan.Clips.Where(c => c.Clip.Start <= at &&
            (at < c.End || c.EchoDelay > 0 && at < c.End + 3 * c.EchoDelay));
        return string.Join(" + ", active.Select(c =>
        {
            string label = string.IsNullOrWhiteSpace(c.Clip.Title) ? "Tune" : c.Clip.Title;
            if (at >= c.End) return label + " (echo)";
            if (c.Clip.Sample is { } sample) return label + (sample.Layer ? " (layer)" : " (sample)");
            return label;
        }).Take(6));
    }

    internal Player.PreviewSlice Capture(MixRange range, CancellationToken token)
    {
        var window = ExportWindow.Of(Plan.Length, range);
        if (window.Start < Reuse.PinnedFrame)
            throw new ArgumentOutOfRangeException(nameof(range), "Choose a passage inside the inspected interval.");
        if (window.End - window.Start > 12L * Player.SampleRate)
            throw new ArgumentOutOfRangeException(nameof(range), "Choose a passage of at most 12 seconds.");
        var pcm = new float[(int)(window.End - window.Start) * 2];
        var renderer = new MixRenderer(Player.SampleRate);
        var block = new float[ExportWindow.Block * 2];
        long begin = Reuse.Resume(window.Start, ref renderer);
        for (long at = begin; at < window.End; at += ExportWindow.Block)
        {
            token.ThrowIfCancellationRequested();
            Reuse.Remember(at, window.Start, renderer);
            var samples = window.Read(Plan, renderer, block, at);
            if (!samples.IsEmpty) samples.CopyTo(pcm.AsSpan((int)Math.Max(0, at - window.Start) * 2));
        }
        return new(new(window.Start, window.End), Plan, null, null, Captured: pcm);
    }
}
