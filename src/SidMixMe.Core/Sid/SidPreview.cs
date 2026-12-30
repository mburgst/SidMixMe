using SidMixMe.Mixing;
using SidPlayFp;

namespace SidMixMe.Sid;

/// <summary>Streaming mono preview. The normal player includes FM. A selected
/// sound uses up to three independently clocked SID chips and its own mix.</summary>
internal sealed class SidPreview : IDisposable
{
    private readonly SidBuilder _builder;
    private readonly SidPlayer _player;
    private readonly ChipSound? _sound;
    private readonly bool _firstChipOnly;
    private readonly Channel[] _channels = [];
    private short[] _mixed = [];
    private int _position, _available;
    private int _refillSamples;

    public SidPreview(byte[] data, int song, int sampleRate, C64Roms roms,
        ChipSound? sound, bool firstChipOnly = false)
    {
        _firstChipOnly = firstChipOnly;
        _sound = sound;
        var tune = SidTune.Parse(data);
        _builder = sound is null ? SidFilterStartup.CreateBuilder() : new RecordingBuilder();
        try
        {
            _player = SidPlayback.Start(tune, song, sampleRate, roms, _builder);
            if (sound is null)
            {
                // In the old preview the standard filter took effect after power-on.
                SidFilterStartup.Reset((ReSidFpBuilder)_builder);
                return;
            }

            _channels = new Channel[Math.Min(3, _player.ChipCount)];
            for (int i = 0; i < _channels.Length; i++)
            {
                var model = sound.Chip switch
                {
                    ChipChoice.Mos6581 => SidModel.Mos6581,
                    ChipChoice.Mos8580 => SidModel.Mos8580,
                    _ => SidPlayback.ModelOf(_player, i)
                };
                _channels[i] = new Channel(new ManagedChip(model, 7, SidPlayback.ClockRate(_player), sampleRate, sound));
            }
        }
        catch
        {
            _player?.Dispose();
            _builder.Dispose();
            throw;
        }
    }

    public void Read(Span<short> output)
    {
        while (!output.IsEmpty)
        {
            if (_available == 0)
            {
                _position = 0;
                // The native preview selected the filter once per refill, spanning
                // whole player blocks until it had at least 11,025 samples.
                if (_firstChipOnly || _refillSamples == 0)
                    SidFilterStartup.Remember(_sound);
                SidPlayback.Step(_player);
                _available = _builder is RecordingBuilder recorder ? MixChips(recorder) : PlayerSamples.Length;
                _refillSamples += _available;
                if (_refillSamples >= 11025)
                    _refillSamples = 0;
                if (_available == 0)
                    throw new InvalidDataException("The SID preview produced no samples.");
            }

            ReadOnlySpan<short> from = _sound is null ? PlayerSamples : _mixed;
            int n = Math.Min(output.Length, _available);
            from.Slice(_position, n).CopyTo(output);
            output = output[n..];
            _position += n;
            _available -= n;
        }
    }

    private ReadOnlySpan<short> PlayerSamples => _firstChipOnly && _player.ChipCount > 0 ? _player.GetChipSamples(0) : _player.MixedSamples;

    private int MixChips(RecordingBuilder recorder)
    {
        int ready = int.MaxValue;
        // The custom preview starts at reset, including the initial volume and
        // warm-up. Never combine successive Play calls for SIDLite.
        foreach (var w in recorder.Writes)
        {
            if (w.Chip >= _channels.Length) continue;
            Channel channel = _channels[w.Chip];
            channel.Advance(w.Cycle);
            channel.Chip.Write(w.Register, w.Value);
        }
        recorder.Writes.Clear();
        foreach (Channel channel in _channels)
        {
            channel.Advance(_player.Clock);
            ready = Math.Min(ready, channel.Waiting.Count);
        }

        if (_mixed.Length < ready)
            _mixed = new short[ready];
        double divisor = Math.Sqrt(_channels.Length);
        for (int at = 0; at < ready; at++)
        {
            int sum = 0;
            foreach (Channel channel in _channels)
                sum += channel.Waiting[at];
            _mixed[at] = (short)Math.Clamp(sum / divisor, short.MinValue, short.MaxValue);
        }
        foreach (Channel channel in _channels)
            channel.Waiting.RemoveRange(0, ready);
        return ready;
    }

    private sealed class Channel(ManagedChip chip)
    {
        public ManagedChip Chip { get; } = chip;
        public List<short> Waiting { get; } = [];
        private long _cycle;
        private readonly short[] _buffer = new short[ManagedChip.StepCycles];

        public void Advance(long target)
        {
            while (_cycle < target)
            {
                int step = (int)Math.Min(ManagedChip.StepCycles, target - _cycle);
                int n = Chip.Clock(step, _buffer);
                Waiting.AddRange(_buffer.AsSpan(0, n));
                _cycle += step;
            }
        }
    }

    public void Dispose()
    {
        _player.Dispose();
        _builder.Dispose();
    }
}
