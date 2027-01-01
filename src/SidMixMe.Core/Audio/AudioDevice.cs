using System.Runtime.InteropServices;
using SidMixMe.Interop;

namespace SidMixMe.Audio;

public sealed record AudioEndpoint(string Id, string Name, bool IsDefault);

/// <summary>One producer. Only Stop drops PCM. A failed Start and Disconnect
/// both leave the unread part of the queue intact.</summary>
internal interface IAudioDevice : IDisposable
{
    bool Start(string id);
    int Stop();
    void Disconnect();
    int Queued { get; }
    int Underruns { get; }
    void Write(ReadOnlySpan<float> stereo);
    // Enumeration uses an independent context, off the producer thread.
    AudioEndpoint[] Enumerate();
}

internal sealed unsafe class AudioDevice : IAudioDevice
{
    private readonly AudioScheduling _scheduling = new();
    private nint _handle;

    public bool Start(string id)
    {
        // Register before the native call can start draining the prefilled queue.
        _scheduling.Start();
        if (SidMixNative.sidmix_audio_start(_handle, Player.SampleRate, id) == 0) return true;
        _scheduling.Stop();
        return false;
    }

    public int Stop()
    {
        int discarded = _handle == 0 ? 0 : SidMixNative.sidmix_audio_stop(_handle);
        _scheduling.Stop();
        return discarded;
    }

    public void Disconnect()
    {
        _scheduling.Stop();
        if (_handle != 0) SidMixNative.sidmix_audio_disconnect(_handle);
    }

    public int Queued => _handle == 0 ? 0 : SidMixNative.sidmix_audio_queued(_handle);
    public int Underruns => _handle == 0 ? 0 : SidMixNative.sidmix_audio_underruns(_handle);

    public void Write(ReadOnlySpan<float> stereo)
    {
        // Room for the largest selectable lead plus the last whole block.
        // Changing the lead in either direction never reallocates the queue.
        if (_handle == 0 && (_handle = SidMixNative.sidmix_audio_open(Player.RingFrames)) == 0)
            throw new InvalidOperationException("Could not allocate the playback buffer.");
        fixed (float* input = stereo)
            if (SidMixNative.sidmix_audio_write(_handle, input, stereo.Length / 2) != stereo.Length / 2)
                throw new InvalidOperationException("Could not queue the complete audio block.");
    }

    public AudioEndpoint[] Enumerate()
    {
        for (int capacity = 16; ; )
        {
            fixed (NativeEndpoint* devices = new NativeEndpoint[capacity])
            {
                int count = SidMixNative.sidmix_audio_devices(devices, capacity);
                if (count > capacity)
                {
                    capacity = count;
                    continue;
                }
                var result = new AudioEndpoint[count];
                for (int i = 0; i < count; i++)
                    result[i] = new(Marshal.PtrToStringUTF8((nint)devices[i].Id)!,
                        Marshal.PtrToStringUTF8((nint)devices[i].Name)!, devices[i].IsDefault != 0);
                return result;
            }
        }
    }

    public void Dispose()
    {
        _scheduling.Dispose();
        if (_handle != 0) SidMixNative.sidmix_audio_close(_handle);
        _handle = 0;
    }
}
