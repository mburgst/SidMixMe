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

    public Mp3Encoder(Stream file, int sampleRate, string title)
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
        WriteTitle(title);
        _start = file.Position;
    }

    /// <summary>An ID3v2.3 tag with the title in UTF-16.</summary>
    private void WriteTitle(string title)
    {
        byte[] text = [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes(title)];
        int size = 10 + text.Length;
        _file.Write("ID3"u8);
        _file.Write([3, 0, 0, (byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F)]);
        _file.Write("TIT2"u8);
        _file.Write([(byte)(text.Length >> 24), (byte)(text.Length >> 16), (byte)(text.Length >> 8), (byte)text.Length, 0, 0]);
        _file.Write(text);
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
