using System.Runtime.InteropServices;
using SidMixMe.Audio;

internal static class EffectChecks511
{
    private const int Rate = Player.SampleRate;

    internal static void Run(Action<string, bool> check)
    {
        var random = new Random(511);
        var actual = new ClipEffects(Rate);
        var reference = new Scalar();
        var current = new EffectSettings(1, 1, 1, 0);
        bool equal = true;
        for (int block = 0; block < 240; block++)
        {
            // Different samples on each side, short tails and long stationary
            // passages, both sides of the filter and switching the EQ in flight.
            int count = block % 9 == 0 ? 13 : 64;
            var target = (block / 48) switch
            {
                0 => new EffectSettings(0.35, 1.15, 0.8, -0.22),
                1 => new EffectSettings(1.2, 0.8, 1, 0.65),
                2 => new EffectSettings(1, 1, 1, 0),
                3 => new EffectSettings(1, 0.25, 1.3, -0.015),
                _ => new EffectSettings(0.6, 1, 1.1, 0.026)
            };
            bool eq = block is < 75 or >= 132;
            var next = current.Toward(target, (double)count / Rate);
            var samples = new float[count * 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = random.NextSingle() - 0.5f;
            float[] expected = [.. samples];
            reference.Process(expected, current, next, eq);
            actual.Process(samples, current, next, eq);
            equal &= MemoryMarshal.AsBytes(samples.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(expected.AsSpan()));
            current = next;
            if (block % 17 != 0) continue;
            using var state = new MemoryStream();
            using var writer = new BinaryWriter(state);
            actual.SaveState(writer);
            state.Position = 0;
            actual = new ClipEffects(Rate);
            using var reader = new BinaryReader(state);
            actual.LoadState(reader);
        }
        check("stereo EQ and filter sweeps remain bit-identical to independent scalar channels across checkpoints", equal);
    }

    // Scalar equations from the original per-channel filter. Do not share
    // coefficients or state with the optimized implementation under test.
    private sealed class Scalar
    {
        private const double Damping = 1.4142135623730951;
        private readonly double _low = Math.Tan(Math.PI * 250 / Rate), _high = Math.Tan(Math.PI * 2500 / Rate);
        private readonly double[] _a = new double[18], _b = new double[18];
        private double _eq = -1;
        private int _side;

        private (double Low, double Band, double High) Next(int n, double input, double g, double damping = Damping)
        {
            double a1 = 1 / (1 + g * (g + damping)), a2 = g * a1, a3 = g * a2;
            double rest = input - _b[n];
            double band = a1 * _a[n] + a2 * rest, low = _b[n] + a2 * _a[n] + a3 * rest;
            (_a[n], _b[n]) = (2 * band - _a[n], 2 * low - _b[n]);
            return (low, band, input - damping * band - low);
        }

        public void Process(float[] stereo, EffectSettings from, EffectSettings to, bool eq)
        {
            double wanted = eq ? 1 : 0;
            if (_eq < 0) _eq = wanted;
            double step = Math.Sign(wanted - _eq) / (0.02 * Rate);
            int side = Math.Sign(from.Filter != 0 ? from.Filter : to.Filter);
            double G(double f) => Math.Tan(Math.PI * ClipEffects.CutOff(f == 0 ? side * 1e-9 : f) / Rate);
            double g = G(from.Filter), end = G(to.Filter);
            double blend = Math.Min(1, Math.Abs(from.Filter) / 0.04), final = Math.Min(1, Math.Abs(to.Filter) / 0.04);
            int count = stereo.Length / 2;
            for (int channel = 0; channel < 2; channel++)
            {
                int k = channel * 9;
                if (side != 0 && side != _side) _a[k + 7] = _a[k + 8] = _b[k + 7] = _b[k + 8] = 0;
                for (int i = 0; i < count; i++)
                {
                    double share = (double)i / count, value = stereo[2 * i + channel];
                    if (_eq > 0 || eq)
                    {
                        var split = Next(k, value, _low);
                        double low = Next(k + 1, split.Low, _low).Low;
                        double upper = Next(k + 2, split.High, _low).High;
                        split = Next(k + 3, upper, _high);
                        double mid = Next(k + 4, split.Low, _high).Low;
                        double high = Next(k + 5, split.High, _high).High;
                        double turned = low - 2 * Damping * Next(k + 6, low, _high).Band;
                        double output = turned * (from.Bass + (to.Bass - from.Bass) * share)
                            + mid * (from.Mid + (to.Mid - from.Mid) * share)
                            + high * (from.Treble + (to.Treble - from.Treble) * share);
                        value = (float)(value + (output - value) * Math.Clamp(_eq + step * i, 0, 1));
                    }
                    if (side != 0)
                    {
                        double now = g + (end - g) * share;
                        var first = Next(k + 7, value, now, 1.8477590650225735);
                        var second = Next(k + 8, side < 0 ? first.Low : first.High, now, 0.6);
                        double output = side < 0 ? second.Low : second.High;
                        value += (output - value) * (blend + (final - blend) * share);
                    }
                    stereo[2 * i + channel] = (float)value;
                }
            }
            if (side != 0) _side = side;
            _eq = Math.Clamp(_eq + step * count, 0, 1);
            for (int j = 0; j < _a.Length; j++)
            {
                if (Math.Abs(_a[j]) < 1e-15) _a[j] = 0;
                if (Math.Abs(_b[j]) < 1e-15) _b[j] = 0;
            }
        }
    }
}
