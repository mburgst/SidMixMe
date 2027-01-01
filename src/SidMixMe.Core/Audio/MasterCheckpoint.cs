namespace SidMixMe.Audio;

// The enclosing mixer checkpoint binds the exact binary version, SID
// sources, DSP inputs and position to this data. Keep full precision for
// the filter memories, the incomplete 100 ms window and the entire gate
// history so resuming at any block yields the same integrated loudness.
internal sealed partial class MasterCheck
{
    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(_frames);
        writer.Write(_power);
        writer.Write(_peak);
        writer.Write(_samplePeak);
        writer.Write(_reduction);
        writer.Write(_peakAt);
        writer.Write(_silence);
        writer.Write(_lastJump);
        writer.Write(_lastReduction);
        writer.Write(_silenceIndex);
        writer.Write(_limiterIndex);
        _left.SaveState(writer);
        _right.SaveState(writer);
        _leftPeak.SaveState(writer);
        _rightPeak.SaveState(writer);
        _stereo.SaveState(writer);
        writer.Write(_energies.Count);
        foreach (double value in _energies) writer.Write(value);
        // Keep insertion order. Several detectors may still update a
        // warning that began hundreds of blocks before this checkpoint.
        writer.Write(_issues.Count);
        foreach (var issue in _issues)
        {
            writer.Write((int)issue.Kind);
            writer.Write(issue.At);
            writer.Write(issue.Duration);
            writer.Write(issue.Magnitude.HasValue);
            if (issue.Magnitude.HasValue) writer.Write(issue.Magnitude.Value);
            writer.Write(issue.Message);
        }
    }

    internal static MasterCheck LoadState(BinaryReader reader, long frame)
    {
        var meter = new MasterCheck
        {
            _frames = reader.ReadInt64(),
            _power = Number(reader),
            _peak = Number(reader),
            _samplePeak = Number(reader),
            _reduction = Number(reader),
            _peakAt = reader.ReadInt64(),
            _silence = reader.ReadInt32(),
            _lastJump = reader.ReadInt32(),
            _lastReduction = reader.ReadInt32(),
            _silenceIndex = reader.ReadInt32(),
            _limiterIndex = reader.ReadInt32()
        };
        if (meter._frames != frame || meter._peakAt < 0 || meter._peakAt > frame || meter._silence < 0 ||
            meter._silence > frame / Step || meter._power < 0 || meter._peak < 0 || meter._samplePeak < 0 || meter._reduction < 0)
            throw new InvalidDataException("Invalid measurement position.");
        meter._left.LoadState(reader);
        meter._right.LoadState(reader);
        meter._leftPeak.LoadState(reader);
        meter._rightPeak.LoadState(reader);
        meter._stereo.LoadState(reader, frame);
        int energies = reader.ReadInt32();
        if (energies != frame / Step || energies > (reader.BaseStream.Length - reader.BaseStream.Position) / sizeof(double))
            throw new InvalidDataException("Invalid loudness history.");
        meter._energies.EnsureCapacity(energies);
        for (int i = 0; i < energies; i++) meter._energies.Add(Number(reader));
        int warnings = reader.ReadInt32();
        if (warnings is < 0 or > 32768 || meter._silenceIndex < -1 || meter._silenceIndex >= warnings ||
            meter._limiterIndex < -1 || meter._limiterIndex >= warnings || (meter._silence >= 10 && meter._silenceIndex < 0))
            throw new InvalidDataException("Invalid warning history.");
        for (int i = 0; i < warnings; i++)
        {
            var kind = (MasterProblem)reader.ReadInt32();
            double at = Number(reader), duration = Number(reader);
            double? value = reader.ReadBoolean() ? Number(reader) : null;
            var message = reader.ReadString();
            if (!Enum.IsDefined(kind) || at < 0 || duration < 0 || message.Length > 1024 ||
                at + duration > (frame + 1d) / Player.SampleRate)
                throw new InvalidDataException("Invalid audio warning.");
            meter._issues.Add(new(at, message) { Duration = duration, Kind = kind, Magnitude = value });
        }
        meter._stereo.ValidateIndices(warnings);
        return meter;
    }

    internal static double Number(BinaryReader reader)
    {
        double value = reader.ReadDouble();
        return double.IsFinite(value) ? value : throw new InvalidDataException("Invalid meter state.");
    }
}

internal sealed partial class StereoCheck
{
    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(_block);
        writer.Write(_lastPeak);
        writer.Write(_lastClick);
        writer.Write(_lastBass);
        writer.Write(_leftLow);
        writer.Write(_rightLow);
        writer.Write(_leftBass);
        writer.Write(_rightBass);
        writer.Write(_power);
        writer.Write(_mono);
        writer.Write(_bottom);
        writer.Write(_bassMono);
        writer.Write(_maxL);
        writer.Write(_maxR);
        writer.Write(_lastLeft);
        writer.Write(_lastRight);
        writer.Write(_changeL);
        writer.Write(_changeR);
        writer.Write(_bed);
        writer.Write(_monoRun);
        writer.Write(_bassRun);
        writer.Write(_dropRun);
        writer.Write(_riseRun);
        writer.Write(_phaseAt);
        writer.Write(_thinAt);
        writer.Write(_bassAt);
        writer.Write(_phaseMax);
        writer.Write(_thinMax);
        writer.Write(_bassMax);
    }

    internal void LoadState(BinaryReader reader, long frame)
    {
        _block = reader.ReadInt64();
        if (_block != frame / Size) throw new InvalidDataException("Invalid stereo position.");
        _lastPeak = reader.ReadInt64();
        _lastClick = reader.ReadInt64();
        _lastBass = reader.ReadInt64();
        double Next() => MasterCheck.Number(reader);
        (_leftLow, _rightLow, _leftBass, _rightBass) = (Next(), Next(), Next(), Next());
        (_power, _mono, _bottom, _bassMono, _maxL, _maxR) = (Next(), Next(), Next(), Next(), Next(), Next());
        (_lastLeft, _lastRight, _changeL, _changeR, _bed) = (Next(), Next(), Next(), Next(), Next());
        _monoRun = reader.ReadInt32();
        _bassRun = reader.ReadInt32();
        _dropRun = reader.ReadInt32();
        _riseRun = reader.ReadInt32();
        _phaseAt = reader.ReadInt32();
        _thinAt = reader.ReadInt32();
        _bassAt = reader.ReadInt32();
        (_phaseMax, _thinMax, _bassMax) = (Next(), Next(), Next());
    }

    internal void ValidateIndices(int count)
    {
        if ((_monoRun >= 2 && (_phaseAt < 0 || _phaseAt >= count)) ||
            (_bassRun >= 2 && (_thinAt < 0 || _thinAt >= count)) ||
            ((_riseRun >= 3 || _dropRun >= 5) && (_bassAt < -1 || _bassAt >= count)))
            throw new InvalidDataException("Invalid stereo warning index.");
    }
}
