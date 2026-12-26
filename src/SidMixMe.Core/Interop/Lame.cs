using System.Reflection;
using System.Runtime.InteropServices;

namespace SidMixMe.Interop;

/// <summary>The MP3 encoder LAME, a library of its own beside the bridge.</summary>
internal static unsafe partial class Lame
{
    public const string Library = "mp3lame";

    // The way to the library is set up there, once for the whole assembly.
    static Lame() => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(SidMixNative).TypeHandle);

    public static nint Load(Assembly assembly)
    {
        string[] names = OperatingSystem.IsWindows() ? ["libmp3lame-0.dll", "libmp3lame.dll"]
            : OperatingSystem.IsMacOS() ? ["libmp3lame.0.dylib"] : ["libmp3lame.so.0"];
        foreach (string name in names)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "native", name);
            if (File.Exists(path))
                return NativeLibrary.Load(path);
        }
        // On Linux the system's own will do.
        return NativeLibrary.TryLoad(names[0], assembly, DllImportSearchPath.SafeDirectories, out nint found) ? found : 0;
    }

    [LibraryImport(Library)] public static partial nint lame_init();
    [LibraryImport(Library)] public static partial int lame_set_in_samplerate(nint lame, int rate);
    [LibraryImport(Library)] public static partial int lame_set_num_channels(nint lame, int channels);
    [LibraryImport(Library)] public static partial int lame_set_brate(nint lame, int kilobits);
    [LibraryImport(Library)] public static partial int lame_set_quality(nint lame, int quality);
    [LibraryImport(Library)] public static partial int lame_set_bWriteVbrTag(nint lame, int write);
    [LibraryImport(Library)] public static partial int lame_init_params(nint lame);
    [LibraryImport(Library)] public static partial int lame_encode_buffer_interleaved_ieee_float(nint lame, float* stereo, int frames, byte* output, int size);
    [LibraryImport(Library)] public static partial int lame_encode_flush(nint lame, byte* output, int size);
    [LibraryImport(Library)] public static partial nuint lame_get_lametag_frame(nint lame, byte* output, nuint size);
    [LibraryImport(Library)] public static partial int lame_close(nint lame);
}
