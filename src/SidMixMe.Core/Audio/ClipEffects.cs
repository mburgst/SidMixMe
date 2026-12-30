using System.Runtime.InteropServices;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>What the effects of a clip are set to at one moment.</summary>
internal readonly record struct EffectSettings(double Bass, double Mid, double Treble, double Filter)
{
    public static EffectSettings Of(Clip clip, double arranged) => new(
        clip.Bass.At(arranged), clip.Mid.At(arranged), clip.Treble.At(arranged),
        Math.Clamp(clip.Filter + clip.FilterCurve.At(arranged, 0) + VoiceFade.Filter(clip, arranged), -1, 1));

    /// <summary>On the way to a target, no faster than the ear forgives. The filter stops in its middle.</summary>
    public EffectSettings Toward(EffectSettings target, double seconds)
    {
        double most = seconds / 0.02;
        double Move(double from, double to) => from + Math.Clamp(to - from, -most, most);
        double filter = Move(Filter, target.Filter);
        return new(Move(Bass, target.Bass), Move(Mid, target.Mid), Move(Treble, target.Treble), filter * Filter < 0 ? 0 : filter);
    }
}

/// <summary>
/// The equaliser and the filter of one clip, in stereo. The equaliser splits the sound
/// into three bands that add up to it again with nothing but a turn of phase, so a band
/// at zero is really gone. The filter closes from above on one side of its middle and
/// from below on the other. A clip that uses neither is not touched at all.
/// </summary>
internal sealed class ClipEffects(int sampleRate)
{
    private const double LowSplit = 250, HighSplit = 2500;
    private const double Butterworth = 1.4142135623730951;
    // A fourth-order Butterworth filter in two halves, the second a little more resonant.
    private const double FirstDamping = 1.8477590650225735, SecondDamping = 0.6;
    private const double BlendEnd = 0.04;        // up to here the filter fades in
    private const double SwitchSeconds = 0.02;   // for switching the equaliser on and off

    /// <summary>State-variable filter (Zavalishin's): stable while its frequency moves.</summary>
    private struct Section
    {
        private double _a, _b;

        public (double Low, double Band, double High) Next(double input, double g, double damping)
        {
            double a1 = 1 / (1 + g * (g + damping)), a2 = g * a1, a3 = g * a2;
            double rest = input - _b;
            double band = a1 * _a + a2 * rest, low = _b + a2 * _a + a3 * rest;
            (_a, _b) = (2 * band - _a, 2 * low - _b);
            return (low, band, input - damping * band - low);
        }

        /// <summary>What dies away would end in numbers so small that they are slow.</summary>
        public void Settle()
        {
            if (Math.Abs(_a) < 1e-15) _a = 0;
            if (Math.Abs(_b) < 1e-15) _b = 0;
        }
    }

    private const int SplitSections = 7, Sections = SplitSections + 2;
    private readonly Section[] _sections = new Section[2 * Sections];
    private readonly double _g1 = Math.Tan(Math.PI * LowSplit / sampleRate), _g2 = Math.Tan(Math.PI * HighSplit / sampleRate);
    private double _equaliser = -1;
    private int _side;

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(_equaliser);
        writer.Write(_side);
        writer.Write(MemoryMarshal.AsBytes(_sections.AsSpan()));
    }

    internal void LoadState(BinaryReader reader)
    {
        _equaliser = reader.ReadDouble();
        _side = reader.ReadInt32();
        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(_sections.AsSpan()));
    }

    internal ClipEffects Copy()
    {
        var result = new ClipEffects(sampleRate) { _equaliser = _equaliser, _side = _side };
        _sections.CopyTo(result._sections, 0);
        return result;
    }

    public void Reset()
    {
        Array.Clear(_sections);
        (_equaliser, _side) = (-1, 0);
    }

    /// <summary>Where the filter cuts, in Hz: from 18 kHz down to 80, or from 20 up to 9000.</summary>
    public static double CutOff(double position) => position < 0
        ? 18000 * Math.Pow(80.0 / 18000, -position)
        : 20 * Math.Pow(9000.0 / 20, position);

    /// <param name="usesEqualiser">Anywhere in the clip: switching it within one would be heard.</param>
    public void Process(Span<float> stereo, EffectSettings from, EffectSettings to, bool usesEqualiser)
    {
        int count = stereo.Length / 2;
        double wanted = usesEqualiser ? 1 : 0;
        // -1: the first block, nothing to fade from.
        if (_equaliser < 0)
            _equaliser = wanted;
        if (_equaliser > 0 || wanted > 0)
            Equalise(stereo, count, from, to, wanted);

        int side = Math.Sign(from.Filter != 0 ? from.Filter : to.Filter);
        if (side == 0)
            return;
        if (side != _side)
        {
            for (int channel = 0; channel < 2; channel++)
                _sections.AsSpan(channel * Sections + SplitSections, 2).Clear();
            _side = side;
        }
        Filter(stereo, count, side, from.Filter, to.Filter);
    }

    private void Equalise(Span<float> stereo, int count, EffectSettings from, EffectSettings to, double wanted)
    {
        double step = Math.Sign(wanted - _equaliser) / (SwitchSeconds * sampleRate);
        double start = _equaliser;
        for (int channel = 0; channel < 2; channel++)
        {
            Span<Section> s = _sections.AsSpan(channel * Sections, SplitSections);
            for (int i = 0; i < count; i++)
            {
                double input = stereo[i * 2 + channel], share = (double)i / count;
                var split = s[0].Next(input, _g1, Butterworth);
                double low = s[1].Next(split.Low, _g1, Butterworth).Low;
                double upper = s[2].Next(split.High, _g1, Butterworth).High;
                split = s[3].Next(upper, _g2, Butterworth);
                double mid = s[4].Next(split.Low, _g2, Butterworth).Low;
                double high = s[5].Next(split.High, _g2, Butterworth).High;
                // The second split turns the phase of the upper bands; the bass must turn with them.
                double turned = low - 2 * Butterworth * s[6].Next(low, _g2, Butterworth).Band;
                double output = turned * (from.Bass + (to.Bass - from.Bass) * share)
                    + mid * (from.Mid + (to.Mid - from.Mid) * share)
                    + high * (from.Treble + (to.Treble - from.Treble) * share);
                double amount = Math.Clamp(start + step * i, 0, 1);
                stereo[i * 2 + channel] = (float)(input + (output - input) * amount);
            }
            foreach (ref Section section in s) section.Settle();
        }
        _equaliser = Math.Clamp(start + step * count, 0, 1);
    }

    private void Filter(Span<float> stereo, int count, int side, double from, double to)
    {
        double g = Math.Tan(Math.PI * CutOff(from) / sampleRate), gEnd = Math.Tan(Math.PI * CutOff(to) / sampleRate);
        double blend = Math.Min(1, Math.Abs(from) / BlendEnd), blendEnd = Math.Min(1, Math.Abs(to) / BlendEnd);
        // At the very middle the cut-off of the other side would be taken.
        if (from == 0) g = Math.Tan(Math.PI * CutOff(side * 1e-9) / sampleRate);
        if (to == 0) gEnd = Math.Tan(Math.PI * CutOff(side * 1e-9) / sampleRate);
        for (int channel = 0; channel < 2; channel++)
        {
            Span<Section> s = _sections.AsSpan(channel * Sections + SplitSections, 2);
            for (int i = 0; i < count; i++)
            {
                double share = (double)i / count, input = stereo[i * 2 + channel];
                double now = g + (gEnd - g) * share;
                var first = s[0].Next(input, now, FirstDamping);
                var second = s[1].Next(side < 0 ? first.Low : first.High, now, SecondDamping);
                double output = side < 0 ? second.Low : second.High;
                stereo[i * 2 + channel] = (float)(input + (output - input) * (blend + (blendEnd - blend) * share));
            }
            foreach (ref Section section in s) section.Settle();
        }
    }
}
