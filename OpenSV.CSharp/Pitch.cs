namespace OpenSV;

// Score-only pitch curves in natural log Hz, with one frame every 5 ms.
internal static class Pitch
{
    private const double Frame = 0.005;
    private static readonly double Cent = Math.Log(2) / 1200;
    private const int VibratoDelay = 40, VibratoFade = 40, VibratoMinNote = 50;
    private const double VibratoCents = 22, VibratoHz = 5.6, WanderCents = 9;
    private static readonly (double Amount, double Hz)[] Drift = [(4, 0.7), (3, 1.9), (2, 3.7)];
    private static readonly double[] GlideWindow = Hann(15);
    private static readonly double[] WanderWindow = Hann(21);

    private static double[] Hann(int size)
    {
        double[] window = new double[size];
        double total = 0;
        for (int i = 0; i < size; i++)
        {
            window[i] = 0.5 - 0.5 * Math.Cos(Math.Tau * (i + 1) / (size + 1));
            total += window[i];
        }
        for (int i = 0; i < size; i++)
            window[i] /= total;
        return window;
    }

    private static double[] Smooth(double[] values, double[] window)
    {
        int half = window.Length / 2;
        double[] smoothed = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            // Extend both endpoints to avoid lowering the pitch at phrase boundaries.
            for (int k = 0; k < window.Length; k++)
                smoothed[i] += window[k] * values[Math.Clamp(i + k - half, 0, values.Length - 1)];
        }
        return smoothed;
    }

    public static float[] Naturalize(float[] steps, uint seed, float[]? vibratoScale = null)
    {
        int frames = steps.Length;
        if (frames == 0)
            return [];
        double[] x = Array.ConvertAll(steps, v => (double)v);
        double[] contour = Smooth(x, GlideWindow);
        double[] envelope = new double[frames];
        int start = 0;
        for (int end = 1; end <= frames; end++)
        {
            if (end < frames && Math.Abs(x[end] - x[end - 1]) <= 1e-4)
                continue;
            if (end - start > VibratoMinNote)
            {
                for (int i = start + VibratoDelay; i < end; i++)
                    envelope[i] = Math.Min((double)(i - start - VibratoDelay) / VibratoFade, 1);
            }
            start = end;
        }
        envelope = Smooth(envelope, GlideWindow);

        Mt19937 rng = new(seed);
        double Uniform() => rng.NextU32() / 4294967296.0;
        double[] phases = Array.ConvertAll(Drift, _ => Uniform());
        double[] white = new double[frames];
        for (int i = 0; i < frames; i++)
        {
            double radius = Math.Sqrt(-2 * Math.Log(1 - Uniform()));
            white[i] = radius * Math.Cos(Math.Tau * Uniform());
        }
        double[] wander = Smooth(white, WanderWindow);

        float[] result = new float[frames];
        double vibratoPhase = 0;
        for (int f = 0; f < frames; f++)
        {
            double time = f * Frame;
            double rate = VibratoHz + 0.3 * Math.Sin(Math.Tau * 0.13 * time);
            vibratoPhase += rate * Frame;
            double vibrato = Math.Sin(Math.Tau * vibratoPhase) * envelope[f] * VibratoCents;
            if (vibratoScale != null) vibrato *= vibratoScale[f];
            double drift = 0;
            for (int k = 0; k < Drift.Length; k++)
                drift += Drift[k].Amount * Math.Sin(Math.Tau * (Drift[k].Hz * time + phases[k]));
            result[f] = (float)(contour[f] + (vibrato + drift + wander[f] * WanderCents) * Cent);
        }
        return result;
    }
}
