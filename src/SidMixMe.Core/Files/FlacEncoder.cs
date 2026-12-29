using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace SidMixMe.Files;

/// <summary>
/// Writes stereo of 16 or 24 bits as FLAC (RFC 9639). Each block is tried as left and right and
/// as middle and side, each channel with the fixed predictors and with linear
/// prediction, and the smallest is written. The blocks do not depend on each other, so
/// all processors work on them.
/// </summary>
internal sealed class FlacEncoder : IDisposable
{
    private const int BlockSize = 4096, MaxOrder = 10, Precision = 14, MaxPartitionOrder = 6;

    private readonly Stream _file;
    private readonly int _sampleRate, _width;
    private byte[] _packed = [];
    private readonly IncrementalHash _md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private readonly Block[] _batch;
    private int _full;
    private long _frames, _blocks;
    private int _smallest = int.MaxValue, _largest;

    public FlacEncoder(Stream file, int sampleRate, int width, string title) : this(file, sampleRate, width, new AudioTags(title)) { }

    public FlacEncoder(Stream file, int sampleRate, int width, AudioTags metadata)
    {
        (_file, _sampleRate, _width) = (file, sampleRate, width);
        _batch = [.. Enumerable.Range(0, Environment.ProcessorCount * 2).Select(_ => new Block(sampleRate, width))];
        file.Write("fLaC"u8);
        file.Write([0, 0, 0, 34]);
        file.Write(new byte[34]);   // filled in at the end
        using var buffer = new MemoryStream();
        using var fields = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        void Comment(string value)
        {
            byte[] data = Encoding.UTF8.GetBytes(value);
            fields.Write(data.Length);
            fields.Write(data);
        }
        Comment("SidMixMe");
        var comments = metadata.Fields().ToArray();
        fields.Write(comments.Length);
        foreach (var tag in comments) Comment($"{tag.Flac}={tag.Value}");
        byte[] tags = buffer.ToArray();
        file.Write([0x84, (byte)(tags.Length >> 16), (byte)(tags.Length >> 8), (byte)tags.Length]);
        file.Write(tags);
    }

    public void Write(ReadOnlySpan<int> stereo)
    {
        int bytes = stereo.Length * _width / 8;
        if (_packed.Length < bytes)
            _packed = new byte[bytes];
        WavFile.Pack(stereo, _width, _packed);
        _md5.AppendData(_packed.AsSpan(0, bytes));
        while (stereo.Length > 0)
        {
            Block block = _batch[_full];
            int count = Math.Min(stereo.Length, block.Pending.Length - block.Filled);
            stereo[..count].CopyTo(block.Pending.AsSpan(block.Filled));
            stereo = stereo[count..];
            if ((block.Filled += count) == block.Pending.Length && ++_full == _batch.Length)
                WriteBatch();
        }
    }

    private void WriteBatch()
    {
        int blocks = _full < _batch.Length && _batch[_full].Filled > 0 ? _full + 1 : _full;
        Parallel.For(0, blocks, i => _batch[i].Encode(_blocks + i));
        foreach (Block block in _batch.AsSpan(0, blocks))
        {
            ReadOnlySpan<byte> frame = block.Bytes;
            _file.Write(frame);
            (_smallest, _largest) = (Math.Min(_smallest, frame.Length), Math.Max(_largest, frame.Length));
            _frames += block.Filled / 2;
            _blocks++;
            block.Filled = 0;
        }
        _full = 0;
    }

    public void Finish()
    {
        WriteBatch();
        var info = new byte[34];
        BinaryPrimitives.WriteUInt16BigEndian(info, BlockSize);
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(2), BlockSize);
        if (_blocks > 0)
        {
            (info[4], info[5], info[6]) = ((byte)(_smallest >> 16), (byte)(_smallest >> 8), (byte)_smallest);
            (info[7], info[8], info[9]) = ((byte)(_largest >> 16), (byte)(_largest >> 8), (byte)_largest);
        }
        // 20 bits of rate, 3 of channels less one, 5 of bits less one, 36 of length.
        BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(10), (ulong)_sampleRate << 44 | 1UL << 41 | (ulong)(_width - 1) << 36 | (ulong)_frames);
        _md5.GetHashAndReset(info.AsSpan(18));
        _file.Position = 8;
        _file.Write(info);
        _file.Position = _file.Length;
    }

    public void Dispose() => _md5.Dispose();

    private sealed class Block(int sampleRate, int width)
    {
        public readonly int[] Pending = new int[BlockSize * 2];
        public int Filled;
        private readonly double[] _window = new double[BlockSize];
        private readonly Channel[] _channels = [new(), new(), new(), new()];
        private readonly BitWriter _bits = new();

        public ReadOnlySpan<byte> Bytes => _bits.Bytes;

        public void Encode(long number)
        {
            int count = Filled / 2;
            for (int i = 0; i < count; i++)
            {
                int left = Pending[i * 2], right = Pending[i * 2 + 1];
                _channels[0].Samples[i] = left;
                _channels[1].Samples[i] = right;
                _channels[2].Samples[i] = (left + right) >> 1;
                _channels[3].Samples[i] = left - right;
            }
            for (int i = 0; i < 4; i++)
                Analyse(_channels[i], count, i == 3 ? width + 1 : width);

            long l = _channels[0].Bits, r = _channels[1].Bits, m = _channels[2].Bits, s = _channels[3].Bits;
            long best = Math.Min(Math.Min(l + r, l + s), Math.Min(s + r, m + s));
            (int code, int first, int second) = best == l + r ? (1, 0, 1) : best == l + s ? (8, 0, 3) : best == s + r ? (9, 3, 1) : (10, 2, 3);

            _bits.Clear();
            _bits.Write(0x3FFE, 14);
            _bits.Write(0, 2);
            _bits.Write(count == BlockSize ? 12u : 7u, 4);
            _bits.Write(sampleRate == 44100 ? 9u : 0u, 4);
            _bits.Write((uint)code, 4);
            _bits.Write(width == 24 ? 6u : 4u, 3);
            _bits.Write(0, 1);
            WriteNumber(number);
            if (count != BlockSize)
                _bits.Write((uint)(count - 1), 16);
            _bits.Write(Crc8(_bits.Bytes), 8);
            WriteChannel(_channels[first], count, first == 3 ? width + 1 : width);
            WriteChannel(_channels[second], count, second == 3 ? width + 1 : width);
            _bits.Align();
            _bits.Write(Crc16(_bits.Bytes), 16);
        }

        /// <summary>The number of the block, coded like a character in UTF-8.</summary>
        private void WriteNumber(long number)
        {
            if (number < 0x80)
            {
                _bits.Write((uint)number, 8);
                return;
            }
            int more = 1;
            while (number >> (6 * more + 6 - more) != 0)
                more++;
            _bits.Write((uint)(0xFF << (7 - more) & 0xFF | (int)(number >> (6 * more))), 8);
            while (more-- > 0)
                _bits.Write((uint)(0x80 | (int)(number >> (6 * more)) & 0x3F), 8);
        }

        // ---- one channel of a block ------------------------------------------------

        private enum Kind { Constant, Verbatim, Fixed, Linear }

        private sealed class Channel
        {
            public readonly int[] Samples = new int[BlockSize];
            public int[] Residual = new int[BlockSize], Trial = new int[BlockSize];
            public readonly int[] Coefficients = new int[MaxOrder];
            public Kind Kind;
            public int Order, Shift, PartitionOrder;
            public int[] Parameters = new int[1 << MaxPartitionOrder], TrialParameters = new int[1 << MaxPartitionOrder];
            public long Bits;
        }

        private void Analyse(Channel c, int count, int width)
        {
            ReadOnlySpan<int> x = c.Samples.AsSpan(0, count);
            if (!x.ContainsAnyExcept(x[0]))
            {
                (c.Kind, c.Bits) = (Kind.Constant, 8 + width);
                return;
            }
            (c.Kind, c.Order, c.Bits) = (Kind.Verbatim, 0, 8 + (long)count * width);

            for (int order = 0; order <= Math.Min(4, count - 1); order++)
            {
                for (int i = order; i < count; i++)
                {
                    c.Trial[i] = order switch
                    {
                        0 => x[i],
                        1 => x[i] - x[i - 1],
                        2 => x[i] - 2 * x[i - 1] + x[i - 2],
                        3 => x[i] - 3 * x[i - 1] + 3 * x[i - 2] - x[i - 3],
                        _ => x[i] - 4 * x[i - 1] + 6 * x[i - 2] - 4 * x[i - 3] + x[i - 4]
                    };
                }
                Keep(c, Kind.Fixed, order, count, 8 + order * width, null, 0);
            }
            if (count > 4 * MaxOrder)
                Predict(c, x, width);
        }

        private void Predict(Channel c, ReadOnlySpan<int> x, int width)
        {
            int count = x.Length;
            // A window that is level in the middle: Tukey's.
            Span<double> windowed = _window.AsSpan(0, count);
            int edge = count / 4;
            for (int i = 0; i < count; i++)
            {
                int near = Math.Min(i, count - 1 - i);
                windowed[i] = x[i] * (near >= edge ? 1 : 0.5 - 0.5 * Math.Cos(Math.PI * near / edge));
            }
            Span<double> correlation = stackalloc double[MaxOrder + 1];
            for (int lag = 0; lag <= MaxOrder; lag++)
            {
                double sum = 0;
                for (int i = lag; i < count; i++)
                    sum += windowed[i] * windowed[i - lag];
                correlation[lag] = sum;
            }
            if (correlation[0] <= 0)
                return;

            Span<double> a = stackalloc double[MaxOrder], before = stackalloc double[MaxOrder];
            Span<int> rounded = stackalloc int[MaxOrder];
            double error = correlation[0];
            for (int order = 1; order <= MaxOrder; order++)
            {
                double reflection = correlation[order];
                for (int i = 0; i < order - 1; i++)
                    reflection -= a[i] * correlation[order - 1 - i];
                reflection /= error;
                a[..(order - 1)].CopyTo(before);
                for (int i = 0; i < order - 1; i++)
                    a[i] = before[i] - reflection * before[order - 2 - i];
                a[order - 1] = reflection;
                error *= 1 - reflection * reflection;
                if (!(error > 0))
                    return;
                if (order is not (4 or 6 or 8 or MaxOrder))
                    continue;

                double largest = 0;
                foreach (double value in a[..order]) largest = Math.Max(largest, Math.Abs(value));
                int shift = Math.Clamp(Precision - 2 - (int)Math.Floor(Math.Log2(largest)), 0, 15);
                double carried = 0;
                for (int i = 0; i < order; i++)
                {
                    // What rounding loses goes to the next one.
                    double exact = a[i] * (1 << shift) + carried;
                    rounded[i] = (int)Math.Clamp(Math.Round(exact), -(1 << Precision - 1), (1 << Precision - 1) - 1);
                    carried = exact - rounded[i];
                }
                bool fits = true;
                for (int i = order; i < count; i++)
                {
                    long sum = 0;
                    for (int j = 0; j < order; j++)
                        sum += (long)rounded[j] * x[i - 1 - j];
                    long residual = x[i] - (sum >> shift);
                    fits &= Math.Abs(residual) < 1 << 28;
                    c.Trial[i] = (int)residual;
                }
                if (fits)
                    Keep(c, Kind.Linear, order, count, 8 + order * width + 4 + 5 + order * Precision, rounded[..order], shift);
            }
        }

        /// <summary>Takes over the trial when it is smaller than what there is.</summary>
        private static void Keep(Channel c, Kind kind, int order, int count, long head, ReadOnlySpan<int> coefficients, int shift)
        {
            (long bits, int partitions) = Partition(c, order, count);
            if (head + bits >= c.Bits)
                return;
            (c.Kind, c.Order, c.Bits, c.PartitionOrder, c.Shift) = (kind, order, head + bits, partitions, shift);
            coefficients.CopyTo(c.Coefficients);
            (c.Residual, c.Trial) = (c.Trial, c.Residual);
            (c.Parameters, c.TrialParameters) = (c.TrialParameters, c.Parameters);
        }

        /// <summary>The best way to cut the trial into partitions; leaves their parameters in the channel.</summary>
        private static (long Bits, int Order) Partition(Channel c, int order, int count)
        {
            long best = long.MaxValue;
            int bestOrder = 0;
            Span<int> parameters = stackalloc int[1 << MaxPartitionOrder];
            for (int partitionOrder = 0; partitionOrder <= MaxPartitionOrder; partitionOrder++)
            {
                int size = count >> partitionOrder;
                if (size << partitionOrder != count || size <= order)
                    break;
                long bits = 6;
                for (int p = 0; p < 1 << partitionOrder; p++)
                {
                    int from = p == 0 ? order : p * size, to = (p + 1) * size;
                    ulong sum = 0;
                    for (int i = from; i < to; i++) sum += Zigzag(c.Trial[i]);
                    // Near the logarithm of the mean; the neighbours are tried too.
                    int guess = sum == 0 ? 0 : Math.Max(0, BitOperations.Log2(Math.Max(1, sum / (ulong)(to - from))));
                    long smallest = long.MaxValue;
                    for (int k = Math.Max(0, guess - 1); k <= Math.Min(30, guess + 1); k++)
                    {
                        long needed = (long)(to - from) * (k + 1);
                        for (int i = from; i < to; i++) needed += Zigzag(c.Trial[i]) >> k;
                        if (needed < smallest) (smallest, parameters[p]) = (needed, k);
                    }
                    bits += 5 + smallest;
                }
                if (bits >= best)
                    continue;
                (best, bestOrder) = (bits, partitionOrder);
                parameters.CopyTo(c.TrialParameters);
            }
            return (best, bestOrder);
        }

        private static uint Zigzag(int value) => (uint)(value << 1 ^ value >> 31);

        private void WriteChannel(Channel c, int count, int width)
        {
            _bits.Write(0, 1);
            _bits.Write(c.Kind switch { Kind.Constant => 0, Kind.Verbatim => 1, Kind.Fixed => 8 + (uint)c.Order, _ => 31 + (uint)c.Order }, 6);
            _bits.Write(0, 1);
            int plain = c.Kind switch { Kind.Constant => 1, Kind.Verbatim => count, _ => c.Order };
            for (int i = 0; i < plain; i++)
                _bits.WriteSigned(c.Samples[i], width);
            if (c.Kind is Kind.Constant or Kind.Verbatim)
                return;
            if (c.Kind == Kind.Linear)
            {
                _bits.Write(Precision - 1, 4);
                _bits.WriteSigned(c.Shift, 5);
                for (int i = 0; i < c.Order; i++)
                    _bits.WriteSigned(c.Coefficients[i], Precision);
            }
            _bits.Write(1, 2);   // parameters of five bits
            _bits.Write((uint)c.PartitionOrder, 4);
            int size = count >> c.PartitionOrder;
            for (int p = 0; p < 1 << c.PartitionOrder; p++)
            {
                int k = c.Parameters[p];
                _bits.Write((uint)k, 5);
                for (int i = p == 0 ? c.Order : p * size; i < (p + 1) * size; i++)
                {
                    uint value = Zigzag(c.Residual[i]);
                    _bits.WriteZeros((int)(value >> k));
                    _bits.Write(1, 1);
                    if (k > 0) _bits.Write(value & (1u << k) - 1, k);
                }
            }
        }
    }

    // ---- bits and checksums -------------------------------------------------------

    private sealed class BitWriter
    {
        private byte[] _bytes = new byte[32768];
        private int _count, _held;
        private ulong _hold;

        public ReadOnlySpan<byte> Bytes => _bytes.AsSpan(0, _count);

        public void Clear() => (_count, _held, _hold) = (0, 0, 0);

        public void Write(uint value, int bits)
        {
            _hold = _hold << bits | value;
            _held += bits;
            while (_held >= 8)
            {
                if (_count == _bytes.Length) Array.Resize(ref _bytes, _count * 2);
                _bytes[_count++] = (byte)(_hold >> (_held -= 8));
            }
        }

        public void WriteSigned(int value, int bits) => Write((uint)value & (uint)((1L << bits) - 1), bits);

        public void WriteZeros(int count)
        {
            for (; count > 24; count -= 24) Write(0, 24);
            if (count > 0) Write(0, count);
        }

        public void Align()
        {
            if (_held > 0) Write(0, 8 - _held);
        }
    }

    private static readonly ushort[] Crc8Table = Table(0x07 << 8), Crc16Table = Table(0x8005);

    private static ushort[] Table(int polynomial)
    {
        var table = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            int value = i << 8;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 0x8000) != 0 ? value << 1 ^ polynomial : value << 1;
            table[i] = (ushort)value;
        }
        return table;
    }

    private static uint Crc8(ReadOnlySpan<byte> bytes)
    {
        int crc = 0;
        foreach (byte b in bytes) crc = Crc8Table[crc ^ b] >> 8;
        return (uint)crc;
    }

    private static uint Crc16(ReadOnlySpan<byte> bytes)
    {
        int crc = 0;
        foreach (byte b in bytes) crc = (crc << 8 ^ Crc16Table[crc >> 8 ^ b]) & 0xFFFF;
        return (uint)crc;
    }
}
