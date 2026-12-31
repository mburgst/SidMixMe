using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Computes the sound of a mix. The player and the export both use it, each its own.</summary>
public sealed class MixRenderer(int sampleRate)
{
    private const int Block = 64;
    private const double SeamSeconds = 0.003;   // crossfade where a loop jumps
    private const double EdgeSeconds = 0.002;   // fade at the ends of a clip
    private const int Hop = 1024;               // of the stretching
    private const int SearchStep = 4, SearchRange = 110, SearchLength = 256;

    // At most three chips with four tracks each, including the shared filter track.
    [InlineArray(3 * Clip.TracksPerChip)]
    private struct TrackGains
    {
        private float _first;
    }

    private sealed class ClipState
    {
        public long NextFrame = -1;
        public TrackGains Gains;
        public int Tracks;
        public long Grain = -2;
        public double Offset, PreviousOffset;
        public ClipEffects? Effects;
        public EffectSettings Settings;
    }

    private readonly Dictionary<(string Id, int Tap), ClipState> _states = [];
    private int[] _active = new int[16];
    internal bool UseIndex { get; init; } = true;
    private readonly float[] _track = new float[Block], _other = new float[Block], _grain = new float[Block], _clip = new float[Block * 2];
    private readonly float[] _window = new float[Block];
    private readonly float[] _reference = new float[SearchLength], _candidates = new float[SearchLength + 2 * SearchRange], _sum = new float[SearchLength + 2 * SearchRange];

    private readonly Limiter _limiter = new();
    internal float TakeMinimumGain() => _limiter.TakeMinimumGain();
    private readonly float[] _ahead = new float[Limiter.Delay * 2];
    private long _next = -1;

    // Queue recovery is bound to the exact snapshot and writes its clip IDs.
    // Shared range checkpoints store plan ordinals, so an identical arrangement
    // with freshly allocated clip IDs can safely restore all active DSP states.
    internal bool TrySaveState(BinaryWriter writer, IReadOnlyDictionary<string, int>? ordinals = null)
    {
        // The export thread owns the renderer. Serialize it at the block boundary
        // without cloning the renderer, limiter or scratch buffers. Echoes reach
        // at most 3 * 0.8 seconds back into the previous clips.
        long oldest = _next - 3L * sampleRate;
        int count = 0;
        foreach (var state in _states.Values)
            if (state.NextFrame >= oldest && ++count > 64) return false;
        writer.Write(_next);
        _limiter.SaveState(writer);
        writer.Write(count);
        foreach (var ((id, tap), state) in _states)
        {
            if (state.NextFrame < oldest) continue;
            if (ordinals == null) writer.Write(id);
            else writer.Write(ordinals[id]);
            writer.Write(tap);
            writer.Write(state.NextFrame);
            writer.Write(state.Tracks);
            for (int i = 0; i < 3 * Clip.TracksPerChip; i++) writer.Write(state.Gains[i]);
            writer.Write(state.Grain);
            writer.Write(state.Offset);
            writer.Write(state.PreviousOffset);
            writer.Write(state.Effects is not null);
            if (state.Effects is not { } effects) continue;
            writer.Write(state.Settings.Bass);
            writer.Write(state.Settings.Mid);
            writer.Write(state.Settings.Treble);
            writer.Write(state.Settings.Filter);
            effects.SaveState(writer);
        }
        return true;
    }

    internal void LoadState(BinaryReader reader, long next, string[]? ids = null)
    {
        _next = reader.ReadInt64();
        if (_next != next) throw new InvalidDataException("Invalid mixer position.");
        _limiter.LoadState(reader);
        int count = reader.ReadInt32();
        if (count is < 0 or > 64) throw new InvalidDataException("Invalid mixer history.");
        for (int n = 0; n < count; n++)
        {
            string id;
            if (ids == null) id = reader.ReadString();
            else
            {
                int slot = reader.ReadInt32();
                if ((uint)slot >= ids.Length) throw new InvalidDataException("Invalid checkpoint clip.");
                id = ids[slot];
            }
            int tap = reader.ReadInt32();
            var state = new ClipState { NextFrame = reader.ReadInt64(), Tracks = reader.ReadInt32() };
            if (tap is < 0 or > 3 || state.Tracks is < 1 or > 3 * Clip.TracksPerChip ||
                state.NextFrame < next - 3L * sampleRate || state.NextFrame > next + Limiter.Delay)
                throw new InvalidDataException("Invalid checkpoint voice history.");
            for (int i = 0; i < 3 * Clip.TracksPerChip; i++) state.Gains[i] = reader.ReadSingle();
            state.Grain = reader.ReadInt64();
            state.Offset = reader.ReadDouble();
            state.PreviousOffset = reader.ReadDouble();
            if (reader.ReadBoolean())
            {
                state.Settings = new(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
                state.Effects = new ClipEffects(sampleRate);
                state.Effects.LoadState(reader);
            }
            _states.Add((id, tap), state);
        }
    }

    internal void Invalidate()
    {
        _next = -1;
        // Retain track buffers for live edits, but cap the number of obsolete IDs.
        if (_states.Count > 256) _states.Clear();
        else foreach (ClipState state in _states.Values) state.NextFrame = -1;
    }

    /// <summary>Fills the interleaved stereo target from a frame of the timeline on.</summary>
    public void Render(MixPlan plan, long frame, Span<float> target)
        => Render(plan, frame, target, 0, target.Length);

    internal void Render(MixPlan plan, long frame, Span<float> target, int first, int end)
    {
        // The limiter is always a little ahead of what is heard.
        if (frame != _next)
        {
            _limiter.Reset();
            Sum(plan, frame, _ahead);
            for (int i = 0; i < _ahead.Length; i += 2)
                _limiter.Next(_ahead[i], _ahead[i + 1]);
        }
        Sum(plan, frame + Limiter.Delay, target);
        for (int i = 0; i < first; i += 2) _limiter.Next(target[i], target[i + 1]);
        if (first > 0) _limiter.TakeMinimumGain();
        for (int i = first; i < end; i += 2)
            (target[i], target[i + 1]) = _limiter.Next(target[i], target[i + 1]);
        _next = end == target.Length ? frame + target.Length / 2 : -1;
    }

    private void Sum(MixPlan plan, long frame, Span<float> target)
    {
        target.Clear();
        int frames = target.Length / 2;
        if (UseIndex && plan.Index is { } index)
        {
            int count = index.Active(frame, frames, sampleRate, ref _active);
            for (int i = 0; i < count; i++)
                AddTap(plan.Clips[_active[i] / 4], _active[i] % 4, frame, target);
        }
        else foreach (ClipPlan clip in plan.Clips)
        {
            int repeats = clip.EchoDelay > 0 ? 3 : 0;
            for (int tap = 0; tap <= repeats; tap++)
                AddTap(clip, tap, frame, target);
        }
        if (plan.Gain != 1)
            for (int i = 0; i < target.Length; i++)
                target[i] = (float)(target[i] * plan.Gain);
    }

    // Read each echo at its own source time. Seeking into a tail or wrapping
    // a preview loop never depends on a stale delay buffer.
    private void AddTap(ClipPlan clip, int tap, long frame, Span<float> target)
    {
        long read = frame - tap * (long)Math.Round(clip.EchoDelay * sampleRate);
        double start = tap == 0 ? clip.Clip.Start : Math.Max(clip.Clip.Start, clip.EchoFrom);
        long from = Math.Max(read, (long)Math.Ceiling(start * sampleRate));
        long to = Math.Min(read + target.Length / 2, (long)Math.Ceiling(clip.End * sampleRate));
        while (from < to)
        {
            int count = (int)Math.Min(to - from, Block);
            from += RenderClip(clip, tap, from, target.Slice((int)(from - read) * 2, count * 2));
        }
    }

    private int RenderClip(ClipPlan clip, int tap, long frame, Span<float> target)
    {
        int count = target.Length / 2;
        if (!_states.TryGetValue((clip.Clip.Id, tap), out ClipState? state))
            _states[(clip.Clip.Id, tap)] = state = new ClipState();
        bool goesOn = state.NextFrame == frame && state.Tracks == clip.Tracks.Length;
        state.Tracks = clip.Tracks.Length;

        double heard = clip.HeardIn + (double)frame / sampleRate - clip.Clip.Start;
        double current = 0, previous = 0;
        if (clip.Stretch)
        {
            if (!goesOn)
                state.Grain = -2;
            (count, current, previous) = PrepareStretch(clip, state, heard, count);
        }
        state.NextFrame = frame + count;
        double heardEnd = heard + (double)count / sampleRate;
        double arranged = clip.Time.ToArranged(heard), arrangedEnd = clip.Time.ToArranged(heardEnd);

        Span<float> mixed = _clip.AsSpan(0, count * 2);
        mixed.Clear();
        foreach (TrackPlan track in clip.Tracks)
        {
            float gain = goesOn ? state.Gains[track.Index] : (float)clip.GainAt(track, arranged);
            float gainEnd = (float)clip.GainAt(track, arrangedEnd);
            state.Gains[track.Index] = gainEnd;
            if (gain == 0 && gainEnd == 0)
                continue;

            Span<float> sound = _track.AsSpan(0, count);
            if (clip.IsExact)
                Read(clip, track, heard, 1.0 / sampleRate, sound);
            else if (clip.Stretch)
                ReadStretched(clip, track, current, previous, sound);
            else
                Read(clip, track, arranged, (arrangedEnd - arranged) / count, sound);

            float slope = (gainEnd - gain) / count;
            for (int i = 0; i < count; i++)
            {
                float value = sound[i] * (gain + slope * i);
                mixed[i * 2] += value * track.Left;
                mixed[i * 2 + 1] += value * track.Right;
            }
        }

        bool equaliser = clip.UsesEqualiser;
        if (equaliser || clip.UsesFilter || state.Effects is not null)
        {
            EffectSettings settings = EffectSettings.Of(clip.Clip, arrangedEnd);
            bool fresh = state.Effects is null;
            state.Effects ??= new ClipEffects(sampleRate);
            if (!goesOn)
                state.Effects.Reset();
            EffectSettings before = !goesOn ? EffectSettings.Of(clip.Clip, arranged) : fresh ? new EffectSettings(1, 1, 1, 0) : state.Settings;
            settings = before.Toward(settings, (double)count / sampleRate);
            state.Effects.Process(mixed, before, settings, equaliser);
            state.Settings = settings;
        }

        // Most blocks lie entirely outside the short ramps. Their gain is
        // constant, so add a vector of stereo samples at once. The endpoint
        // checks deliberately use the same time arithmetic as the ramps.
        double first = (double)frame / sampleRate;
        if (first - clip.Clip.Start >= EdgeSeconds &&
            clip.End - (double)(frame + count - 1) / sampleRate >= EdgeSeconds &&
            (tap == 0 || first - clip.EchoFrom >= 0.04))
        {
            float scale = tap switch { 0 => 1, 1 => 0.42f, 2 => 0.21f, _ => 0.105f };
            int done = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var src = MemoryMarshal.Cast<float, Vector<float>>(mixed);
                var dst = MemoryMarshal.Cast<float, Vector<float>>(target[..mixed.Length]);
                for (int i = 0; i < src.Length; i++) dst[i] += src[i] * scale;
                done = src.Length * Vector<float>.Count;
            }
            for (int i = done; i < mixed.Length; i++) target[i] += mixed[i] * scale;
            return count;
        }
        for (int i = 0; i < count; i++)
        {
            double fromStart = (double)(frame + i) / sampleRate - clip.Clip.Start, toEnd = clip.End - (double)(frame + i) / sampleRate;
            float edge = (float)Math.Clamp(Math.Min(fromStart, toEnd) / EdgeSeconds, 0, 1);
            if (tap != 0)
            {
                float send = (float)Math.Clamp(((double)(frame + i) / sampleRate - clip.EchoFrom) / 0.04, 0, 1);
                edge *= send * (tap == 1 ? 0.42f : tap == 2 ? 0.21f : 0.105f);
            }
            target[i * 2] += mixed[i * 2] * edge;
            target[i * 2 + 1] += mixed[i * 2 + 1] * edge;
        }
        return count;
    }

    /// <summary>Reads a track along its pieces, step seconds from sample to sample.</summary>
    private void Read(ClipPlan clip, TrackPlan track, double position, double step, Span<float> target)
    {
        using StemSet.TrackRead read = clip.Sound.ReadTrack(track.Index);
        ReadOnlySpan<short> samples = read.Samples;
        double rate = clip.Sound.SamplesPerSecond;
        int done = 0;
        while (done < target.Length)
        {
            double at = position + done * step;
            int index = 0;
            while (index < track.Pieces.Length && at >= track.Pieces[index].To)
                index++;
            if (index == track.Pieces.Length || at < 0)
            {
                // Past the end, or a grain reaching before the start.
                target[done++] = 0;
                continue;
            }

            Piece piece = track.Pieces[index];
            int count = Math.Min(target.Length - done, (int)Math.Max(1, Math.Ceiling((piece.To - at) / step)));
            Span<float> part = target.Slice(done, count);
            Fill(samples, piece, at, step, rate, part);
            double duration = piece.CrossfadeMs is int ms
                ? Math.Min(ms / 1000d, (piece.To - piece.From) / 2) : SeamSeconds;
            double seam = piece.From + duration;
            if (index > 0 && at < seam)
            {
                Span<float> old = _other.AsSpan(0, Math.Min(count, _other.Length));
                for (int start = 0; start < count; start += old.Length)
                {
                    int length = Math.Min(old.Length, count - start);
                    if (clip.IsExact)
                    {
                        // The data after the cut already belongs to the new pass.
                        // Reflect the outgoing tail into the crossfade without delaying a beat.
                        for (int i = 0; i < length; i++)
                        {
                            double before = 2 * piece.From - at - (start + i + 1) * step;
                            int frame = Math.Clamp((int)(before * rate), 0, samples.Length - 1);
                            old[i] = samples[frame] / 32768f;
                        }
                    }
                    else Fill(samples, track.Pieces[index - 1], at + start * step, step, rate, old[..length]);
                    for (int i = 0; i < length; i++)
                    {
                        float share = (float)Math.Clamp((at + (start + i) * step - piece.From) / duration, 0, 1);
                        part[start + i] = part[start + i] * share + old[i] * (1 - share);
                    }
                }
            }
            done += count;
        }
    }

    private static void Fill(ReadOnlySpan<short> samples, Piece piece, double at, double step, double rate, Span<float> target)
    {
        if (piece.Source < 0)
            target.Clear();
        else
            Interpolator.Read(samples, (piece.Source + at - piece.From) * rate, step * rate, target);
    }

    // ---- stretching ------------------------------------------------------------
    // Overlapping grains of the original, each moved a little so that its waves fall
    // in with those of the one before.

    private double GrainStart(ClipPlan clip, long grain) => clip.Time.ToArranged((double)grain * Hop / sampleRate);

    private (int Count, double Current, double Previous) PrepareStretch(ClipPlan clip, ClipState state, double heard, int count)
    {
        double position = heard * sampleRate;
        long grain = (long)Math.Floor(position / Hop + 1e-6);
        PrepareGrains(clip, state, grain);
        // A trim or an offset can put a grain boundary inside this block. Start a
        // fresh pair there, or the next grain's first samples will be missing.
        double inside = Math.Max(0, position - (double)grain * Hop);
        count = Math.Clamp((int)Math.Ceiling(Hop - inside), 1, count);
        // The two windows add up to one. All voices share the same pair.
        for (int i = 0; i < count; i++)
        {
            double window = Math.Sin(Math.PI * (inside + i) / (2 * Hop));
            _window[i] = (float)(window * window);
        }
        return (count, GrainStart(clip, grain) + state.Offset + inside / sampleRate,
            GrainStart(clip, grain - 1) + state.PreviousOffset + (inside + Hop) / sampleRate);
    }

    private void PrepareGrains(ClipPlan clip, ClipState state, long grain)
    {
        if (state.Grain == grain)
            return;
        if (state.Grain != grain - 1)
        {
            (state.Grain, state.Offset, state.PreviousOffset) = (grain, 0, 0);
            return;
        }

        // The same shift for all voices: they must stay together.
        double wanted = GrainStart(clip, grain - 1) + state.Offset + (double)Hop / sampleRate;
        double nominal = GrainStart(clip, grain);
        SumTracks(clip, wanted, _reference);
        SumTracks(clip, nominal - (double)SearchRange * SearchStep / sampleRate, _candidates);
        double best = double.MinValue;
        int bestShift = 0;
        for (int shift = 0; shift <= 2 * SearchRange; shift++)
        {
            Vector<float> products = Vector<float>.Zero, squares = Vector<float>.Zero;
            for (int i = 0; i < SearchLength; i += Vector<float>.Count)
            {
                var candidate = new Vector<float>(_candidates, shift + i);
                products += new Vector<float>(_reference, i) * candidate;
                squares += candidate * candidate;
            }
            double match = Vector.Sum(products) / Math.Sqrt(Vector.Sum(squares) + 1e-6);
            if (match > best) (best, bestShift) = (match, shift);
        }
        (state.Grain, state.PreviousOffset, state.Offset) = (grain, state.Offset, (double)(bestShift - SearchRange) * SearchStep / sampleRate);
    }

    private void SumTracks(ClipPlan clip, double position, float[] target)
    {
        Array.Clear(target);
        foreach (TrackPlan track in clip.Tracks)
        {
            if (!track.Audible || track.FollowsVoices is not null)
                continue;
            Span<float> sound = _sum.AsSpan(0, target.Length);
            Read(clip, track, position, (double)SearchStep / sampleRate, sound);
            for (int i = 0; i < sound.Length; i++)
                target[i] += sound[i];
        }
    }

    private void ReadStretched(ClipPlan clip, TrackPlan track, double current, double previous, Span<float> target)
    {
        Span<float> old = _grain.AsSpan(0, target.Length);
        Read(clip, track, current, 1.0 / sampleRate, target);
        Read(clip, track, previous, 1.0 / sampleRate, old);
        for (int i = 0; i < target.Length; i++)
            target[i] = target[i] * _window[i] + old[i] * (1 - _window[i]);
    }
}
