using System.Numerics;
using System.Runtime.InteropServices;
using static OpenSV.Model;

namespace OpenSV;

internal abstract class Network
{
    // Model 已将 DNNI 的类型标记和编号统一为 Kind。这里按子节点顺序还原算子，
    // 各层的参数顺序和计算约定与训练端 opensv_train/network.py 对应。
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
    // Run 一次计算整段，Connect 为每个乐句单独建流。默认实现只适用于逐帧独立的算子。
    // 卷积历史和循环状态由各自的 Connect 保存，复用模型时不会带入上一句的上下文。
    public virtual FrameStream Connect(FrameStream x, FrameStream? condition = null) =>
        x.Map(rows => Forward(rows, null));

    private static FrameStream Sum(FrameStream a, FrameStream b) => a.Zip(b, (x, y) =>
    {
        // 同一块可能还在其他分支的读取队列里。Add 会原地累加，须先复制被加数。
        var result = new Tensor(x.Frames, x.Channels, (float[])x.Data.Clone());
        Add(result, y, "stream residual shape mismatch");
        return result;
    });
    private static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-x));

    // Tensor 按 [帧, 通道] 连续存储，Row(f) 是一帧的视图。Model.Matrix 还原的权重
    // 按 [输出通道, 输入通道] 逐行存放。加载时按列重排，让同一输入对应的输出权重相邻。
    // 这样 SIMD 可并行更新多个输出，每个输出仍按原输入通道顺序累加，保留浮点舍入顺序。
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
            // y += W·x。卷积把多个核位置累加到同一行，GRU 则在复用缓冲区前自行清零。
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
        // 全连接层等价于核宽为 1 的逐帧卷积。modl1 的第 5 个字段是分组数，仅支持单组。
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
        // 每个核位置对应一张矩阵，沿时间轴依次排列。可选的 prim1 是所有位置共用的偏置。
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
            // 流的输入输出共用帧号，步长须为 1，膨胀后核的左右半径都须等于 padding。
            long span = dilation * (kernels.Length - 1);
            Require(stride == 1 && span == 2 * padding, "streaming requires length-preserving convolutions");
            var input = x.Read();
            Tensor? history = null;
            return new FrameStream(x.Length, (first, end) =>
            {
                // 输出 [first, end) 需要两侧各 padding 帧。沿用上块的历史并预读右侧，
                // 只有乐句首尾才补零。若在每个分块边缘补零，结果会随分块大小变化。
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
                // history 的第 0 行对应全句的 left，故本块首帧的局部下标是 first - left。
                // 下一块仍需从 max(0, end - padding) 开始的输入，keep 表示可丢弃的前缀长度。
                var y = Evaluate(history, end - first, first - left);
                int keep = (int)Math.Max(0, end - padding) - left;
                history = end == x.Length ? null : FrameStream.Slice(history, keep, history.Frames);
                return y;
            });
        }

        protected override Tensor Forward(Tensor x, Tensor? condition)
        {
            // extent 包含核的两个端点。补零后若仍放不下一个完整窗口，输出为零帧。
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
                    // 与训练端 conv1d 一样按互相关取样，核不翻转。越界项视为零，偏置每帧只加一次。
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
        // 每对参数由矩阵和偏置组成，前三对作用于当前输入，后三对作用于上一时刻的隐藏状态。
        // 两组内的顺序相同，依次为重置门、更新门、候选状态。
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
                // 反向只改变递推顺序，结果仍写回原帧号 f，便于与正向输出逐帧拼接。
                int f = reverse ? x.Frames - 1 - t : t;
                // 先用同一份旧状态算完全部投影，再原地更新 state，避免混入本帧已更新的通道。
                for (int i = 0; i < 6; i++)
                {
                    Array.Clear(q[i]);
                    weights[i].Add(i < 3 ? x.Row(f) : state, q[i]);
                }
                for (int h = 0; h < hidden; h++)
                {
                    float reset = Sigmoid(biases[0][h] + biases[3][h] + q[0][h] + q[3][h]);
                    float update = Sigmoid(biases[1][h] + biases[4][h] + q[1][h] + q[4][h]);
                    // 重置门同时缩放旧状态的投影 q[5] 和偏置 biases[5]。更新门给出旧状态的保留比例。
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
            // 首帧的反向状态依赖整个后文，首次读取就要算完整句。随后只切片，避免每块重启递推。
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
        // _ncwnv0 按分支分组存储。三个 cmpg1 的第 i 个子节点合成第 i 级的门控、
        // 跳连和残差投影。可选的第四个节点单独把条件投影到输出通道。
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
            // 有条件输入时，先将其投影逐元素加到整帧，再沿通道对半切分。
            // 前半的信号 row[h] 经过 tanh，后半的 row[hidden + h] 经过 sigmoid 控制通过量。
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

    // 每级的门控结果 g 分两路。Skip(g) 累加到最终输出 y，g + Residual(x) 只供下一级使用。
    // 残差投影读的是本级原输入 x。流式计算可以省去末级无人读取的残差分支。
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
        // .NET 10 的 Single.ExpM1 在单精度下减 1，接近零的激活值可能被舍入为零。
        // 在原点附近用 exp(v) - 1 的一阶近似 v，其余值用双精度计算后转回 float。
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
                    // Load 已筛掉未知类型，余下的 moda5 是恒等映射。
                    _ => v
                };
            }
            return y;
        }
    }
}
