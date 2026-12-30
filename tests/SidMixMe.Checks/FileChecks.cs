using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Common;
using SharpCompress.Writers.SevenZip;
using SidMixMe.Files;
using SidMixMe.Mixing;

/// <summary>Checks project packages and reads back exported audio with independent decoders.</summary>
internal static class FileChecks
{
    private const int Rate = 44100;

    public static void Run(Action<string, bool> check, string? keep = null)
    {
        Packages(check).GetAwaiter().GetResult();
        ExportChecks54.Run(check).GetAwaiter().GetResult();
        ExportChecks55.Run(check).GetAwaiter().GetResult();
        ExportChecks56.Run(check).GetAwaiter().GetResult();
        ExportChecks57.Run(check).GetAwaiter().GetResult();
        var random = new Random(3);
        (string Name, int Frames, Func<int, (double, double)> Sound)[] sounds =
        [
            ("silence", 9000, _ => (0, 0)),
            ("a sine and another", 44100, i => (0.7 * Math.Sin(i * 0.05), 0.4 * Math.Sin(i * 0.031))),
            ("the same on both sides", 20000, i => (0.9 * Math.Sin(i * 0.01), 0.9 * Math.Sin(i * 0.01))),
            ("noise at full scale", 30000, _ => (random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1)),
            ("opposite extremes", 10000, i => (i / 50 % 2 == 0 ? 1 : -1, i / 50 % 2 == 0 ? -1 : 1)),
            ("one click in silence", 8192, i => (i == 5000 ? -1 : 0, 0)),
            ("one single sample", 1, _ => (0.5, -0.5)),
            ("a block and one sample", 4097, i => (Math.Sin(i * 0.3), 0)),
            ("a block and eleven", 4107, i => (Math.Sin(i * 0.02), Math.Sin(i * 0.02 + 1)))
        ];
        foreach ((string name, int frames, Func<int, (double, double)> sound) in sounds)
        {
            foreach (int width in new[] { 16, 24 })
            {
                double full = 1 << width - 1;
                var samples = new int[frames * 2];
                for (int i = 0; i < frames; i++)
                {
                    (double left, double right) = sound(i);
                    (samples[i * 2], samples[i * 2 + 1]) = ((int)Math.Clamp(left * full, -full, full - 1), (int)Math.Clamp(right * full, -full, full - 1));
                }
                using var file = new MemoryStream();
                using (var encoder = new FlacEncoder(file, Rate, width, "Tëst"))
                {
                    // In uneven pieces, as a caller may.
                    for (int at = 0; at < samples.Length;)
                    {
                        int count = Math.Min(samples.Length - at, 2 * random.Next(1, 5000));
                        encoder.Write(samples.AsSpan(at, count));
                        at += count;
                    }
                    encoder.Finish();
                }
                if (keep is not null)
                {
                    Directory.CreateDirectory(keep);
                    File.WriteAllBytes(Path.Combine(keep, $"{name.Replace(' ', '-')}-{width}.flac"), file.ToArray());
                }
                int[] back = [];
                string problem = "";
                try { back = ReadFlac(file.ToArray()); }
                catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException) { problem = ", " + e.Message; }
                check($"FLAC, {width} bits, {name}: the same samples, {100.0 * file.Length / (44 + samples.Length * width / 8):F0} % of the size{problem}", back.AsSpan().SequenceEqual(samples));
            }
        }
    }

    private static async Task Packages(Action<string, bool> check)
    {
        string folder = Directory.CreateTempSubdirectory("sidmixme-packages-").FullName;
        try
        {
            string package = Path.Combine(folder, "Travel.7z"), tune = Path.Combine(folder, "tone.sid");
            byte[] data = [.. MixChecks.Tune(beat: false), .. new byte[140000]];
            File.WriteAllBytes(tune, data);
            var mix = new Mix { Setlist = [new Clip { File = tune, Title = "Tone", Length = 30, Out = 30 }] };
            string before = mix.ToJson();
            File.WriteAllText(package, "old package");
            File.WriteAllText(package + ".tmp", "unrelated");
            string previous = Path.Combine(folder, "Travel");
            Directory.CreateDirectory(previous);
            string marker = Path.Combine(previous, "Travel.sidmix");
            File.WriteAllText(marker, "earlier import");
            string[] Contents() => [.. Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order()];
            string[] start = Contents();
            bool Untouched() => File.ReadAllText(package + ".tmp") == "unrelated" && File.ReadAllText(marker) == "earlier import";

            static async Task<bool> CancelDuringWrite(Func<Action<string, double>, CancellationToken, Task> work)
            {
                using var stop = new CancellationTokenSource();
                try
                {
                    await work((_, done) => { if (done is > 0.25 and < 1) stop.Cancel(); }, stop.Token);
                    return false;
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return true; }
            }

            check("cancelling while packing keeps the old archive and neighbours, with no temporary file",
                await CancelDuringWrite((report, token) => ProjectPackage.ExportAsync(package, mix, null, report, token))
                && File.ReadAllText(package) == "old package" && Untouched() && Contents().SequenceEqual(start));

            var steps = new List<double>();
            bool Progress() => steps is [0, _, .., 1] && steps.SequenceEqual(steps.Order());
            await ProjectPackage.ExportAsync(package, mix, null, (_, done) => steps.Add(done));
            check("packing reports progress, leaves the input mix alone and replaces only the chosen file",
                Progress() && before == mix.ToJson() && Untouched() && Contents().SequenceEqual(start));
            byte[] packed = File.ReadAllBytes(package);
            check("cancelling while unpacking leaves no partial folder or changes to a previous import",
                await CancelDuringWrite((report, token) => ProjectPackage.ImportAsync(package, report, token))
                && Contents().SequenceEqual(start) && Untouched() && packed.SequenceEqual(File.ReadAllBytes(package)));

            steps.Clear();
            string[] opened = await Task.WhenAll(ProjectPackage.ImportAsync(package, (_, done) => steps.Add(done)), ProjectPackage.ImportAsync(package));
            check("concurrent imports report progress and unpack complete setlists to separate folders",
                Progress() && Untouched() && opened[0] != opened[1] && Directory.GetDirectories(folder).Length == 3
                && opened.All(path => File.ReadAllBytes(MixFile.Load(path, null).Setlist.Single().File).SequenceEqual(data)));

            string bad = Path.Combine(folder, "bad.7z");
            async Task<bool> Rejected(string json, params string[] other)
            {
                using (var file = File.Create(bad))
                using (var writer = new SevenZipWriter(file, new SevenZipWriterOptions(CompressionType.LZMA2)))
                {
                    foreach (string name in other)
                        writer.Write(name, new MemoryStream(data), null);
                    writer.Write("bad.sidmix", new MemoryStream(Encoding.UTF8.GetBytes(json)), null);
                }
                string[] expected = Contents();
                try { await ProjectPackage.ImportAsync(bad); }
                catch (InvalidDataException) { return Contents().SequenceEqual(expected) && Untouched(); }
                return false;
            }
            check("bad mix JSON leaves no unpacked tunes", await Rejected("{", "tunes/own/good.sid"));
            check("case variants cannot silently overwrite a tune", await Rejected(before, "tunes/own/one.sid", "tunes/own/ONE.sid"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public static void Exports(Action<string, bool> check, string wav, string flac, string mp3)
    {
        byte[] packed = File.ReadAllBytes(flac);
        int[] plain = ReadWav(wav);
        check($"FLAC holds the WAV's samples in {100.0 * packed.Length / (plain.Length * 3 + 44):F0} % of the size", ReadFlac(packed).AsSpan().SequenceEqual(plain));
        check("the export uses the 24 bits", plain.Any(s => (s & 0xFF) != 0));
        (double seconds, int kilobits, bool info) = ReadMp3(File.ReadAllBytes(mp3));
        double expected = plain.Length / 2.0 / Rate;
        check($"MP3 of {seconds:F2} s with {kilobits} kbit/s, the mix has {expected:F2} s", Math.Abs(seconds - expected) < 0.001 && kilobits == 320 && info);
    }

    /// <summary>The samples of a stereo WAV with 24 bits.</summary>
    public static int[] ReadWav(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        int bytes = BitConverter.ToInt32(file, 40);
        if (BitConverter.ToInt16(file, 22) != 2 || BitConverter.ToInt32(file, 24) != Rate || BitConverter.ToInt32(file, 28) != Rate * 6
            || BitConverter.ToInt16(file, 32) != 6 || BitConverter.ToInt16(file, 34) != 24 || file.Length != 44 + bytes)
            throw new InvalidDataException("another WAV than expected");
        return [.. Enumerable.Range(0, bytes / 3).Select(i => file[44 + i * 3] | file[45 + i * 3] << 8 | (sbyte)file[46 + i * 3] << 16)];
    }

    /// <summary>The length less what the encoder says it added, from the frames themselves.</summary>
    private static (double Seconds, int Kilobits, bool Info) ReadMp3(byte[] file)
    {
        int at = 10 + (file[6] << 21 | file[7] << 14 | file[8] << 7 | file[9]);
        if (file[0] != 'I') throw new InvalidDataException("no title");
        int[] rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int frames = 0, kilobits = 0, added = 0;
        bool info = false;
        while (at + 4 <= file.Length)
        {
            if (file[at] != 0xFF || (file[at + 1] & 0xFE) != 0xFA) throw new InvalidDataException($"no frame at {at}");
            int rate = rates[file[at + 2] >> 4], size = 144000 * rate / Rate + (file[at + 2] >> 1 & 1);
            if (frames == 0 && file.AsSpan(at + 36, 4).SequenceEqual("Info"u8))
            {
                info = true;
                // Delay and padding, twelve bits each, 141 bytes into LAME's part.
                int gaps = at + 36 + 120 + 21;
                added = (file[gaps] << 4 | file[gaps + 1] >> 4) + ((file[gaps + 1] & 15) << 8 | file[gaps + 2]);
            }
            else
                kilobits = kilobits == 0 || kilobits == rate ? rate : -1;
            frames++;
            at += size;
        }
        return (((frames - (info ? 1 : 0)) * 1152 - added) / (double)Rate, kilobits, info);
    }

    // ---- a plain FLAC reader ------------------------------------------------------

    private sealed class Bits(byte[] data, int at)
    {
        private long _bit = at * 8L;
        public int Byte => (int)(_bit >> 3);
        public void Align() => _bit = (_bit + 7) & ~7L;
        public int One() { int value = data[_bit >> 3] >> (7 - (int)(_bit & 7)) & 1; _bit++; return value; }
        public long Read(int count) { long value = 0; while (count-- > 0) value = value << 1 | (uint)One(); return value; }
        public long Signed(int count) { long value = Read(count); return value >= 1L << count - 1 ? value - (1L << count) : value; }
    }

    private static int Crc(ReadOnlySpan<byte> data, int width, int polynomial)
    {
        int crc = 0;
        foreach (byte b in data)
        {
            crc ^= b << width - 8;
            for (int i = 0; i < 8; i++) crc = (crc & 1 << width - 1) != 0 ? crc << 1 ^ polynomial : crc << 1;
        }
        return crc & (1 << width) - 1;
    }

    private static int[] ReadFlac(byte[] data)
    {
        if (!data.AsSpan(0, 4).SequenceEqual("fLaC"u8)) throw new InvalidDataException("no FLAC");
        long total = (long)(BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(18)) & 0xFFFFFFFFF);
        int at = 4;
        for (bool last = false; !last;)
        {
            last = (data[at] & 0x80) != 0;
            at += 4 + (data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);
        }
        int width = (int)(BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(18)) >> 36 & 31) + 1;
        var samples = new List<int>();
        for (int block = 0; at < data.Length; block++)
        {
            var bits = new Bits(data, at);
            if (bits.Read(16) != 0xFFF8) throw new InvalidDataException("no frame");
            int sizeCode = (int)bits.Read(4), rate = (int)bits.Read(4), code = (int)bits.Read(4);
            if (rate != 9 || bits.Read(4) != (width == 24 ? 12 : 8)) throw new InvalidDataException("another format");
            long number = bits.Read(8);
            if (number >= 0xC0)
            {
                int more = number >= 0xF0 ? 3 : number >= 0xE0 ? 2 : 1;
                number &= 0x3F >> more;
                while (more-- > 0) number = number << 6 | bits.Read(8) & 0x3F;
            }
            if (number != block) throw new InvalidDataException($"block {number} instead of {block}");
            int size = sizeCode == 7 ? (int)bits.Read(16) + 1 : 256 << sizeCode - 8;
            int crc = Crc(data.AsSpan(at, bits.Byte - at), 8, 7);
            if (bits.Read(8) != crc) throw new InvalidDataException("head damaged");
            long[] a = Channel(bits, size, code == 9 ? width + 1 : width), b = Channel(bits, size, code is 8 or 10 ? width + 1 : width);
            for (int i = 0; i < size; i++)
            {
                (long left, long right) = code switch
                {
                    8 => (a[i], a[i] - b[i]),
                    9 => (a[i] + b[i], b[i]),
                    10 => ((2 * a[i] + (b[i] & 1) + b[i]) >> 1, (2 * a[i] + (b[i] & 1) - b[i]) >> 1),
                    _ => (a[i], b[i])
                };
                samples.Add((int)left);
                samples.Add((int)right);
            }
            bits.Align();
            crc = Crc(data.AsSpan(at, bits.Byte - at), 16, 0x8005);
            if (bits.Read(16) != crc) throw new InvalidDataException("frame damaged");
            at = bits.Byte;
        }
        int[] all = [.. samples];
        if (total != all.Length / 2) throw new InvalidDataException("wrong length");
        if (!MD5.HashData(all.SelectMany(v => BitConverter.GetBytes(v).Take(width / 8)).ToArray()).AsSpan().SequenceEqual(data.AsSpan(26, 16))) throw new InvalidDataException("wrong checksum");
        return all;
    }

    private static long[] Channel(Bits bits, int size, int width)
    {
        bits.Read(1);
        int kind = (int)bits.Read(6);
        bits.Read(1);
        var x = new long[size];
        if (kind == 0) { Array.Fill(x, bits.Signed(width)); return x; }
        if (kind == 1) { for (int i = 0; i < size; i++) x[i] = bits.Signed(width); return x; }
        int order = kind >= 32 ? kind - 31 : kind - 8, shift = 0;
        for (int i = 0; i < order; i++) x[i] = bits.Signed(width);
        long[] weights = order switch { 0 => [], 1 => [1], 2 => [2, -1], 3 => [3, -3, 1], _ => [4, -6, 4, -1] };
        if (kind >= 32)
        {
            int precision = (int)bits.Read(4) + 1;
            shift = (int)bits.Signed(5);
            weights = new long[order];
            for (int i = 0; i < order; i++) weights[i] = bits.Signed(precision);
        }
        int parameterBits = bits.Read(2) == 0 ? 4 : 5, partitions = 1 << (int)bits.Read(4);
        for (int p = 0, i = order; p < partitions; p++)
        {
            int k = (int)bits.Read(parameterBits);
            for (; i < size / partitions * (p + 1); i++)
            {
                long value = 0;
                while (bits.One() == 0) value++;
                value = value << k | bits.Read(k);
                long sum = 0;
                for (int j = 0; j < order; j++) sum += weights[j] * x[i - 1 - j];
                x[i] = (value >> 1 ^ -(value & 1)) + (sum >> shift);
            }
        }
        return x;
    }
}
