namespace RynthV;

// RynthV vocal tension: the change of the LF source spectrum, normalized at the fundamental.
internal static class VoiceTension
{
    public static float[] LogRatio(float f0, float oldShape, float newShape, float nyquist, float[] frequencies)
    {
        if (!Positive(f0) || !Positive(oldShape) || !Positive(newShape) || !Positive(nyquist)
            || Array.Exists(frequencies, f => !float.IsFinite(f) || f < 0))
            throw new InvalidDataException("声带张力频谱参数无效。");

        int count = int.CreateSaturating(nyquist / f0);
        var result = new float[frequencies.Length];
        if (MathF.Abs(oldShape - newShape) <= 0.01f || count < 2) return result;
        if (count > 65536) throw new InvalidDataException("声带张力谐波数量过大，请检查音高。");

        var source = new Pulse(oldShape, f0);
        var target = new Pulse(newShape, f0);
        float oldReference = source.Magnitude(f0);
        float newReference = target.Magnitude(f0);
        if (!Positive(oldReference) || !Positive(newReference))
            throw new InvalidDataException("声带张力参考幅度无效。");

        Span<float> ratios = count <= 512 ? stackalloc float[count] : new float[count];
        ratios[0] = FastLog(1);
        float end = f0 * count;
        for (int i = 1; i < count; i++)
        {
            float multiple = i + 1;
            float frequency = i * (end - f0) / (count - 1) + f0;
            float before = source.Magnitude(frequency) / oldReference / multiple;
            float after = target.Magnitude(frequency) / newReference / multiple;
            float ratio = after / before;
            if (!Positive(ratio)) throw new InvalidDataException("声带张力谐波幅度无效。");
            ratios[i] = FastLog(ratio);
        }

        // The original interpolation grid starts at the harmonic count in Hz.
        float begin = count;
        float scale = count / (end - begin);
        for (int i = 0; i < result.Length; i++)
        {
            float position = (frequencies[i] - begin) * scale;
            if (frequencies[i] < begin) result[i] = ratios[0];
            else if (position + 1.01f >= count) result[i] = ratios[^1];
            else
            {
                int lower = Math.Max(0, (int)position);
                result[i] = (ratios[lower + 1] - ratios[lower]) * (position - lower) + ratios[lower];
            }
            if (!float.IsFinite(result[i])) throw new InvalidDataException("声带张力频谱包含非有限数。");
        }
        return result;
    }

    private static bool Positive(float value) => value > 0 && float.IsFinite(value);

    private readonly struct Pulse
    {
        private readonly float period, te, ta, wp, sinTe, cosTe, epsilon, alpha, e0, frequencyScale;

        public Pulse(float shape, float f0)
        {
            float ra, rk, rg;
            if (shape >= 2.7f)
            {
                float relativeEnd = 2f * (-0.4608295f / shape + 1f);
                rg = 5.96f / (7.96f - relativeEnd) + 0.0093552f;
                ra = 0.323f / shape;
                rk = rg * relativeEnd - 1.0428f;
            }
            else
            {
                ra = shape < 0.21f ? 1e-6f : shape * 0.048f - 0.01f;
                rk = shape * 0.118f + 0.224f;
                rg = rk * 0.25f / (shape * 0.11f / (rk * 1.2f + 0.5f) - ra);
            }

            float inputPeriod = 1f / f0;
            period = MathF.Max(inputPeriod, 0.00125f);
            frequencyScale = period / inputPeriod;
            float tp = period * (0.5f / rg);
            te = period * ((rk + 1f) * (0.5f / rg));
            ta = ra * period;
            if (!float.IsFinite(period) || !Positive(tp) || !(te > tp && te < period) || !Positive(ta))
                throw new InvalidDataException("声带张力脉冲时序无效。");

            // Preserve the source's float products and double transcendental functions.
            wp = MathF.PI / tp;
            float angle = te * wp;
            sinTe = (float)Math.Sin(angle);
            cosTe = (float)Math.Cos(angle);
            float delta = te - period;
            epsilon = SolveEpsilon(ta, delta);
            float decay = (float)Math.Exp(epsilon * delta);
            float integral = delta * decay / (ta * epsilon) + (1f - decay) / (epsilon * epsilon * ta);
            float a = integral * sinTe;
            float b = wp * wp * a - cosTe * wp;
            float twiceA = (integral + integral) * sinTe;
            alpha = (b + wp) / (te * wp - sinTe);
            for (int i = 0; i < 7; i++)
            {
                double exponential = Math.Exp(alpha * -te);
                float numerator = (float)(exponential * wp + b + (alpha * a + sinTe) * alpha);
                float denominator = (float)(exponential * angle - (alpha * twiceA + sinTe));
                alpha += numerator / denominator;
            }
            e0 = (float)(-1.0 / (sinTe * Math.Exp(alpha * te)));
            if (!float.IsFinite(wp) || !float.IsFinite(epsilon) || !float.IsFinite(alpha) || !float.IsFinite(e0))
                throw new InvalidDataException("声带张力脉冲系数无效。");
        }

        public float Magnitude(float frequency)
        {
            float omega = (float)(frequency * Math.Tau / frequencyScale);
            var z = new Complex(alpha, -omega);
            var square = z * z;
            var scale = new Complex(e0, 0) / new Complex(square.Real + wp * wp, square.Imaginary);
            var openShape = new Complex(alpha * sinTe - cosTe * wp, -omega * sinTe);
            var product = Complex.Polar(FastExp(alpha * te), -omega * te) * openShape;
            var open = scale * new Complex(wp + product.Real, product.Imaginary);

            float taEpsilon = ta * epsilon;
            float coefficient = (1f - taEpsilon) * epsilon;
            var returnScale = Complex.Polar(1f, -omega * te)
                / (new Complex(0, taEpsilon * omega) * new Complex(epsilon, omega));
            Complex returnShape;
            if (coefficient < 1f)
                returnShape = new Complex(0, -taEpsilon * omega);
            else
            {
                float angle = -omega * (period - te);
                returnShape = new Complex((1f - FastSin(angle + MathF.PI / 2)) * coefficient,
                    -FastSin(angle) * coefficient - taEpsilon * omega);
            }
            var returning = returnScale * returnShape;
            float real = open.Real + returning.Real;
            float imaginary = open.Imaginary + returning.Imaginary;
            return MathF.Sqrt(real * real + imaginary * imaginary);
        }
    }

    // Bracket the return-phase decay constant, falling back to bisection when
    // inverse interpolation would leave the bracket or make insufficient progress.
    private static float SolveEpsilon(float ta, float delta)
    {
        float Evaluate(float value) => (float)(1.0 - (value * ta + Math.Exp(value * delta)));
        float a = 1f, b = (float)(2.0 / (ta + 1e-9));
        float fa = Evaluate(a), fb = Evaluate(b);
        if (fa * fb >= 0) return b * 0.5f + 0.5f;
        if (MathF.Abs(fa) < MathF.Abs(fb)) (a, b, fa, fb) = (b, a, fb, fa);
        float c = a, fc = fa, d = c;
        bool bisected = true;
        for (int i = 0; i < 128; i++)
        {
            if (MathF.Abs(fb) <= 1e-8f || MathF.Abs(a - b) <= 1e-8f) return b;
            float s = fa != fc && fb != fc
                ? a * fb * fc / ((fa - fb) * (fa - fc))
                  + b * fa * fc / ((fb - fa) * (fb - fc))
                  + c * fa * fb / ((fc - fa) * (fc - fb))
                : (a - b) * fb / (fb - fa) + b;
            float width = bisected ? MathF.Abs(b - c) : MathF.Abs(c - d);
            bisected = s < (b + 3f * a) * 0.25f || s > b || MathF.Abs(s - b) >= width * 0.5f || width < 1e-8f;
            if (bisected)
            {
                s = (a + b) * 0.5f;
                if (s == a || s == b) return b;
            }
            float fs = Evaluate(s);
            d = c;
            c = b;
            fc = fb;
            if (fa * fs < 0) (b, fb) = (s, fs);
            else (a, fa) = (s, fs);
            if (MathF.Abs(fa) < MathF.Abs(fb)) (a, b, fa, fb) = (b, a, fb, fa);
        }
        throw new InvalidDataException("声带张力脉冲求解未收敛。");
    }

    private readonly record struct Complex(float Real, float Imaginary)
    {
        public static Complex Polar(float magnitude, float phase) =>
            new(magnitude * FastSin(phase + MathF.PI / 2), magnitude * FastSin(phase));

        public static Complex operator *(Complex a, Complex b) =>
            new(a.Real * b.Real - a.Imaginary * b.Imaginary, a.Real * b.Imaginary + a.Imaginary * b.Real);

        public static Complex operator /(Complex a, Complex b)
        {
            float norm = b.Real * b.Real + b.Imaginary * b.Imaginary;
            return new((a.Real * b.Real + a.Imaginary * b.Imaginary) / norm,
                (a.Imaginary * b.Real - a.Real * b.Imaginary) / norm);
        }
    }

    // The fitted approximations are part of the source response.
    private static float FastLog(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        float mantissa = BitConverter.UInt32BitsToSingle((bits & 0x007fffffu) | 0x3f000000u);
        float linear = mantissa * -1.4980303f + bits * 1.1920929e-7f - 124.22552f;
        return (-1.72588f / (mantissa + 0.35208872f) + linear) * 0.6931471805599453f;
    }

    private static float FastExp(float value)
    {
        float exponent = MathF.Max(value * 1.4426950408889634f, -126f);
        float fraction = exponent - MathF.Truncate(exponent) + (exponent < 0 ? 1f : 0f);
        float bits = (fraction * -1.4901291f + exponent + 121.274055f + 27.728024f / (4.8425255f - fraction))
            * 8388608f;
        return BitConverter.UInt32BitsToSingle(uint.CreateSaturating(bits));
    }

    private static float FastSin(float angle)
    {
        float half = angle < 0 ? -0.5f : 0.5f;
        float turns = MathF.Truncate(angle * 0.3183098861837907f * 0.5f);
        float reduced = (turns + half) * MathF.Tau - angle;
        float parabola = reduced * -0.40528473f * MathF.Abs(reduced) + reduced * 1.2732395f;
        float square = parabola * parabola;
        uint sign = BitConverter.SingleToUInt32Bits(reduced) & 0x80000000u;
        return ((BitConverter.UInt32BitsToSingle(sign ^ 0xbb533217u) * square
                 + BitConverter.UInt32BitsToSingle(sign | 0x3c77ce9au)) * square
                + BitConverter.UInt32BitsToSingle(sign | 0x3e5086d7u)) * square
            + parabola * 0.78444487f;
    }
}
