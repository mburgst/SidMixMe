namespace SidMixMe.Sid;

/// <summary>The C64 ROMs some tunes need. An image of the wrong size counts as missing:
/// the library copies a fixed number of bytes without looking at the length.</summary>
public sealed class C64Roms(byte[]? kernal, byte[]? basic, byte[]? chargen)
{
    public static readonly C64Roms None = new(null, null, null);

    public byte[]? Kernal { get; } = Checked(kernal, 0x2000);
    public byte[]? Basic { get; } = Checked(basic, 0x2000);
    public byte[]? Chargen { get; } = Checked(chargen, 0x1000);

    public static C64Roms FromFolder(string folder)
    {
        return new C64Roms(Read("kernal-901227-03.bin"), Read("basic-901226-01.bin"), Read("chargen-901225-01.bin"));

        byte[]? Read(string name)
        {
            string path = Path.Combine(folder, name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    private static byte[]? Checked(byte[]? image, int size) => image?.Length == size ? image : null;
}
