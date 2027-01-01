namespace SidMixMe.Audio;

// Private to one local gain search. Each candidate adds one extra envelope,
// starting at least 120 ms before the event. Reuse only full DSP blocks
// entirely before its ramp, including interpolation and limiter lookahead.
internal sealed class LevelTrialPrefix
{
    private readonly long _split, _start;
    private byte[]? _state;
    internal bool Ready => _state != null;
    internal long SharedFrames => Ready ? _split - _start : 0;

    internal LevelTrialPrefix(long start, double rampStart)
    {
        _start = start;
        long safe = (long)Math.Floor(rampStart * Player.SampleRate) - Limiter.Delay - 1;
        _split = safe / ExportWindow.Block * ExportWindow.Block;
    }

    internal void Remember(long at, MixRenderer renderer, MasterCheck meter)
    {
        if (at != _split || at <= _start || Ready) return;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        if (!renderer.TrySaveState(writer)) return;
        meter.SaveState(writer);
        _state = buffer.ToArray();
    }

    internal long Restore(MixRenderer renderer, out MasterCheck meter)
    {
        using var reader = new BinaryReader(new MemoryStream(_state!, writable: false));
        renderer.LoadState(reader, _split);
        meter = MasterCheck.LoadState(reader, _split - _start);
        return _split;
    }
}
