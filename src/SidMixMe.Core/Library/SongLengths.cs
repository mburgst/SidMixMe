using System.Globalization;
using System.Security.Cryptography;

namespace SidMixMe.Library;

/// <summary>The lengths HVSC lists, looked up by the MD5 of the file.</summary>
public static class SongLengths
{
    /// <summary>Seconds of one song (from 1), null when HVSC does not know the tune.</summary>
    public static double? Lookup(string? databasePath, byte[] sid, int song)
    {
        if (databasePath is null || !File.Exists(databasePath))
            return null;
        string md5 = Convert.ToHexString(MD5.HashData(sid)).ToLowerInvariant();
        if (HvscDatabaseIndex.FindSongLengthLine(databasePath, [md5]) is not { } hit)
            return null;
        string[] lengths = hit.Line[(hit.Line.IndexOf('=') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return song >= 1 && song <= lengths.Length ? Parse(lengths[song - 1]) : null;
    }

    /// <summary>"3:55.594"; an attribute in brackets may follow.</summary>
    public static double? Parse(string text)
    {
        string[] parts = text.Split('(')[0].Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            && double.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)
            ? minutes * 60 + seconds : null;
    }
}
