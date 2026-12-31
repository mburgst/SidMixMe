using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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

    private readonly struct Coefficients
    {
        internal readonly double A1, A2, A3, Damping;

        internal Coefficients(double g, double damping)
        {
            Damping = damping;
            A1 = 1 / (1 + g * (g + damping));
            A2 = g * A1;
            A3 = g * A2;
        }
    }

    /// <summary>State-variable filter (Zavalishin's). One independent channel
    /// per lane keeps the scalar order of every feedback calculation.</summary>
    private struct Section
    {
        private Vector128<double> _a, _b;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public (Vector128<double> Low, Vector128<double> Band, Vector128<double> High) Next(
            Vector128<double> input, in Coefficients c)
        {
            var rest = input - _b;
            var band = _a * c.A1 + rest * c.A2;
            var low = _b + _a * c.A2 + rest * c.A3;
            _a = band * 2 - _a;
            _b = low * 2 - _b;
            return (low, band, input - band * c.Damping - low);
        }

        /// <summary>What dies away would end in numbers so small that they are slow.</summary>
        public void Settle()
        {
            var threshold = Vector128.Create(1e-15);
            _a = Vector128.AndNot(_a, Vector128.LessThan(Vector128.Abs(_a), threshold));
            _b = Vector128.AndNot(_b, Vector128.LessThan(Vector128.Abs(_b), threshold));
        }

        public readonly void Write(BinaryWriter writer, int channel)
        {
            writer.Write(_a[channel]);
            writer.Write(_b[channel]);
        }

        public void Read(BinaryReader reader, int channel)
        {
            _a = _a.WithElement(channel, reader.ReadDouble());
            _b = _b.WithElement(channel, reader.ReadDouble());
        }
    }

    private const int SplitSections = 7, Sections = SplitSections + 2;
    private readonly Section[] _sections = new Section[Sections];
    private readonly Coefficients _low = new(Math.Tan(Math.PI * LowSplit / sampleRate), Butterworth);
    private readonly Coefficients _high = new(Math.Tan(Math.PI * HighSplit / sampleRate), Butterworth);
    private double _equaliser = -1;
    private int _side;

    internal void SaveState(BinaryWriter writer)
    {
        writer.Write(_equaliser);
        writer.Write(_side);
        // Keep the checkpoint format channel-major, independent of SIMD layout.
        for (int channel = 0; channel < 2; channel++)
            foreach (var section in _sections) section.Write(writer, channel);
    }

    internal void LoadState(BinaryReader reader)
    {
        _equaliser = reader.ReadDouble();
        _side = reader.ReadInt32();
        for (int channel = 0; channel < 2; channel++)
            foreach (ref var section in _sections.AsSpan()) section.Read(reader, channel);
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
        var frames = MemoryMarshal.Cast<float, Vector64<float>>(stereo);
        double wanted = usesEqualiser ? 1 : 0;
        // -1: the first block, nothing to fade from.
        if (_equaliser < 0)
            _equaliser = wanted;
        if (_equaliser > 0 || wanted > 0)
            Equalise(frames, from, to, wanted);

        int side = Math.Sign(from.Filter != 0 ? from.Filter : to.Filter);
        if (side == 0)
            return;
        if (side != _side)
        {
            _sections.AsSpan(SplitSections).Clear();
            _side = side;
        }
        Filter(frames, side, from.Filter, to.Filter);
    }

    private void Equalise(Span<Vector64<float>> frames, EffectSettings from, EffectSettings to, double wanted)
    {
        double step = Math.Sign(wanted - _equaliser) / (SwitchSeconds * sampleRate);
        double start = _equaliser;
        bool moving = from.Bass != to.Bass || from.Mid != to.Mid || from.Treble != to.Treble;
        Span<Section> s = _sections.AsSpan(0, SplitSections);
        for (int i = 0; i < frames.Length; i++)
        {
            var input = Vector128.WidenLower(frames[i].ToVector128());
            var split = s[0].Next(input, _low);
            var low = s[1].Next(split.Low, _low).Low;
            var upper = s[2].Next(split.High, _low).High;
            split = s[3].Next(upper, _high);
            var mid = s[4].Next(split.Low, _high).Low;
            var high = s[5].Next(split.High, _high).High;
            // The second split turns the phase of the upper bands; the bass must turn with them.
            var turned = low - s[6].Next(low, _high).Band * (2 * Butterworth);
            double share = moving ? (double)i / frames.Length : 0;
            var output = turned * (from.Bass + (to.Bass - from.Bass) * share)
                + mid * (from.Mid + (to.Mid - from.Mid) * share)
                + high * (from.Treble + (to.Treble - from.Treble) * share);
            double amount = step == 0 ? start : Math.Clamp(start + step * i, 0, 1);
            frames[i] = Vector128.Narrow(input + (output - input) * amount, Vector128<double>.Zero).GetLower();
        }
        foreach (ref Section section in s) section.Settle();
        _equaliser = Math.Clamp(start + step * frames.Length, 0, 1);
    }

    private void Filter(Span<Vector64<float>> frames, int side, double from, double to)
    {
        // At the very middle the cut-off of the other side would be taken.
        double g = Math.Tan(Math.PI * CutOff(from == 0 ? side * 1e-9 : from) / sampleRate);
        double gEnd = from == to ? g : Math.Tan(Math.PI * CutOff(to == 0 ? side * 1e-9 : to) / sampleRate);
        double blend = Math.Min(1, Math.Abs(from) / BlendEnd), blendEnd = Math.Min(1, Math.Abs(to) / BlendEnd);
        var a = new Coefficients(g, FirstDamping);
        var b = new Coefficients(g, SecondDamping);
        Span<Section> s = _sections.AsSpan(SplitSections);
        for (int i = 0; i < frames.Length; i++)
        {
            double amount = blend;
            if (from != to)
            {
                double share = (double)i / frames.Length;
                double now = g + (gEnd - g) * share;
                a = new(now, FirstDamping);
                b = new(now, SecondDamping);
                amount = blend + (blendEnd - blend) * share;
            }
            var input = Vector128.WidenLower(frames[i].ToVector128());
            var first = s[0].Next(input, a);
            var second = s[1].Next(side < 0 ? first.Low : first.High, b);
            var output = side < 0 ? second.Low : second.High;
            frames[i] = Vector128.Narrow(input + (output - input) * amount, Vector128<double>.Zero).GetLower();
        }
        foreach (ref Section section in s) section.Settle();
    }
}
