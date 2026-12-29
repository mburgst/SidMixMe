using System.Reflection;
using System.Runtime.InteropServices;
using SidMixMe.Mixing;

namespace SidMixMe.Interop;

/// <summary>One write to a SID register; the layout of SidMixWrite in sidmix_bridge.h.</summary>
[StructLayout(LayoutKind.Sequential, Size = 16)]
public struct SidWrite
{
    /// <summary>C64 clocks since the chips were reset.</summary>
    public long Cycle;
    public byte Chip;
    public byte Register;
    public byte Value;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeRecordingInfo
{
    public double CpuHz;
    public long StartCycle;
    public long EndCycle;
    public long WriteCount;
    public int Chips;
    public fixed int Models[3];
    public int HasOpl;
    public int Songs;
    public int Song;
    private int _reserved;
}

/// <summary>The layout of SidMixSound in sidmix_bridge.h.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NativeSound(ChipSound sound)
{
    public int Engine = (int)sound.Engine;
    public int Capacitors6581 = (int)sound.Capacitors6581;
    public int CombinedWaveforms = (int)sound.CombinedWaveforms;
    public int Noise = sound.Noise;
    public int StrongPulseSaw = sound.StrongPulseSaw ? 1 : 0;
    public int DigiBoost = sound.DigiBoost ? 1 : 0;
    public int FilterOff = sound.FilterOff ? 1 : 0;
    private readonly int _reserved = 0;
    public double Curve6581 = sound.Curve6581;
    public double Range6581 = sound.Range6581;
    public double Curve8580 = sound.Curve8580;
    public double DacLeakage = sound.DacLeakage;
    public double Offset6581 = sound.Offset6581;
    public double DcBlocker = sound.DcBlocker;
}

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
    private const int AbiVersion = 4;

    static SidMixNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(SidMixNative).Assembly, Resolve);
        int version = sidmix_abi_version();
        if (version != AbiVersion)
            throw new InvalidOperationException($"The native bridge has version {version}, this program needs {AbiVersion}. Build it again.");
    }

    public static string LastError => Marshal.PtrToStringUTF8(sidmix_last_error()) ?? "";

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
    private static partial nint sidmix_last_error();

    [LibraryImport(Library)]
    public static partial nint sidmix_record(byte* sid, int sidLength, int song, double seconds,
        byte* kernal, byte* basic, byte* chargen, int* cancel);

    [LibraryImport(Library)]
    public static partial void sidmix_recording_info(nint recording, NativeRecordingInfo* info);

    [LibraryImport(Library)]
    public static partial SidWrite* sidmix_recording_writes(nint recording);

    [LibraryImport(Library)]
    public static partial void sidmix_recording_free(nint recording);

    [LibraryImport(Library)]
    public static partial long sidmix_render(SidWrite* writes, long writeCount,
        double cpuHz, long startCycle, long endCycle, int chip, int model, uint voices, int sampleRate, NativeSound* sound,
        short* output, long capacity, int* cancel, long* progress);

    [LibraryImport(Library)]
    public static partial long sidmix_reference(byte* sid, int sidLength, int song, int sampleRate,
        byte* kernal, byte* basic, byte* chargen, short* output, long capacity);

    [LibraryImport(Library)]
    public static partial nint sidmix_preview_open(byte* sid, int sidLength, int song, int sampleRate, byte* kernal, byte* basic, byte* chargen,
        NativeSound* sound, int model);

    [LibraryImport(Library)]
    public static partial int sidmix_preview_read(nint preview, short* output, int count);

    [LibraryImport(Library)]
    public static partial void sidmix_preview_close(nint preview);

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
    public static partial void sidmix_audio_close(nint audio);
}
