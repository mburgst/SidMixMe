using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

internal sealed record TrackPlan(int Index, bool Audible, Track Settings, Piece[] Pieces, float Left, float Right, int[]? FollowsVoices);

internal sealed class ClipPlan
{
    public required Clip Clip { get; init; }
    public required TimeMap Time { get; init; }
    public required StemSet Sound { get; init; }
    public required bool IsExact { get; init; }
    internal string? ArrangedKey { get; init; }
    public required TrackPlan[] Tracks { get; init; }
    public double HeardIn { get; init; }
    public double End { get; init; }
    public double Level { get; init; }
    public double EchoFrom { get; init; }
    public double EchoDelay { get; init; }
    public bool UsesEqualiser { get; init; }
    public bool UsesFilter { get; init; }

    /// <summary>Played by stretching the original, until the exact rendering is there.</summary>
    public bool Stretch { get; init; }

    public double GainAt(TrackPlan track, double arranged)
    {
        if (!track.Audible)
            return 0;
        // The rest without samples belongs to the voices together: it is as loud as
        // the quietest of them, and so gone as soon as one is missing.
        double gain = double.MaxValue;
        if (track.FollowsVoices is { } voices)
        {
            foreach (int v in voices)
            {
                double soFar = Tracks[v].Audible ? Tracks[v].Settings.Gain * Tracks[v].Settings.Volume.At(arranged)
                    * VoiceFade.Gain(Clip, v, arranged) : 0;
                if (Clip.LevelCuts != null) soFar *= Clip.CutFactor(v, arranged);
                gain = Math.Min(gain, soFar);
            }
        }
        else
        {
            gain = track.Settings.Gain * track.Settings.Volume.At(arranged) * VoiceFade.Gain(Clip, track.Index, arranged);
            if (Clip.LevelCuts != null) gain *= Clip.CutFactor(track.Index, arranged);
        }
        return gain * Clip.Gain * Level * Clip.Volume.At(arranged);
    }
}

/// <summary>A mix made ready for playing. It never changes; an edit makes a new one.</summary>
public sealed class MixPlan
{
    public static readonly MixPlan Empty = new([], 1, 0);

    internal ClipPlan[] Clips { get; }
    internal PlaybackIndex? Index { get; }
    internal double Gain { get; }
    internal MixPlan PreviewGain(double factor) => new(Clips, Gain * factor, Length);

    /// <summary>Seconds until the last clip ends.</summary>
    public double Length { get; }

    private MixPlan(ClipPlan[] clips, double gain, double length, PlaybackIndex? index = null)
    {
        (Clips, Gain, Length) = (clips, gain, length);
        // A straight pass is cheaper for a single transition.
        if (clips.Length >= 8) Index = index ?? new PlaybackIndex(clips);
    }

    // While a fader is moving the source files and timeline positions are
    // unchanged. Keep the immutable plan held by the audio callback intact.
    // The regular settle pass rechecks files and takes over any new renders.
    internal MixPlan AdjustControl(Mix mix, StemService stems, string? id)
    {
        if (id == null) return new MixPlan(Clips, mix.Gain, Length, Index);
        if (Clips.Length != mix.Clips.Count) return Create(mix, stems, preview: true);

        int changed = -1;
        for (int i = 0; i < Clips.Length; i++)
        {
            Clip c = mix.Clips[i];
            // Ducking only changes its host. Solo and mute can change
            // membership of the playback index and the worker priorities.
            var old = Clips[i].Clip;
            if (old.Id != c.Id || c.Mute || c.Solo || old.Solo ||
                old.Semitones != c.Semitones || old.KeepPitch != c.KeepPitch)
                return Create(mix, stems, preview: true);
            if (c.Id == id) changed = i;
        }
        if (changed < 0) return Create(mix, stems, preview: true);

        // Recreate the host from its untouched project curves and reapply
        // all its inserts in the same order as a full render. Other voices
        // still belong to the immutable plan held by the audio callback.
        var clip = mix.Clips[changed];
        var host = clip.Sample?.HostId ?? clip.Id;
        List<int> members = [];
        for (int i = 0; i < Clips.Length; i++)
            if ((mix.Clips[i].Sample?.HostId ?? mix.Clips[i].Id) == host) members.Add(i);
        var group = new Mix { Clips = [.. members.Select(i => mix.Clips[i])] };
        var sounds = new ClipSound[members.Count];
        for (int i = 0; i < members.Count; i++)
        {
            sounds[i] = stems.InspectTimeline(group.Clips[i], out _);
            if (sounds[i].Sound == null) return Create(mix, stems, preview: true);
        }
        var replacement = FromSounds(group, sounds);
        var copy = (ClipPlan[])Clips.Clone();
        bool sameTaps = true;
        for (int i = 0; i < members.Count; i++)
        {
            var previous = copy[members[i]];
            var next = replacement.Clips[i];
            copy[members[i]] = next;
            sameTaps &= previous.EchoFrom == next.EchoFrom && previous.EchoDelay == next.EchoDelay;
        }
        return new MixPlan(copy, mix.Gain, Length, sameTaps ? Index : null);
    }

    /// <summary>
    /// The tempo at the playhead. During a crossfade follow the highest audible
    /// voice gain, so the display follows the faders without jumping on each note.
    /// </summary>
    public double? BpmAt(double seconds)
    {
        if (Gain == 0 || !double.IsFinite(seconds))
            return null;
        double loudest = 0;
        double? bpm = null;
        foreach (ClipPlan plan in Clips)
        {
            if (seconds < plan.Clip.Start || seconds >= plan.End)
                continue;
            double arranged = plan.Time.ToArranged(plan.HeardIn + seconds - plan.Clip.Start);
            double? own = Beats.Tempo(plan.Clip, arranged);
            if (own is null) continue;
            double gain = 0;
            foreach (TrackPlan track in plan.Tracks)
                gain = Math.Max(gain, plan.GainAt(track, arranged));
            if (gain > loudest)
            {
                loudest = gain;
                bpm = own * plan.Time.TempoAt(arranged);
            }
        }
        return bpm;
    }

    public static MixPlan Create(Mix mix, StemService stems, bool preview = false) =>
        FromSounds(mix, stems.Prepare(mix.Clips, preview));

    internal static MixPlan FromSounds(Mix mix, ClipSound[] sounds)
    {
        int index = 0;
        return Create(mix, _ => sounds[index++]);
    }

    public static MixPlan Create(Mix mix, Func<Clip, ClipSound> soundOf)
    {
        var plans = new List<ClipPlan>();
        double length = 0;
        bool anySolo = mix.Clips.Any(c => c.Solo);
        foreach (Clip original in mix.Clips)
        {
            double end = EndOf(original, out TimeMap time, out double heardIn);
            length = Math.Max(length, end);
            ClipSound sound = soundOf(original);
            if (sound.Sound is null || original.Mute || anySolo && !original.Solo)
                continue;

            Clip clip = original.Copy();
            while (clip.Tracks.Count < sound.Sound.TrackCount)
                clip.Tracks.Add(new Track());
            bool voiceSolo = clip.Tracks.Any(t => t.Solo);
            int chips = sound.Sound.TrackCount / Clip.TracksPerChip;
            var tracks = new TrackPlan[sound.Sound.TrackCount];
            // Only a voice with a loop of its own needs its own list of pieces.
            Piece[] common = sound.IsExact
                ? [new Piece(0, sound.Sound.Seconds, 0)]
                : Arrangement.Of(clip, null);
            for (int i = 0; i < tracks.Length; i++)
            {
                int chip = i / Clip.TracksPerChip, first = chip * Clip.TracksPerChip;
                bool follows = i % Clip.TracksPerChip == 3 && !sound.Sound.HasSamples[chip];
                Track settings = clip.Tracks[i];
                bool audible = follows || !settings.Mute && (!voiceSolo || settings.Solo);
                // One chip plays in the middle. Of several, the first leans left, the second right.
                (float left, float right) = chips == 1 ? (1f, 1f) : chip == 0 ? (0.75f, 0.35f) : chip == 1 ? (0.35f, 0.75f) : (0.5f, 0.5f);
                Piece[] pieces = sound.IsExact || settings.Loop is null
                    ? common
                    : Arrangement.Of(clip, settings.Loop);
                // A time-adjusted SID render already incorporates the loop in
                // its register log. Retain the seam locations for optional smoothing.
                if (sound.IsExact && (settings.Loop?.CrossfadeMs is > 0 || clip.Loop?.CrossfadeMs is > 0))
                {
                    double segmentStart = 0;
                    int fadeMs = 0;
                    var cuts = new List<Piece>();
                    foreach (var piece in Arrangement.Of(clip, settings.Loop).Skip(1))
                    {
                        double boundary = time.ToHeard(piece.From);
                        if (boundary >= sound.Sound.Seconds) break;
                        if (boundary <= segmentStart) continue;
                        cuts.Add(new(segmentStart, boundary, segmentStart) { CrossfadeMs = fadeMs });
                        segmentStart = boundary;
                        fadeMs = piece.CrossfadeMs ?? 0;
                    }
                    cuts.Add(new(segmentStart, sound.Sound.Seconds, segmentStart) { CrossfadeMs = fadeMs });
                    pieces = [.. cuts];
                }
                tracks[i] = new TrackPlan(i, audible, settings, pieces, left, right, follows ? [first, first + 1, first + 2] : null);
            }
            // Tap the outgoing tune after its fader and effects. Work in heard time,
            // including when the overlap glides between two tempos.
            double echoFrom = 0, delay = 0;
            if (clip.FadeOut is { Echo: true } fade)
            {
                echoFrom = clip.Start + time.ToHeard(fade.From) - heardIn;
                delay = EchoDelay(clip, time, fade);
            }
            plans.Add(new ClipPlan
            {
                Clip = clip, Time = time, Sound = sound.Sound, IsExact = sound.IsExact, Tracks = tracks,
                ArrangedKey = sound.ArrangedKey,
                Level = clip.LevelFactor, EchoFrom = echoFrom, EchoDelay = delay,
                Stretch = !sound.IsExact && clip.KeepPitch && clip.ChangesTempo,
                HeardIn = heardIn, End = end, UsesEqualiser = clip.UsesEqualiser, UsesFilter = clip.UsesFilter
            });
        }
        DjMix.DuckSamples(plans);
        return new MixPlan([.. plans], mix.Gain, length);
    }

    private static double EchoDelay(Clip clip, TimeMap time, BlendMark fade) =>
        Math.Clamp(60 / ((clip.Bpm ?? 120) * time.TempoAt((fade.From + fade.To) / 2)), 0.1, 0.8);

    // Mirror AddTap's per-repeat sample rounding, including all three echoes.
    internal static long LastFrameExclusive(Clip clip)
    {
        long end = (long)Math.Ceiling(EndOf(clip, out TimeMap time, out _) * Player.SampleRate);
        return clip.FadeOut is { Echo: true } fade
            ? end + 3 * (long)Math.Round(EchoDelay(clip, time, fade) * Player.SampleRate) : end;
    }

    public static double EndOf(Clip clip) => EndOf(clip, out _, out _);

    private static double EndOf(Clip clip, out TimeMap time, out double heardIn)
    {
        time = new TimeMap(clip.Speed, clip.Tempo);
        heardIn = time.ToHeard(clip.In);
        return clip.Start + time.ToHeard(clip.Out) - heardIn;
    }
}
