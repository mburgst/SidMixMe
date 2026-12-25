using System.Buffers.Binary;
using System.Text;
using SidMixMe.Library;

namespace SidMixMe.Sid;

/// <summary>What the header of a PSID or RSID file says.</summary>
public sealed record SidFile(string Title, string Author, string Released, int Songs, int StartSong, int Chips)
{
    public static SidFile Parse(ReadOnlySpan<byte> file)
    {
        if (file.Length < 0x76 || !(file.StartsWith("PSID"u8) || file.StartsWith("RSID"u8)))
            throw new InvalidDataException("This is not a SID file.");
        int songs = Math.Max(1, (int)BinaryPrimitives.ReadUInt16BigEndian(file[0x0e..]));
        int start = BinaryPrimitives.ReadUInt16BigEndian(file[0x10..]);
        // Version 3 names the address of a second chip, version 4 that of a third.
        int version = file[5], chips = 1;
        if (version >= 3 && file.Length >= 0x7c && file[0x7a] != 0)
            chips = version >= 4 && file[0x7b] != 0 ? 3 : 2;
        return new SidFile(Text(file, 0x16), Text(file, 0x36), Text(file, 0x56), songs, start >= 1 && start <= songs ? start : 1, chips);
    }

    private static string Text(ReadOnlySpan<byte> file, int at)
    {
        ReadOnlySpan<byte> field = file.Slice(at, 32);
        int end = field.IndexOf((byte)0);
        return SidCharset.ForDisplay(Encoding.Latin1.GetString(end < 0 ? field : field[..end])).Trim();
    }
}
