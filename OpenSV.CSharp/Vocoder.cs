namespace OpenSV;

/// <summary>OpenSV neural harmonic vocoder for 72-channel acoustic features.</summary>
internal sealed partial class Vocoder
{
    private sealed record Band(int First, int Width, int FadeIn, int FadeOut, Network Network);

    public int SampleRate { get; }
    private readonly int hop;
    private readonly float gain;
    private readonly float bias;
    private readonly bool forceVoiced;
    private readonly Normalizer normalizer;
    private readonly Network shape;
    private readonly Network condition;
    private readonly Network modulation;
    private readonly float[] ratios;
    private readonly Band[] bands;
    private readonly int bins;
    private readonly Fft fft;
    private readonly float[] window;
    private readonly Excitation excitation;
    private readonly Residual residual;

    public static Vocoder Load(Model model) => new(model);

    private Vocoder(Model model)
    {
        var root = model.Nodes[0];
        var c = root.Children;
        var p = root.Payload;
        Require(c.Length == 13 && p.Length == 18 && p[12] == 1, "unsupported vocoder root");
        var config = model.Nodes[c[0]];
        var cp = config.Payload;
        Require((config.Kind, cp.Length) is ("_vocfv1", 48) or ("_vocfv2", 52),
            "unsupported vocoder configuration");
        Require(Model.U32At(cp, 0) == 72 && config.Children.Length >= 4, "invalid vocoder features");
        var rate = Model.U32At(cp, 8);
        double period = Model.F32At(cp, 12);
        double stride = Math.Round(rate * period, MidpointRounding.AwayFromZero);
        Require(rate is > 0 and <= int.MaxValue && stride is >= 8 and <= 65536, "invalid vocoder timing");
        SampleRate = (int)rate;
        hop = (int)stride;
        for (int i = 6; i <= 8; i++)
        {
            var payload = model.Nodes[c[i]].Payload;
            Require(payload.Length == 13 && Model.U32At(payload, 0) == 2, "unsupported filter");
        }

        gain = MathF.Exp(Model.F32At(p, 4));
        bias = Model.F32At(p, 14);
        forceVoiced = cp.Length == 52 && Model.U32At(cp, 48) != 0;
        normalizer = Normalizer.Load(model, config.Children[0]);
        shape = Network.Load(model, c[1]);
        condition = Network.Load(model, c[2]);
        bands = LoadBands(model, c[3]);
        bins = bands.Max(b => b.First + b.Width);
        ratios = model.Vector(c[4]);
        modulation = Network.Load(model, c[5]);
        residual = new Residual(model, hop);

        // Both linear convolutions need at least 4 * hop - 1 points.
        fft = new Fft(4 * hop - 1);
        Require(bins >= 4 && bins % 2 == 0 && bins <= fft.Length, "invalid spectrum width");
        excitation = new Excitation(hop, period, fft);
        window = new float[2 * hop];
        for (int i = 0; i < window.Length; i++)
            window[i] = 0.5f - 0.5f * MathF.Cos(i * MathF.Tau / window.Length);
    }

    private static Band[] LoadBands(Model model, int index)
    {
        var heads = model.Nodes[index];
        var hp = heads.Payload;
        uint count = Model.U32At(hp, 4);
        Require(Model.U32At(hp, 0) == 3 && count > 0 && hp.Length == 8 + 16L * count &&
            heads.Children.Length == 1, "invalid spectral heads");
        var group = model.Nodes[heads.Children[0]].Children;
        Require(group.Length == count, "spectral band count mismatch");
        var result = new Band[group.Length];
        for (int i = 0; i < group.Length; i++)
        {
            int at = 8 + i * 16;
            uint first = Model.U32At(hp, at);
            uint end = Model.U32At(hp, at + 4);
            uint fadeIn = Model.U32At(hp, at + 8);
            uint fadeOut = Model.U32At(hp, at + 12);
            Require(end > first && end <= 65536 && fadeIn != 1 && fadeOut != 1 &&
                (long)fadeIn + fadeOut <= end - first, "invalid spectral band");
            result[i] = new((int)first, (int)(end - first), (int)fadeIn, (int)fadeOut,
                Network.Load(model, group[i]));
        }
        return result;
    }

    private Tensor[] Spectra(Tensor conditioning, int frames)
        => CombineBands(frames, i => bands[i].Network.Run(conditioning));

    private Tensor[] CombineBands(int frames, Func<int, Tensor> read)
    {
        Tensor[] spectra = [Tensor.Zeros(frames, bins), Tensor.Zeros(frames, bins), Tensor.Zeros(frames, bins)];
        for (int index = 0; index < bands.Length; index++)
        {
            var band = bands[index];
            var y = read(index);
            Require(y.Frames == frames && y.Channels == 3 * band.Width, "spectral output mismatch");
            for (int f = 0; f < frames; f++)
            {
                for (int s = 0; s < spectra.Length; s++)
                {
                    var src = y.Row(f).Slice(s * band.Width, band.Width);
                    var dest = spectra[s].Row(f).Slice(band.First, band.Width);
                    for (int b = 0; b < band.Width; b++)
                    {
                        float v = src[b];
                        if (b < band.FadeIn)
                            v = v * b / (band.FadeIn - 1);
                        else if (b >= band.Width - band.FadeOut)
                            v = v * (band.Width - 1 - b) / (band.FadeOut - 1);
                        dest[b] += v;
                    }
                }
            }
        }
        return spectra;
    }

    internal delegate void ResponseFilter(int frame, Excitation.Source source, bool noise, Span<Complex32> response);

    private Tensor Normalize(Tensor input)
    {
        input.Validate();
        int frames = input.Frames;
        Require(frames is > 0 and <= 32768 && input.Channels == 72, "invalid acoustic input");
        Require((long)frames * Math.Max(hop, bins) <= 64 * 1024 * 1024, "vocoder buffer exceeds limit");
        var values = (float[])input.Data.Clone();
        for (int i = 0; i < values.Length; i += 72)
        {
            Require(values[i + 1] > 0, "F0 must be positive");
            values[i + 1] = MathF.Log(values[i + 1]);
            if (forceVoiced) values[i] = 1;
        }
        return normalizer.Normalize(new Tensor(frames, 72, values), true);
    }

    private void Describe(Tensor input, Tensor shapeValues, Excitation.Source[] sources, int first)
    {
        Require(shapeValues.Frames == input.Frames && shapeValues.Channels == 1, "invalid shape output");
        for (int f = 0; f < input.Frames; f++)
        {
            var row = input.Row(f);
            sources[first + f] = new(row[1], forceVoiced || row[0] >= 0.5f,
                2.9f / (MathF.Exp(-shapeValues.Data[f]) + 1f) + 0.1f);
        }
    }

    public float[] Render(Tensor input, ResponseFilter? response = null)
    {
        var x = Normalize(input);
        int frames = x.Frames;
        var sources = new Excitation.Source[frames];
        Describe(input, shape.Run(x), sources, 0);
        var conditioning = condition.Run(x);
        var spectra = Spectra(conditioning, frames);
        var parameters = modulation.Run(conditioning);
        Require(parameters.Frames == frames && parameters.Channels == 2 * ratios.Length,
            "modulation shape mismatch");
        var (source, phases) = excitation.Periodic(sources, gain);
        var modulated = excitation.Modulation(sources, phases, ratios, parameters.Data);
        for (int i = 0; i < source.Length; i++)
            modulated[i] = source[i] * (modulated[i] + bias);

        var output = Filter(spectra[0], source, sources, false, response);
        var noise = Filter(spectra[1], residual.Render(x, source), sources, true, response);
        var modulationSamples = Filter(spectra[2], modulated, sources, false, response);
        for (int i = 0; i < output.Length; i++)
        {
            output[i] = output[i] + noise[i] + modulationSamples[i];
            Require(float.IsFinite(output[i]), "nonfinite audio output");
        }
        return output;
    }

    private float[] Filter(Tensor features, float[] source, Excitation.Source[] sources,
        bool noise, ResponseFilter? response)
    {
        var output = new float[source.Length];
        AddFilter(features, source, sources, noise, response, output, 0);
        return output;
    }

    private void AddFilter(Tensor features, float[] source, Excitation.Source[] sources,
        bool noise, ResponseFilter? response, float[] output, int first)
    {
        int n = fft.Length, half = features.Channels / 2;
        var spectrum = new Complex32[n];
        var signal = new Complex32[n];
        for (int f = first; f < first + features.Frames; f++)
        {
            var values = features.Row(f - first);
            Array.Clear(spectrum);
            Array.Clear(signal);
            for (int i = 0; i <= half; i++)
                spectrum[i] = new(10f * values[i] / (i + 1), 0);
            for (int i = 1; i < half; i++)
                spectrum[n - half + i] = new(10f * values[half + i] / (half + 1 - i), 0);
            fft.Forward(spectrum);
            int center = f * hop;
            for (int i = f == 0 ? hop : 0; i < window.Length; i++)
                signal[n / 2 - hop + i] = new(source[center + i - hop] * window[i], 0);
            fft.Forward(signal);

            // Exponentiate the complex log response, then restore Hermitian symmetry.
            for (int i = 0; i <= n / 2; i++)
            {
                float magnitude = MathF.Exp(spectrum[i].Re);
                var (sin, cos) = MathF.SinCos(spectrum[i].Im);
                spectrum[i] = new Complex32(magnitude * cos, magnitude * sin);
            }
            response?.Invoke(f, sources[f], noise, spectrum.AsSpan(0, n / 2 + 1));
            for (int i = 0; i <= n / 2; i++) signal[i] *= spectrum[i];
            signal[0] = new(signal[0].Re, 0);
            signal[n / 2] = new(signal[n / 2].Re, 0);
            for (int i = 1; i < n / 2; i++)
                signal[n - i] = signal[i].Conjugate();
            fft.Inverse(signal);

            int start = center - n / 2;
            int end = Math.Min(n, output.Length - start);
            for (int i = Math.Max(0, -start); i < end; i++)
            {
                float edge = i < 16 ? (i + 1) / 16f : i >= n - 16 ? (n - 1 - i) / 16f : 1f;
                output[start + i] += signal[i].Re / n * edge;
            }
        }
    }
}
