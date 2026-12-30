using System.Buffers.Binary;
using SidMixMe.Audio;

namespace SidMixMe.Files;

/// <summary>Reopen each staged file after encoder disposal, before any move.
/// Validate this program's 44.1 kHz stereo formats and the exact sample count.</summary>
internal static class AudioIntegrity
{
    internal static void Verify(string path, long frames, long? expectedBytes = null, Action? poll = null)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            if (expectedBytes.HasValue && expectedBytes.Value != file.Length)
                throw new InvalidDataException($"The size of {Path.GetFileName(path)} changed during export.");
            if (Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".wav" => Wave(file, frames),
                ".flac" => Flac(file, frames),
                ".mp3" => Mp3(file, frames, poll),
                _ => false
            }) return;
        }
        catch (EndOfStreamException) { }
        throw new InvalidDataException($"Audio validation failed for {Path.GetFileName(path)}. Check the available disk space and try again.");
    }

    private static bool Wave(Stream file, long frames)
    {
        Span<byte> header = stackalloc byte[44];
        file.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != file.Length - 8 ||
            !header[8..16].SequenceEqual("WAVEfmt "u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[20..]) != 0x00020001 ||
            BinaryPrimitives.ReadInt32LittleEndian(header[24..]) != Player.SampleRate ||
            BinaryPrimitives.ReadInt16LittleEndian(header[34..]) != 24 || !header[36..40].SequenceEqual("data"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[40..]) != frames * 6 || file.Length < 44 + frames * 6) return false;
        file.Position = 44 + frames * 6;
        if (file.Position == file.Length) return true;
        file.ReadExactly(header[..12]);
        return header[..4].SequenceEqual("LIST"u8) && header[8..12].SequenceEqual("INFO"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == file.Length - file.Position + 4;
    }

    private static bool Flac(Stream file, long frames)
    {
        Span<byte> header = stackalloc byte[46];
        file.ReadExactly(header);
        ulong info = BinaryPrimitives.ReadUInt64BigEndian(header[18..]);
        if (!header[..4].SequenceEqual("fLaC"u8) || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != 34 ||
            info != ((ulong)Player.SampleRate << 44 | 1UL << 41 | 23UL << 36 | (ulong)frames) || header[42] != 0x84) return false;
        file.Position += header[43] << 16 | header[44] << 8 | header[45];
        int smallest = header[12] << 16 | header[13] << 8 | header[14];
        int largest = header[15] << 16 | header[16] << 8 | header[17];
        int size = BinaryPrimitives.ReadUInt16BigEndian(header[8..]);
        if (size == 0 || smallest <= 0 || largest < smallest) return false;
        long blocks = (frames + size - 1) / size, bytes = file.Length - file.Position;
        return bytes >= blocks * smallest && bytes <= blocks * largest && file.ReadByte() == 0xff && file.ReadByte() == 0xf8;
    }

    private static bool Mp3(Stream file, long frames, Action? poll)
    {
        Span<byte> packet = stackalloc byte[1050];
        file.ReadExactly(packet[..10]);
        if (!packet[..3].SequenceEqual("ID3"u8)) return false;
        file.Position += packet[6] << 21 | packet[7] << 14 | packet[8] << 7 | packet[9];
        ReadOnlySpan<int> rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
        long count = 0;
        int padding = 0;
        while (file.Position < file.Length)
        {
            if (count % 64 == 0) poll?.Invoke();
            file.ReadExactly(packet[..4]);
            int rate = rates[packet[2] >> 4];
            if (packet[0] != 255 || (packet[1] & 0xfe) != 0xfa || (packet[2] & 12) != 0 || rate == 0 ||
                count != 0 && rate != Mp3Encoder.Kilobits) return false;
            int size = 144000 * rate / Player.SampleRate + ((packet[2] >> 1) & 1);
            file.ReadExactly(packet[4..size]);
            if (count++ != 0) continue;
            if (size < 180 || !packet[36..40].SequenceEqual("Info"u8)) return false;
            // LAME stores encoder delay and padding as two unsigned 12-bit values.
            padding = ((packet[177] << 4) | packet[178] >> 4) + (((packet[178] & 15) << 8) | packet[179]);
        }
        return count > 1 && (count - 1) * 1152 - padding == frames;
    }
}
