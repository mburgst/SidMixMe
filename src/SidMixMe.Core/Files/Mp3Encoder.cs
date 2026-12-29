using System.Text;
using SidMixMe.Interop;

namespace SidMixMe.Files;

/// <summary>Writes stereo as MP3 with 320 kbit/s, the most the format has.</summary>
internal sealed unsafe class Mp3Encoder : IDisposable
{
    public const int Kilobits = 320;

    private readonly Stream _file;
    private readonly long _start;
    private nint _lame;
    private byte[] _buffer = new byte[16384];

    public Mp3Encoder(Stream file, int sampleRate, string title) : this(file, sampleRate, new AudioTags(title)) { }

    public Mp3Encoder(Stream file, int sampleRate, AudioTags metadata)
    {
        _file = file;
        try { _lame = Lame.lame_init(); }
        catch (DllNotFoundException) { throw new InvalidOperationException("The MP3 encoder LAME is missing."); }
        if (_lame == 0)
            throw new InvalidOperationException("The MP3 encoder does not start.");
        _ = Lame.lame_set_in_samplerate(_lame, sampleRate);
        _ = Lame.lame_set_num_channels(_lame, 2);
        _ = Lame.lame_set_brate(_lame, Kilobits);
        _ = Lame.lame_set_quality(_lame, 2);
        // A first frame that says how long the sound really is, for playing without gaps.
        _ = Lame.lame_set_bWriteVbrTag(_lame, 1);
        if (Lame.lame_init_params(_lame) < 0)
        {
            Dispose();
            throw new InvalidOperationException("The MP3 encoder refuses these settings.");
        }
        WriteMetadata(metadata);
        _start = file.Position;
    }

    /// <summary>ID3v2.3 frames with UTF-16, each carrying its own byte order mark.</summary>
    private void WriteMetadata(AudioTags metadata)
    {
        using var frames = new MemoryStream();
        foreach (var tag in metadata.Fields())
        {
            byte[] text = [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes(tag.Value)];
            frames.Write(Encoding.ASCII.GetBytes(tag.Id3));
            frames.Write([(byte)(text.Length >> 24), (byte)(text.Length >> 16), (byte)(text.Length >> 8), (byte)text.Length, 0, 0]);
            frames.Write(text);
        }
        int size = checked((int)frames.Length);
        _file.Write("ID3"u8);
        _file.Write([3, 0, 0, (byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F)]);
        frames.WriteTo(_file);
    }

    public void Write(ReadOnlySpan<float> stereo)
    {
        int frames = stereo.Length / 2, most = frames * 5 / 4 + 7200;
        if (_buffer.Length < most)
            _buffer = new byte[most];
        fixed (float* input = stereo)
        fixed (byte* output = _buffer)
            Take(Lame.lame_encode_buffer_interleaved_ieee_float(_lame, input, frames, output, _buffer.Length));
    }

    public void Finish()
    {
        fixed (byte* output = _buffer)
        {
            Take(Lame.lame_encode_flush(_lame, output, _buffer.Length));
            int size = (int)Lame.lame_get_lametag_frame(_lame, output, (nuint)_buffer.Length);
            if (size <= 0 || size > _buffer.Length)
                return;
            _file.Position = _start;
            _file.Write(_buffer, 0, size);
            _file.Position = _file.Length;
        }
    }

    private void Take(int written)
    {
        if (written < 0)
            throw new InvalidOperationException($"The MP3 encoder failed ({written}).");
        _file.Write(_buffer, 0, written);
    }

    public void Dispose()
    {
        if (_lame != 0)
            _ = Lame.lame_close(_lame);
        _lame = 0;
    }
}
