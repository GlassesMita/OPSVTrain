using System.Numerics;
using System.Runtime.InteropServices;

namespace OpenSV;

// Tensors are contiguous, frame-major f32. A row is a view, not a copy.
internal sealed class Tensor
{
    public int Frames { get; }
    public int Channels { get; }
    public float[] Data { get; }

    public Tensor(int frames, int channels, float[] data)
    {
        Require(frames >= 0 && channels >= 0 && (long)frames * channels == data.Length,
            "tensor shape mismatch");
        Frames = frames;
        Channels = channels;
        Data = data;
        Require(AllFinite(data), "non-finite tensor");
    }

    private Tensor(int frames, int channels)
    {
        Require(frames >= 0 && channels >= 0 && (long)frames * channels <= Array.MaxLength,
            "tensor dimensions out of range");
        Frames = frames;
        Channels = channels;
        Data = new float[frames * channels];
    }

    public static Tensor Zeros(int frames, int channels) => new(frames, channels);

    public Span<float> Row(int frame) => Data.AsSpan(checked(frame * Channels), Channels);

    public void Validate() => Require(AllFinite(Data), "non-finite inference output");

    internal static bool AllFinite(ReadOnlySpan<float> values)
    {
        var blocks = MemoryMarshal.Cast<float, Vector<float>>(values);
        foreach (var block in blocks)
            if (!Vector.LessThanOrEqualAll(Vector.Abs(block), new Vector<float>(float.MaxValue)))
                return false;
        foreach (float value in values[(blocks.Length * Vector<float>.Count)..])
            if (!float.IsFinite(value))
                return false;
        return true;
    }
}

internal sealed record Matrix(int Rows, int Cols, float[] Data)
{
    public float[] Column(int column)
    {
        Require((uint)column < Cols, "matrix column out of range");
        var values = new float[Rows];
        for (int r = 0; r < Rows; r++)
            values[r] = Data[r * Cols + column];
        return values;
    }
}
