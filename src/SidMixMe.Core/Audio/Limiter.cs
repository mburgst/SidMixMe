using System.Runtime.InteropServices;

namespace SidMixMe.Audio;

/// <summary>
/// Keeps the sum of the tunes below full scale. It hears a peak coming and turns the
/// volume down in time, instead of bending the waves, and is not there below its ceiling.
/// </summary>
internal sealed class Limiter
{
    /// <summary>Frames the sound comes out later than it went in.</summary>
    public const int Delay = 256;

    /// <summary>A little below 1, for the players and MP3 decoders that compute what lies between the samples.</summary>
    public const float Ceiling = 0.97f;

    private const int Size = Delay + 1;
    // It stays down this long after a peak, or it would follow the single waves of a bass.
    private const int Hold = Size + 1500;
    private const float Release = 1 / (0.15f * 44100);

    private readonly float[] _left = new float[Size], _right = new float[Size], _gains = new float[Size];
    // The least gain wanted within the hold: a queue in which each is larger than the one before.
    private readonly float[] _wanted = new float[Hold];
    private readonly long[] _places = new long[Hold];
    private int _first, _count;
    private long _at;
    private float _gain = 1, _minimum = 1;
    private double _sum;

    public Limiter() => Reset();

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(_first);
        writer.Write(_count);
        writer.Write(_at);
        writer.Write(_gain);
        writer.Write(_sum);
        writer.Write(MemoryMarshal.AsBytes(_left.AsSpan()));
        writer.Write(MemoryMarshal.AsBytes(_right.AsSpan()));
        writer.Write(MemoryMarshal.AsBytes(_gains.AsSpan()));
        writer.Write(MemoryMarshal.AsBytes(_wanted.AsSpan()));
        writer.Write(MemoryMarshal.AsBytes(_places.AsSpan()));
    }

    internal void LoadState(BinaryReader reader)
    {
        _first = reader.ReadInt32();
        _count = reader.ReadInt32();
        _at = reader.ReadInt64();
        _gain = reader.ReadSingle();
        _sum = reader.ReadDouble();
        if (_first is < 0 or >= Hold || _count is < 0 or > Hold || _at < 0)
            throw new InvalidDataException("Invalid limiter history.");
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(_left.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(_right.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(_gains.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(_wanted.AsSpan()));
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(_places.AsSpan()));
        _minimum = 1;
    }

    internal void CopyTo(Limiter copy)
    {
        _left.CopyTo(copy._left, 0);
        _right.CopyTo(copy._right, 0);
        _gains.CopyTo(copy._gains, 0);
        _wanted.CopyTo(copy._wanted, 0);
        _places.CopyTo(copy._places, 0);
        (copy._first, copy._count, copy._at, copy._gain, copy._sum) = (_first, _count, _at, _gain, _sum);
        // The meter measures the next block alone. The ring and gain envelope continue.
        copy._minimum = 1;
    }

    public float TakeMinimumGain()
    {
        float result = _minimum;
        _minimum = 1;
        return result;
    }

    public void Reset()
    {
        Array.Clear(_left);
        Array.Clear(_right);
        Array.Fill(_gains, 1);
        _minimum = 1;
        (_first, _count, _at, _gain, _sum) = (0, 0, 0, 1, Size);
    }

    /// <summary>Takes a frame and gives back the one from <see cref="Delay"/> frames before.</summary>
    public (float Left, float Right) Next(float left, float right)
    {
        float peak = Math.Max(Math.Abs(left), Math.Abs(right)), wanted = peak > Ceiling ? Ceiling / peak : 1;
        if (_count > 0 && _places[_first] <= _at - Hold)
            (_first, _count) = ((_first + 1) % Hold, _count - 1);
        while (_count > 0 && _wanted[(_first + _count - 1) % Hold] >= wanted)
            _count--;
        int end = (_first + _count++) % Hold;
        (_wanted[end], _places[end]) = (wanted, _at);

        // Down at once and up slowly; the mean over the delay makes a slope of the step, which is
        // down by the time the peak comes out.
        float least = _wanted[_first];
        _gain = least < _gain ? least : Math.Min(least, _gain + (1 - _gain) * Release + 1e-7f);
        int now = (int)(_at % Size), old = (int)((_at + 1) % Size);
        _sum += _gain - _gains[now];
        _gains[now] = _gain;
        (_left[now], _right[now]) = (left, right);
        _at++;
        float gain = (float)Math.Min(1, _sum / Size);
        _minimum = Math.Min(gain, _minimum);
        return gain > 0.999999f ? (_left[old], _right[old]) : (_left[old] * gain, _right[old] * gain);
    }
}
