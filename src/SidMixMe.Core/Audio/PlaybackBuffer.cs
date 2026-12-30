namespace SidMixMe.Audio;

/// <summary>Device-side handover between plans. Keep the limiter history of
/// the outgoing plan and start its replacement at exactly the same sample.
/// Export never passes through this fade.</summary>
internal sealed class PlaybackBuffer(int frames)
{
    private MixRenderer _active = new(Player.SampleRate);
    private MixRenderer _spare = new(Player.SampleRate);
    private readonly float[] _old = new float[frames * 2];
    private MixPlan? _last;
    private bool _seek;

    internal void Reset(bool seek)
    {
        _last = null;
        _seek = seek;
        _active.Invalidate();
    }

    internal void Fill(MixPlan plan, PlaybackLoop? loop, long frame, Span<float> stereo,
        PlaybackLoop? previousRange = null, long previousFrame = 0)
    {
        bool change = _last is not null && (_last != plan || previousRange is not null);
        if (change)
        {
            Render(_active, _last!, previousRange ?? loop, previousRange.HasValue ? previousFrame : frame,
                _old.AsSpan(0, stereo.Length));
            (_active, _spare) = (_spare, _active);
            _active.Invalidate();
        }
        Render(_active, plan, loop, frame, stereo);
        if (change || _seek)
        {
            // Eight milliseconds at most. A complementary curve avoids a
            // level bump when both versions already agree.
            int count = Math.Min(stereo.Length / 2, Player.SampleRate / 125);
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / Math.Max(1, count - 1);
                t *= t * (3 - 2 * t);
                for (int c = i * 2; c <= i * 2 + 1; c++)
                    stereo[c] = t * stereo[c] + (change ? (1 - t) * _old[c] : 0);
            }
            _seek = false;
        }
        _last = plan;
    }

    private static void Render(MixRenderer renderer, MixPlan plan, PlaybackLoop? loop, long frame, Span<float> stereo)
    {
        if (loop is { } range) range.Render(renderer, plan, frame, stereo);
        else renderer.Render(plan, frame, stereo);
    }
}
