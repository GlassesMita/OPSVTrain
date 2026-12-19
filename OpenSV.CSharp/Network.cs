using System.Numerics;
using System.Runtime.InteropServices;
using static OpenSV.Model;

namespace OpenSV;

internal abstract class Network
{
    public static Network Load(Model model, int index)
    {
        Require((uint)index < model.Nodes.Length, "network root out of range");
        Node n = model.Nodes[index];
        byte[] p = n.Payload;
        int[] c = n.Children;
        switch (n.Kind)
        {
            case "modm0":
                return new Sequence(c.Select(i => Load(model, i)).ToArray());
            case "modl0" or "modl1":
                return LoadLinear(model, n);
            case "modl3":
                return LoadGru(model, n);
            case "modl6":
                Require(p.Length == 0 && c.Length == 2 && c.All(i => model.Nodes[i].Kind == "modl3"),
                    "invalid BiGRU");
                return new BiGru(LoadGru(model, model.Nodes[c[0]]), LoadGru(model, model.Nodes[c[1]]));
            case "_gnc1v0" or "_ncwnv0":
                return LoadConditional(model, n);
            case "moda0" or "moda1" or "moda2" or "moda3" or "moda4" or "moda5" or "moda7":
                Require(c.Length == 0, "activation children unexpected");
                bool withAlpha = n.Kind is "moda3" or "moda4";
                Require(p.Length == (withAlpha ? 4 : 0), "activation payload");
                return new Activation(n.Kind, withAlpha ? F32At(p, 0) : 0);
            default:
                throw new InvalidDataException($"unsupported operator {n.Kind} at node {index}");
        }
    }

    public Tensor Run(Tensor x, Tensor? condition = null)
    {
        x.Validate();
        Tensor y = Forward(x, condition);
        y.Validate();
        return y;
    }

    protected abstract Tensor Forward(Tensor x, Tensor? condition);
    // Pointwise operations have no state or lookahead. Other operators connect
    // their own delayed inputs, with one state per phrase (never per model).
    public virtual FrameStream Connect(FrameStream x, FrameStream? condition = null) =>
        x.Map(rows => Forward(rows, null));

    private static FrameStream Sum(FrameStream a, FrameStream b) => a.Zip(b, (x, y) =>
    {
        var result = new Tensor(x.Frames, x.Channels, (float[])x.Data.Clone());
        Add(result, y, "stream residual shape mismatch");
        return result;
    });
    private static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-x));

    // Pack columns once so each multiply-add can operate on several output
    // channels at a time without changing the order of the float accumulations.
    private sealed class Packed
    {
        public int Rows { get; }
        public int Cols { get; }
        private readonly float[] data;

        public Packed(Matrix matrix)
        {
            Rows = matrix.Rows;
            Cols = matrix.Cols;
            data = new float[matrix.Data.Length];
            for (int c = 0; c < Cols; c++)
            for (int r = 0; r < Rows; r++)
                data[c * Rows + r] = matrix.Data[r * Cols + c];
        }

        public void Add(ReadOnlySpan<float> x, Span<float> y)
        {
            var outputs = MemoryMarshal.Cast<float, Vector<float>>(y);
            int tail = outputs.Length * Vector<float>.Count;
            for (int column = 0; column < x.Length; column++)
            {
                float v = x[column];
                var weights = data.AsSpan(column * Rows, Rows);
                var blocks = MemoryMarshal.Cast<float, Vector<float>>(weights);
                var factor = new Vector<float>(v);
                for (int i = 0; i < outputs.Length; i++)
                    outputs[i] += blocks[i] * factor;
                for (int i = tail; i < y.Length; i++)
                    y[i] += weights[i] * v;
            }
        }
    }

    private sealed class Sequence(Network[] parts) : Network
    {
        public override FrameStream Connect(FrameStream x, FrameStream? condition = null)
        {
            foreach (var part in parts) x = part.Connect(x, condition);
            return x;
        }

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            if (parts.Length == 0)
                return new Tensor(x.Frames, x.Channels, (float[])x.Data.Clone());
            foreach (var part in parts)
                x = part.Run(x, condition);
            return x;
        }
    }

    private static Linear LoadLinear(Model model, Node n)
    {
        byte[] p = n.Payload;
        uint kernel = 1, stride = 1, padding = 0, dilation = 1;
        if (n.Kind == "modl1")
        {
            Require(p.Length == 20 && U32At(p, 16) == 1, "unsupported convolution");
            kernel = U32At(p, 0);
            stride = U32At(p, 4);
            padding = U32At(p, 8);
            dilation = U32At(p, 12);
            Require(kernel > 0 && stride > 0 && dilation > 0 && padding < 1_000_000,
                "invalid convolution dimensions");
        }
        else Require(p.Length == 0, "dense payload unexpected");
        var kernels = new List<Packed>();
        float[] bias = [];
        foreach (int child in n.Children)
        {
            if (model.Nodes[child].Kind == "prim1")
            {
                Require(bias.Length == 0, "duplicate bias");
                bias = model.Vector(child);
            }
            else kernels.Add(new Packed(model.Matrix(child)));
        }
        Require(kernels.Count == kernel && kernels.All(m => m.Rows == kernels[0].Rows && m.Cols == kernels[0].Cols),
            "kernel count/shape mismatch");
        if (bias.Length == 0)
            bias = new float[kernels[0].Rows];
        Require(bias.Length == kernels[0].Rows, "bias size mismatch");
        return new Linear(kernels.ToArray(), bias, stride, padding, dilation);
    }

    private sealed class Linear(Packed[] kernels, float[] bias, long stride, long padding, long dilation) : Network
    {
        public override FrameStream Connect(FrameStream x, FrameStream? condition = null)
        {
            if (kernels.Length == 1 && stride == 1 && padding == 0) return base.Connect(x);
            long span = dilation * (kernels.Length - 1);
            Require(stride == 1 && span == 2 * padding, "streaming requires length-preserving convolutions");
            var input = x.Read();
            Tensor? history = null;
            return new FrameStream(x.Length, (first, end) =>
            {
                int right = (int)Math.Min(x.Length, end + padding);
                int left = (int)Math.Max(0, first - padding);
                if (input.Position < right)
                {
                    var fresh = input.Take(right);
                    if (history == null) history = fresh;
                    else
                    {
                        var joined = Tensor.Zeros(history.Frames + fresh.Frames, fresh.Channels);
                        history.Data.CopyTo(joined.Data, 0);
                        fresh.Data.CopyTo(joined.Data, history.Data.Length);
                        history = joined;
                    }
                }
                Require(history != null && history.Frames == right - left, "invalid convolution history");
                var y = Evaluate(history, end - first, first - left);
                int keep = (int)Math.Max(0, end - padding) - left;
                history = end == x.Length ? null : FrameStream.Slice(history, keep, history.Frames);
                return y;
            });
        }

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            long extent = dilation * (kernels.Length - 1) + 1;
            long available = x.Frames + 2 * padding - extent;
            long frames = available < 0 ? 0 : available / stride + 1;
            Require(frames * bias.Length <= 128 * 1024 * 1024, "convolution output limit");
            return Evaluate(x, (int)frames, 0);
        }

        private Tensor Evaluate(Tensor x, int frames, int offset)
        {
            Require(x.Channels == kernels[0].Cols, "linear input channels mismatch");
            var y = Tensor.Zeros(frames, bias.Length);
            for (int f = 0; f < y.Frames; f++)
            {
                Span<float> output = y.Row(f);
                for (int k = 0; k < kernels.Length; k++)
                {
                    long pos = offset + f * stride + k * dilation - padding;
                    if (pos >= 0 && pos < x.Frames)
                        kernels[k].Add(x.Row((int)pos), output);
                }
                for (int i = 0; i < output.Length; i++)
                    output[i] += bias[i];
            }
            return y;
        }
    }

    private static Gru LoadGru(Model model, Node n)
    {
        Require(n.Payload.Length == 0 && n.Children.Length == 12, "unsupported GRU");
        var weights = new Packed[6];
        var biases = new float[6][];
        for (int i = 0; i < 6; i++)
        {
            weights[i] = new Packed(model.Matrix(n.Children[i * 2]));
            biases[i] = model.Vector(n.Children[i * 2 + 1]);
            int hidden = weights[0].Rows;
            Require(weights[i].Rows == hidden && weights[i].Cols == (i < 3 ? weights[0].Cols : hidden)
                && biases[i].Length == hidden, "GRU shape mismatch");
        }
        return new Gru(weights, biases);
    }

    private sealed class Gru(Packed[] weights, float[][] biases) : Network
    {
        protected override Tensor Forward(Tensor x, Tensor? condition) => Recur(x, false);

        public override FrameStream Connect(FrameStream x, FrameStream? condition = null)
        {
            var state = new float[weights[0].Rows];
            return x.Map(rows => Recur(rows, false, state));
        }

        public Tensor Recur(Tensor x, bool reverse, float[]? state = null)
        {
            Require(x.Channels == weights[0].Cols, "GRU input channels mismatch");
            int hidden = weights[0].Rows;
            state ??= new float[hidden];
            var output = Tensor.Zeros(x.Frames, hidden);
            float[][] q = new float[6][];
            for (int i = 0; i < q.Length; i++)
                q[i] = new float[hidden];
            for (int t = 0; t < x.Frames; t++)
            {
                int f = reverse ? x.Frames - 1 - t : t;
                for (int i = 0; i < 6; i++)
                {
                    Array.Clear(q[i]);
                    weights[i].Add(i < 3 ? x.Row(f) : state, q[i]);
                }
                for (int h = 0; h < hidden; h++)
                {
                    float reset = Sigmoid(biases[0][h] + biases[3][h] + q[0][h] + q[3][h]);
                    float update = Sigmoid(biases[1][h] + biases[4][h] + q[1][h] + q[4][h]);
                    float candidate = MathF.Tanh(reset * (biases[5][h] + q[5][h]) + q[2][h] + biases[2][h]);
                    state[h] = update * state[h] + (1f - update) * candidate;
                }
                state.CopyTo(output.Row(f));
            }
            return output;
        }
    }

    private sealed class BiGru(Gru forward, Gru backward) : Network
    {
        public override FrameStream Connect(FrameStream x, FrameStream? condition = null)
        {
            // A reverse recurrence requires its complete right context.
            var input = x.Read();
            Tensor? full = null;
            return new(x.Length, (start, end) =>
                FrameStream.Slice(full ??= Run(input.Take(x.Length)), start, end));
        }

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            Tensor a = forward.Recur(x, false), b = backward.Recur(x, true);
            var y = Tensor.Zeros(x.Frames, a.Channels + b.Channels);
            for (int f = 0; f < x.Frames; f++)
            {
                a.Row(f).CopyTo(y.Row(f));
                b.Row(f).CopyTo(y.Row(f)[a.Channels..]);
            }
            return y;
        }
    }

    private sealed record Stage(Network Gate, Network Skip, Network Residual);

    private static Network LoadConditional(Model model, Node n)
    {
        byte[] p = n.Payload;
        int[] c = n.Children;
        Require(p.Length == 12, "invalid conditional network");
        int input = (int)U32At(p, 0), hidden = (int)U32At(p, 4), condition = (int)U32At(p, 8);
        Require(input > 0 && hidden > 0 && condition >= 0, "invalid channels");
        if (n.Kind == "_gnc1v0")
        {
            Require(c.Length == (condition > 0 ? 2 : 1), "gate child count");
            return new Gate(input, hidden, condition, Load(model, c[0]), condition > 0 ? Load(model, c[1]) : null);
        }
        Require(c.Length == (condition > 0 ? 4 : 3), "residual child count");
        var groups = c.Take(3).Select(i => model.Nodes[i]).ToArray();
        int count = groups[0].Children.Length;
        Require(count > 0 && groups.All(g => g.Kind == "cmpg1" && g.Children.Length == count),
            "invalid residual groups");
        var stages = new Stage[count];
        for (int i = 0; i < count; i++)
            stages[i] = new Stage(Load(model, groups[0].Children[i]), Load(model, groups[1].Children[i]),
                Load(model, groups[2].Children[i]));
        return new Residual(input, hidden, condition, stages, condition > 0 ? Load(model, c[3]) : null);
    }

    private static Tensor Project(Network projection, Tensor? condition, int channels)
    {
        Require(condition != null, "condition required");
        Require(condition.Channels == channels, "condition channels mismatch");
        return projection.Run(condition);
    }

    private static void Add(Tensor a, Tensor b, string message)
    {
        Require(a.Frames == b.Frames && a.Channels == b.Channels, message);
        for (int i = 0; i < a.Data.Length; i++)
            a.Data[i] += b.Data[i];
    }

    private sealed class Gate(int input, int hidden, int channels, Network layer, Network? projection) : Network
    {
        public override FrameStream Connect(FrameStream x, FrameStream? condition = null)
        {
            var raw = layer.Connect(x);
            if (projection != null)
                raw = Sum(raw, projection.Connect(condition ?? throw new InvalidDataException("condition required")));
            return raw.Map(Activate);
        }

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            Require(x.Channels == input, "gate channels mismatch");
            Tensor raw = layer.Run(x);
            Require(raw.Channels == hidden * 2L, "gate output mismatch");
            if (projection != null)
                Add(raw, Project(projection, condition, channels), "condition shape mismatch");
            return Activate(raw);
        }

        private Tensor Activate(Tensor raw)
        {
            Require(raw.Channels == hidden * 2L, "gate output mismatch");
            var y = Tensor.Zeros(raw.Frames, hidden);
            for (int f = 0; f < raw.Frames; f++)
            {
                var row = raw.Row(f);
                var output = y.Row(f);
                for (int h = 0; h < hidden; h++)
                    output[h] = MathF.Tanh(row[h]) * Sigmoid(row[hidden + h]);
            }
            return y;
        }
    }

    private sealed class Residual(int input, int hidden, int channels, Stage[] stages, Network? projection) : Network
    {
        public override FrameStream Connect(FrameStream x, FrameStream? condition = null)
        {
            FrameStream y = projection == null
                ? new(x.Length, (first, end) => Tensor.Zeros(end - first, hidden))
                : projection.Connect(condition ?? throw new InvalidDataException("condition required"));
            for (int i = 0; i < stages.Length; i++)
            {
                var stage = stages[i];
                var gated = stage.Gate.Connect(x, condition);
                y = Sum(y, stage.Skip.Connect(gated));
                if (i + 1 < stages.Length) x = Sum(gated, stage.Residual.Connect(x));
            }
            return y;
        }

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            Require(x.Channels == input, "residual input channels mismatch");
            Tensor y = projection != null ? Project(projection, condition, channels) : Tensor.Zeros(x.Frames, hidden);
            foreach (var stage in stages)
            {
                Tensor gated = stage.Gate.Run(x, condition);
                Tensor r = stage.Residual.Run(x);
                Tensor s = stage.Skip.Run(gated);
                Require(gated.Frames == y.Frames && gated.Channels == y.Channels, "residual branch mismatch");
                Add(y, s, "residual branch mismatch");
                Add(gated, r, "residual branch mismatch");
                x = gated;
            }
            return y;
        }
    }

    private sealed class Activation(string kind, float alpha) : Network
    {
        // Single.ExpM1 subtracts 1 in single precision on .NET 10, rounding
        // small activations to zero. Retain the linear limit near the origin.
        private static float ExpMinusOne(float v) =>
            MathF.Abs(v) < 1e-7f ? v : (float)double.ExpM1(v);

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            var y = Tensor.Zeros(x.Frames, x.Channels);
            for (int i = 0; i < y.Data.Length; i++)
            {
                float v = x.Data[i];
                y.Data[i] = kind switch
                {
                    "moda0" => MathF.Max(v, 0),
                    "moda1" => MathF.Tanh(v),
                    "moda2" => Sigmoid(v),
                    "moda3" => v > 0 ? v : alpha * v,
                    "moda4" => MathF.Max(v, 0) + MathF.Min(alpha * ExpMinusOne(v), 0),
                    "moda7" => v * Sigmoid(v),
                    _ => v
                };
            }
            return y;
        }
    }
}
