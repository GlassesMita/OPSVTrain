namespace OpenSV;

internal sealed record Normalizer(float[] Lower, float[] Upper, float[] Target)
{
    public int Channels => Lower.Length;

    public static Normalizer Load(Model model, int index)
    {
        Node node = model.Nodes[index];
        Require(node.Kind == "cmpu0" && node.Children.Length == 3 && node.Payload.Length == 0,
            "expected cmpu0");
        float[] lower = model.Vector(node.Children[0]);
        float[] upper = model.Vector(node.Children[1]);
        float[] target = model.Vector(node.Children[2]);
        Require(lower.Length != 0 && lower.Length == upper.Length
            && target.Length == 2 && target[0] < target[1], "invalid normalizer");
        for (int c = 0; c < lower.Length; c++)
            Require(lower[c] <= upper[c] && float.IsFinite(upper[c] - lower[c]),
                "invalid normalization bounds");
        return new(lower, upper, target);
    }

    public Tensor Normalize(Tensor x, bool clamp) => Transform(x, false, clamp);
    public Tensor Denormalize(Tensor x) => Transform(x, true, false);

    private Tensor Transform(Tensor x, bool inverse, bool clamp)
    {
        Require(x.Channels == Channels, "normalizer channel mismatch");
        Tensor y = Tensor.Zeros(x.Frames, x.Channels);
        float range = Target[1] - Target[0];
        for (int i = 0; i < y.Data.Length; i++)
        {
            int c = i % x.Channels;
            float source = Upper[c] - Lower[c];
            float value = inverse
                ? Lower[c] + source * (x.Data[i] - Target[0]) / range
                : Target[0] + range * (x.Data[i] - Lower[c]) / MathF.Max(source, 1e-5f);
            y.Data[i] = clamp ? Math.Clamp(value, Target[0], Target[1]) : value;
        }
        y.Validate();
        return y;
    }
}
