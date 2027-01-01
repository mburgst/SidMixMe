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
    OutputLoss Loss => new(Underruns, null);
    void Write(ReadOnlySpan<float> stereo);
    // Enumeration uses an independent context. Callers must treat returned
    // snapshots as immutable. An unchanged scan may return the same array.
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
    private bool _legacy;
    public OutputLoss Loss
    {
        get
        {
            if (_handle == 0) return default;
            if (!_legacy)
            {
                try
                {
                    ulong value = SidMixNative.sidmix_audio_starvation(_handle);
                    return new((int)(value >> 32), (uint)value);
                }
                catch (EntryPointNotFoundException) { _legacy = true; }
            }
            return new(Underruns, null);
        }
    }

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

    // A cue can also probe synchronously before opening. Give overlapping
    // probes independent storage without making either wait for the other.
    private DeviceScan? _scan;

    public AudioEndpoint[] Enumerate()
    {
        var scan = Interlocked.Exchange(ref _scan, null) ?? new DeviceScan();
        try { return scan.Read(); }
        finally { Volatile.Write(ref _scan, scan); }
    }

    private sealed class DeviceScan
    {
        private NativeEndpoint[] _buffer = new NativeEndpoint[16];
        private NativeEndpoint[] _previous = [];
        private AudioEndpoint[] _list = [];

        public AudioEndpoint[] Read()
        {
            while (true)
            {
                fixed (NativeEndpoint* devices = _buffer)
                {
                    int count = SidMixNative.sidmix_audio_devices(devices, _buffer.Length);
                    if (count > _buffer.Length)
                    {
                        _buffer = new NativeEndpoint[count];
                        continue;
                    }
                    // The bridge zero-initializes each endpoint. Decode only
                    // changed snapshots and never mutate a published list.
                    var current = _buffer.AsSpan(0, count);
                    if (MemoryMarshal.AsBytes(current).SequenceEqual(MemoryMarshal.AsBytes(_previous.AsSpan())))
                        return _list;

                    var result = new AudioEndpoint[count];
                    for (int i = 0; i < count; i++)
                        result[i] = new(Marshal.PtrToStringUTF8((nint)devices[i].Id)!,
                            Marshal.PtrToStringUTF8((nint)devices[i].Name)!, devices[i].IsDefault != 0);
                    _previous = current.ToArray();
                    return _list = result;
                }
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
