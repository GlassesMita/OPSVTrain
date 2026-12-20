namespace OpenSV;

/// <summary>Subband analysis, conditioned noise prediction, and FIR synthesis.</summary>
internal sealed partial class Residual
{
    // This noise generator and seed are specific to the NHV residual branch.
    private sealed class Noise
    {
        private long state = 1;
        private float? spare;

        private float Uniform()
        {
            state = state * 48271 % 2147483647;
            return (state - 1) * (1f / 1073741824f) - 1f;
        }

        public float Next()
        {
            if (spare is float sample)
            {
                spare = null;
                return sample;
            }
            while (true)
            {
                float a = Uniform(), b = Uniform();
                float r = b * b + a * a;
                if (r > 1 || r == 0) continue;
                float scale = MathF.Sqrt(-2f * MathF.Log(r) / r);
                spare = b * scale;
                return a * scale;
            }
        }
    }

    private readonly float[][] analysis;
    private readonly float[][] synthesis;
    private readonly Network network;
    private readonly Network projection;
    private readonly bool gate;
    private readonly int factor;
    private int Bands => analysis.Length;

    public Residual(Model model, int hop)
    {
        float[][] Filters(int index)
        {
            var filters = model.Nodes[index].Children.Select(model.Vector).ToArray();
            Require(filters.Length != 0 && filters.All(x => x.Length == filters[0].Length &&
                x.Length >= 3 && x.Length % 2 == 1), "invalid FIR filters");
            return filters;
        }

        var root = model.Nodes[0];
        var c = root.Children;
        synthesis = Filters(c[9]);
        analysis = Filters(c[10]);
        Require(Bands == synthesis.Length && Bands >= 2 && hop % Bands == 0, "invalid subbands");
        factor = hop / Bands;
        network = Network.Load(model, c[11]);
        projection = Network.Load(model, c[12]);
        gate = root.Payload[13] != 0;
    }

    private Tensor Analyze(float[] excitation, int frames, int offset, Noise noise)
    {
        int bands = Bands, width = analysis[0].Length;
        int first = bands - 1 - (width / 2) % bands;
        int discard = bands / 2 - 1;
        var input = Tensor.Zeros(frames, bands * 2);
        for (int f = 0; f < frames; f++)
        {
            long start = first + ((long)f + offset + discard) * bands - (width - 1);
            int begin = (int)Math.Max(-start, 0);
            int end = (int)Math.Clamp(excitation.Length - start, 0, width);
            var row = input.Row(f);
            for (int b = 0; b < bands; b++)
            {
                float sum = 0;
                var weights = analysis[b];
                for (int k = begin; k < end; k++)
                    sum += weights[k] * excitation[(int)start + k];
                row[b] = sum;
                row[bands + b] = noise.Next();
            }
        }
        return input;
    }

    private Tensor Interpolate(Tensor features, int frames)
    {
        var condition = Tensor.Zeros(frames, features.Channels);
        float offset = factor % 2 == 0 ? 0.5f : 0;
        float scale = 1f / factor;
        int dest = 0;
        while (dest < factor / 2)
            features.Row(0).CopyTo(condition.Row(dest++));
        for (int f = 1; f < features.Frames; f++)
        {
            var a = features.Row(f - 1);
            var b = features.Row(f);
            for (int step = 0; step < factor; step++)
            {
                var row = condition.Row(dest++);
                for (int c = 0; c < row.Length; c++)
                    row[c] = (b[c] - a[c]) * (step + offset) * scale + a[c];
            }
        }
        while (dest < frames)
            features.Row(features.Frames - 1).CopyTo(condition.Row(dest++));
        return condition;
    }

    public float[] Render(Tensor features, float[] excitation)
    {
        int bands = Bands, frames = checked(features.Frames * factor);
        Require((long)frames * features.Channels <= 64 * 1024 * 1024, "residual tensor exceeds limit");
        var input = Analyze(excitation, frames, 0, new Noise());
        var condition = Interpolate(features, frames);
        var sub = projection.Run(network.Run(input, condition));
        Require(sub.Frames == frames && sub.Channels == bands, "subband shape mismatch");

        var output = new float[excitation.Length];
        Synthesize(input, sub, output, 0);
        return output;
    }

    private void Synthesize(Tensor input, Tensor sub, float[] output, int offset)
    {
        // Overlap-add directly into the final buffer. During the filter's initial
        // latency, several subband frames accumulate at sample zero.
        int bands = Bands;
        int width = synthesis[0].Length;
        int latency = (width - 1) / 2;
        for (int f = 0; f < sub.Frames; f++)
        {
            int start = Math.Max(0, (f + offset) * bands - latency);
            int count = Math.Min(width, output.Length - start);
            var row = sub.Row(f);
            var noise = input.Row(f)[bands..];
            for (int b = 0; b < bands; b++)
            {
                float amplitude = gate ? noise[b] / (1 + MathF.Exp(-row[b])) : row[b];
                var weights = synthesis[b];
                for (int k = 0; k < count; k++)
                    output[start + k] += weights[k] * amplitude;
            }
        }
    }
}
