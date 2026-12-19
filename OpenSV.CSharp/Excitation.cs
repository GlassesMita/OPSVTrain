using System.Numerics;

namespace OpenSV;

/// <summary>Voiced excitation and its amplitude modulation, from OpenSV excitation.rs.</summary>
internal sealed class Excitation
{
    internal readonly record struct Source(float F0, bool Voiced, float Shape);
    private readonly record struct Knot(float Rd, float Closing, float Peak, float Ra, float LogDecay, float LogGrowth);
    private readonly record struct Parameters(double Closing, double Peak, double Ra, double Decay, double Growth);

    private static readonly Knot[] Knots = Enumerable.Range(0, 256).Select(MakeKnot).ToArray();
    private readonly int hop;
    private readonly double period;
    private readonly Fft fft;
    private readonly double[] window;

    public Excitation(int hop, double period, Fft fft)
    {
        this.hop = hop;
        this.period = period;
        this.fft = fft;
        window = new double[2 * hop];
        for (int i = 0; i < window.Length; i++)
            window[i] = 0.5 - 0.5 * Math.Cos(Math.Tau * i / window.Length);
    }

    // Tabulate Liljencrants–Fant glottal pulse parameters over the full shape range.
    private static Knot MakeKnot(int index)
    {
        double rd = 0.01 * Math.Pow(600, index / 255.0);
        double ra = rd < 0.21 ? 0.000001 : rd < 2.7 ? (4.8 * rd - 1) / 100 : 0.323 / rd;
        double rk, rg;
        if (index < 209)
        {
            rk = (22.4 + 11.8 * rd) / 100;
            rg = 0.25 * rk / (0.11 * rd / (0.5 + 1.2 * rk) - ra);
        }
        else
        {
            double oq = 1 - 1 / (2.17 * rd);
            rg = 0.0093552 + 5.96 / (7.92 - 2 * oq);
            rk = 2 * rg * oq - 0.9572;
        }
        double peak = 0.5 / rg;
        double closing = peak * (1 + rk);
        double tail = 1 - closing;
        double lo = 0, hi = 1 / ra;
        for (int i = 0; i < 80; i++)
        {
            double d = (lo + hi) / 2;
            if (-double.ExpM1(-tail * d) / d > ra) lo = d;
            else hi = d;
        }
        double decay = (lo + hi) / 2;
        double area = (-double.ExpM1(-tail * decay) - tail * decay * Math.Exp(-tail * decay))
            / (decay * decay * ra);
        double w = Math.PI / peak;
        var (s, c) = Math.SinCos(w * closing);
        double Residual(double g) => area * s * (g * g + w * w) + g * s - w * c + w * Math.Exp(-g * closing);

        lo = 0;
        hi = 1;
        while (Residual(hi) > 0) hi *= 2;
        for (int i = 0; i < 80; i++)
        {
            double g = (lo + hi) / 2;
            if (Residual(g) > 0) lo = g;
            else hi = g;
        }
        return new((float)rd, (float)closing, (float)peak, (float)ra,
            (float)Math.Log(decay / 0.005), (float)Math.Log((lo + hi) * 0.5 / 0.005));
    }

    private static Parameters Interpolate(float shape)
    {
        int lo = 0, hi = Knots.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Knots[mid].Rd <= shape) lo = mid + 1;
            else hi = mid;
        }
        var left = Knots[Math.Max(0, lo - 1)];
        var right = Knots[Math.Min(lo, Knots.Length - 1)];
        double t = left.Rd == right.Rd ? 0 : ((double)shape - left.Rd) / (right.Rd - left.Rd);
        double Mix(float a, float b) => a * (1 - t) + b * t;
        return new(Mix(left.Closing, right.Closing), Mix(left.Peak, right.Peak), Mix(left.Ra, right.Ra),
            Math.Exp(Mix(left.LogDecay, right.LogDecay)) * 0.005,
            Math.Exp(Mix(left.LogGrowth, right.LogGrowth)) * 0.005);
    }

    private static Complex Spectrum(Parameters p, int harmonic)
    {
        double w = Math.Tau * harmonic;
        double sw = Math.PI / p.Peak;
        var (sin, cos) = Math.SinCos(sw * p.Closing);
        var s = new Complex(p.Growth, -w);
        var rotation = Complex.FromPolarCoordinates(1, -w * p.Closing);
        var opening = -(rotation * (s * sin - sw * cos) + sw * Math.Exp(-p.Growth * p.Closing))
            / (sin * (s * s - sw * sw));
        var rate = new Complex(p.Decay, w);
        var returning = -rotation / rate;
        double endpoint = 1 - p.Decay * p.Ra;
        if (p.Decay * endpoint >= 0.005)
            returning += rotation * endpoint * (1 - Complex.FromPolarCoordinates(1, -w * (1 - p.Closing)))
                / (new Complex(0, w) * p.Ra * rate);
        return opening + returning;
    }

    private void AddWindow(float[] output, int frame, double[] signal, double gain)
    {
        int dest = (frame - 1) * hop;
        for (int i = frame == 0 ? hop : 0; i < signal.Length; i++)
            output[dest + i] = (float)(output[dest + i] + signal[i] * (gain * window[i]));
    }

    public (float[] Samples, double[] Phases) Periodic(Source[] frames, float gain)
    {
        var output = new float[checked(frames.Length * hop)];
        var phases = new double[frames.Length];
        AddPeriodic(frames, gain, output, phases, 0, frames.Length);
        return (output, phases);
    }

    public void AddPeriodic(Source[] frames, float gain, float[] output, double[] phases, int first, int end)
    {
        float rate = hop / (float)period;
        int len = window.Length, n = fft.Length;
        var chirp = new Complex[len];
        var a = new Complex32[n];
        var b = new Complex32[n];
        var signal = new double[len];
        double cycles = first == 0 ? 0 : phases[first - 1];
        for (int f = first; f < end; f++)
        {
            var frame = frames[f];
            double increment = frame.F0 * (float)period;
            cycles += increment;
            phases[f] = cycles;
            if (!frame.Voiced) continue;
            int count = (int)MathF.Min(len, 0.5f * rate / frame.F0);
            if (count == 0) continue;

            var p = Interpolate(frame.Shape);
            double scale = 0.1 * rate / ((double)frame.F0 * count * Spectrum(p, 2).Magnitude);
            double phase = Math.Tau * (cycles % 1 - increment);
            double reference = Spectrum(p, 1).Phase;
            double step = Math.PI * frame.F0 / rate;

            // Chirp convolution evaluates the harmonics at the frame's varying F0.
            Array.Clear(a);
            Array.Clear(b);
            for (int i = 0; i < len; i++)
            {
                chirp[i] = Complex.FromPolarCoordinates(1, step * ((double)i * i));
                b[i] = new((float)chirp[i].Real, -(float)chirp[i].Imaginary);
            }
            for (int h = 1; h <= count && h < len; h++)
            {
                var lf = Spectrum(p, h);
                var v = Complex.FromPolarCoordinates(lf.Magnitude, lf.Phase + h * (phase - reference)) * chirp[h];
                a[h] = new((float)v.Real, (float)v.Imaginary);
                b[n - h] = b[h];
            }
            fft.Forward(a);
            fft.Forward(b);
            for (int i = 0; i < n; i++) a[i] *= b[i];
            fft.Inverse(a);
            for (int i = 0; i < len; i++)
                signal[i] = (a[i].Re / n * chirp[i].Real - a[i].Im / n * chirp[i].Imaginary) * scale;
            AddWindow(output, f, signal, gain);
        }
    }

    public float[] Modulation(Source[] frames, double[] phases, float[] ratios, float[] parameters)
    {
        var output = new float[checked(frames.Length * hop)];
        AddModulation(frames, phases, ratios, parameters, output, 0, frames.Length);
        return output;
    }

    public void AddModulation(Source[] frames, double[] phases, float[] ratios, float[] parameters,
        float[] output, int first, int end)
    {
        var signal = new double[window.Length];
        for (int f = first; f < end; f++)
        {
            Array.Clear(signal);
            for (int r = 0; r < ratios.Length; r++)
            {
                int offset = (f - first) * 2 * ratios.Length + r;
                double amplitude = Math.Exp(parameters[offset]);
                double angular = Math.Tau * ratios[r];
                double phase = angular * (float)phases[f] + parameters[offset + ratios.Length];
                double step = angular * frames[f].F0 * period / hop;
                for (int i = 0; i < signal.Length; i++)
                    signal[i] += amplitude * Math.Cos(phase + (i - hop) * step);
            }
            AddWindow(output, f, signal, 1);
        }
    }
}
