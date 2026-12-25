using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SidMixMe.Files;

/// <summary>Writes 16-bit WAV files.</summary>
public static class WavFile
{
    public static void Write(string path, ReadOnlySpan<short> samples, int sampleRate, int channels = 1)
    {
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException();

        using FileStream file = File.Create(path);
        WriteHeader(file, checked(samples.Length * 2), sampleRate, channels);
        file.Write(MemoryMarshal.AsBytes(samples));
    }

    /// <summary>The header for a file with so many bytes of samples after it.</summary>
    public static void WriteHeader(Stream file, int bytes, int sampleRate, int channels)
    {
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], checked(36 + bytes));
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], bytes);
        file.Write(header);
    }
}
