using SidMixMe.Mixing;
using SidPlayFp.SidLite;

namespace SidMixMe.Sid;

/// <summary>One independent chip for a rendered track or the live sound preview.</summary>
internal sealed class ManagedChip
{
    // SIDLite advances envelopes in groups of up to seven cycles. Where each clock
    // call ends affects the sound, so preserve the original player's step size.
    internal const int StepCycles = 3000;

    private readonly uint _voices;
    private readonly ReSidFp.Sid? _sid;
    private readonly SidLiteChip? _lite;

    internal ManagedChip(SidModel model, uint voices, double cpuHz, int sampleRate, ChipSound? sound)
    {
        _voices = voices;
        bool is8580 = model == SidModel.Mos8580;
        if (sound?.Engine == SoundEngine.SidLite)
        {
            _lite = new SidLiteChip { Model = is8580 ? SidPlayFp.SidModel.Mos8580 : SidPlayFp.SidModel.Mos6581 };
            int clock = checked((int)Math.Round(cpuHz, MidpointRounding.AwayFromZero));
            if (!_lite.SetSamplingParameters(clock, sampleRate))
                throw new InvalidOperationException("SIDLite refused the sample rate.");
            return;
        }

        _sid = new ReSidFp.Sid();
        _sid.Reset();
        _sid.Model = is8580 ? ReSidFp.ChipModel.Csg8580 : ReSidFp.ChipModel.Mos6581;
        if (!_sid.TrySetSamplingParameters(cpuHz, ReSidFp.SamplingMethod.Resample, sampleRate))
            throw new InvalidOperationException("The chip emulation refused its settings.");

        // SidMixMe's midpoint selects the original 20 µA/V² setting (1 + 39*x).
        _sid.FilterRange6581 = SidFilterStartup.Range(sound);
        _sid.Capacitors6581 = SidFilterStartup.Caps(sound);
        SidFilterStartup.Remember(sound);
        if (sound is null)
            return;

        _sid.FilterCurve6581 = sound.Curve6581;
        _sid.FilterCurve8580 = sound.Curve8580;
        _sid.WaveformStrength = sound.CombinedWaveforms switch
        {
            CombinedWaveforms.Weak => ReSidFp.CombinedWaveforms.Weak,
            CombinedWaveforms.Strong => ReSidFp.CombinedWaveforms.Strong,
            _ => ReSidFp.CombinedWaveforms.Average
        };
        _sid.DacLeakage = sound.DacLeakage;
        _sid.Offset6581 = sound.Offset6581;
        _sid.DcBlockerResistance = sound.DcBlocker;
        _sid.NoiseLevel = Math.Clamp(sound.Noise, 0, 8);
        _sid.StrongPulseSaw = sound.StrongPulseSaw;
        _sid.FilterEnabled = !sound.FilterOff;
        // Keep the 8580's extra input in the whole mix, once per chip.
        if (is8580 && sound.DigiBoost && (voices & 7) == 7)
            _sid.Input(short.MinValue);
    }

    internal int Clock(int cycles, Span<short> output) =>
        _lite is null ? _sid!.Clock(cycles, output) : _lite.Clock(cycles, output);

    internal void Write(byte reg, byte value)
    {
        // Even a silent voice drives its neighbour's sync and ring modulation.
        uint mask = reg switch { 0x04 => 1, 0x0b => 2, 0x12 => 4, _ => 0 };
        if (mask != 0 && (_voices & mask) == 0)
            value &= 0x0e;
        if (_lite is null)
            _sid!.Write(reg, value);
        else if (reg < 0x20)
            _lite.Write(reg, value);
    }

    /// <summary>A block boundary must never split a SIDLite clock step. Carry any
    /// unused samples into the next read, keeping the chip and bus cursor alive.</summary>
    internal sealed class Reader(SidRecording rec, int chip, uint voices, int sampleRate) : Audio.IChipReader
    {
        private readonly ManagedChip _sid = new(rec.Chips[chip], voices, rec.CpuHz, sampleRate, rec.Sound);
        // As for SidRecording.NewBuffer, reserve the fractional sample clock
        // and a generous margin. Never split the chip's original clock step.
        private readonly short[] _scratch = new short[Math.Min(StepCycles,
            (int)Math.Ceiling(StepCycles * (double)sampleRate / rec.CpuHz * 1.003) + 64)];
        private long _now;
        private int _index, _offset, _remaining;

        public int Read(Span<short> output, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            int written = 0;
            while (written < output.Length)
            {
                if (_remaining > 0)
                {
                    int take = Math.Min(output.Length - written, _remaining);
                    _scratch.AsSpan(_offset, take).CopyTo(output[written..]);
                    written += take;
                    _offset += take;
                    _remaining -= take;
                    continue;
                }
                // Consume this clock's whole group together, including writes
                // for neighbouring chips. Never merge writes or clock steps.
                long target = rec.EndCycle;
                var writes = rec.Writes;
                while (_index < writes.Length)
                {
                    ref readonly SidWrite write = ref writes[_index];
                    if (write.Cycle >= rec.EndCycle) break;
                    if (write.Chip == chip)
                    {
                        if (write.Cycle > _now) { target = write.Cycle; break; }
                        _sid.Write(write.Register, write.Value);
                    }
                    if ((++_index & 4095) == 0) cancel.ThrowIfCancellationRequested();
                }
                if (_now >= target) break;
                do
                {
                    cancel.ThrowIfCancellationRequested();
                    bool warming = _now < rec.StartCycle;
                    long through = warming ? Math.Min(target, rec.StartCycle) : target;
                    int step = (int)Math.Min(through - _now, StepCycles);
                    if (warming)
                        _sid.Clock(step, _scratch);
                    else if (output.Length - written >= Math.Min(step, _scratch.Length))
                        written += _sid.Clock(step, output[written..]);
                    else
                    {
                        _remaining = _sid.Clock(step, _scratch);
                        _offset = 0;
                    }
                    _now += step;
                }
                while (_now < target && written < output.Length && _remaining == 0);
            }
            return written;
        }
    }
}
