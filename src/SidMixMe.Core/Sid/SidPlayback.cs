using ReSidFp;
using SidPlayFp;
using SidPlayFp.C64;
using PlayerModel = SidPlayFp.SidModel;

namespace SidMixMe.Sid;

/// <summary>A SID bus write at an absolute Phi1 clock since the last reset.</summary>
public struct SidWrite
{
    public long Cycle;
    public byte Chip;
    public byte Register;
    public byte Value;
}

/// <summary>Shared startup for recordings, browser previews and the first-chip check.</summary>
internal static class SidPlayback
{
    public static SidPlayer Start(SidTune tune, int song, int sampleRate, C64Roms roms, SidBuilder? builder = null)
    {
        var options = new PlaybackOptions
        {
            SampleRate = sampleRate,
            Builder = builder,
            PowerOnDelay = 0,
            Stereo = false,
            KernalRom = roms.Kernal,
            BasicRom = roms.Basic,
            CharacterRom = roms.Chargen
        };
        var player = new SidPlayer();
        try
        {
            if (!player.Configure(options) || !player.Load(tune, Math.Max(0, song)))
                throw new InvalidDataException(player.Error);
            if (player.ChipCount == 0 && (builder is RecordingBuilder || !player.InstalledOpl))
                throw new InvalidDataException("The tune uses no SID chip.");
            return player;
        }
        catch
        {
            player.Dispose();
            throw;
        }
    }

    // libsidplayfp passed the CPU clock to the chip through a float.
    public static double ClockRate(SidPlayer player) => (float)player.CpuFrequency;

    public static SidModel ModelOf(SidPlayer player, int index) =>
        player.GetSidModel(index) == PlayerModel.Mos8580 ? SidModel.Mos8580 : SidModel.Mos6581;

    public static void Step(SidPlayer player)
    {
        // A recorder produces zero PCM frames. Its clock still advances.
        if (!player.TryPlay(ManagedChip.StepCycles, out _))
            throw new InvalidDataException(player.Error);
    }
}

/// <summary>Log the bus and run only the digital SID model, on demand for reads.</summary>
internal sealed class RecordingBuilder(CancellationToken cancel = default) : SidBuilder("SidMixMe")
{
    public List<SidWrite> Writes { get; } = [];
    public override string Credits => "SidMixMe register recorder";

    protected override SidDevice Create(int index, SidChip chip, PlayerModel model, double cpuFrequency,
        PlaybackOptions options, EventScheduler scheduler) =>
        new Tap(index, chip, model, options, Writes, cancel);

    private sealed class Tap(int index, SidChip chip, PlayerModel model, PlaybackOptions options,
        List<SidWrite> writes, CancellationToken token) : SidDevice(index, chip, model, options)
    {
        private readonly byte _chip = checked((byte)index);
        private readonly DigitalSid _sid = new(model == PlayerModel.Mos6581 ? ChipModel.Mos6581 : ChipModel.Csg8580);
        private readonly List<SidWrite> _pending = [];
        private long _clock;

        protected override void ResetCore(byte volume)
        {
            _clock = 0;
            _pending.Clear();
            _sid.Reset();
            _sid.Write(0x18, volume);
            // Power-on volume is part of the recording even though it is not a CPU write.
            writes.RemoveAll(w => w.Chip == _chip);
            writes.Add(new SidWrite { Chip = _chip, Register = 0x18, Value = volume });
        }

        protected override void Flush(long time) { }

        protected override void WriteCore(long time, byte offset, byte value)
        {
            var write = new SidWrite { Cycle = time, Chip = _chip, Register = offset, Value = value };
            writes.Add(write);
            _pending.Add(write);
            if (_pending.Count >= 1 << 20) CatchUp(time);
        }

        protected override byte ReadCore(long time, byte offset)
        {
            CatchUp(time);
            return _sid.Read(offset);
        }

        private void CatchUp(long time)
        {
            foreach (SidWrite write in _pending)
            {
                Advance(write.Cycle);
                _sid.Write(write.Register, write.Value);
            }
            _pending.Clear();
            Advance(time);
        }

        private void Advance(long time)
        {
            while (_clock < time)
            {
                token.ThrowIfCancellationRequested();
                int cycles = (int)Math.Min(time - _clock, 1_000_000);
                _sid.ClockDigital(cycles);
                _clock += cycles;
            }
        }
    }
}
