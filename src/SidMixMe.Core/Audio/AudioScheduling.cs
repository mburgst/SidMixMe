using System.Runtime.InteropServices;

namespace SidMixMe.Audio;

/// <summary>Give the thread feeding the device a Windows audio time slice.
/// Registration and release must both run on that thread.</summary>
internal sealed partial class AudioScheduling : IDisposable
{
    private nint _task;

    public void Start()
    {
        if (!OperatingSystem.IsWindows() || _task != 0) return;
        try
        {
            uint index = 0;
            _task = AvSetMmThreadCharacteristicsW("Audio", ref index);
        }
        // MMCSS is optional. A refused registration returns zero. Older or
        // stripped-down Windows installations may lack the API altogether.
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    public void Stop()
    {
        if (_task == 0) return;
        AvRevertMmThreadCharacteristics(_task);
        _task = 0;
    }

    public void Dispose() => Stop();

    [LibraryImport("avrt.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint AvSetMmThreadCharacteristicsW(string taskName, ref uint index);

    [LibraryImport("avrt.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int AvRevertMmThreadCharacteristics(nint handle);
}
