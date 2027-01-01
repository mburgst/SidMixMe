using System.Reflection;
using System.Runtime.InteropServices;

namespace SidMixMe.Interop;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeEndpoint
{
    public fixed byte Id[544];
    public fixed byte Name[256];
    public int IsDefault;
}

internal static unsafe partial class SidMixNative
{
    private const string Library = "sidmixbridge";
    private const int AbiVersion = 5;

    static SidMixNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(SidMixNative).Assembly, Resolve);
        int version = sidmix_abi_version();
        if (version != AbiVersion)
            throw new InvalidOperationException($"The native bridge has version {version}, this program needs {AbiVersion}. Build it again.");
    }

    private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name == Lame.Library)
            return Lame.Load(assembly);
        if (name != Library)
            return 0;
        string file = OperatingSystem.IsWindows() ? "sidmixbridge.dll"
            : OperatingSystem.IsMacOS() ? "libsidmixbridge.dylib" : "libsidmixbridge.so";
        return NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "native", file));
    }

    [LibraryImport(Library)]
    private static partial int sidmix_abi_version();

    [LibraryImport(Library)]
    public static partial int sidmix_audio_devices(NativeEndpoint* devices, int capacity);

    [LibraryImport(Library)]
    public static partial nint sidmix_audio_open(int bufferFrames);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int sidmix_audio_start(nint audio, int sampleRate, string id);

    [LibraryImport(Library)]
    public static partial void sidmix_audio_disconnect(nint audio);

    [LibraryImport(Library)]
    public static partial int sidmix_audio_stop(nint audio);

    [LibraryImport(Library)]
    public static partial int sidmix_audio_write(nint audio, float* stereo, int frames);

    [LibraryImport(Library)]
    public static partial int sidmix_audio_queued(nint audio);

    [LibraryImport(Library)]
    public static partial int sidmix_audio_underruns(nint audio);

    [LibraryImport(Library)]
    public static partial ulong sidmix_audio_starvation(nint audio);

    [LibraryImport(Library)]
    public static partial void sidmix_audio_close(nint audio);
}
