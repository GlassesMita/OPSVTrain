using System.Numerics;

namespace OpenSV;

// Preserve the single-precision transforms used by both excitation and filtering.
internal readonly record struct Complex32(float Re, float Im)
{
    public Complex32 Conjugate() => new(Re, -Im);

    public static Complex32 operator *(Complex32 a, Complex32 b) =>
        new(a.Re * b.Re - a.Im * b.Im, a.Re * b.Im + a.Im * b.Re);
}

/// <summary>Reusable, unnormalized radix-2 transforms in both directions.</summary>
internal sealed class Fft
{
    public int Length { get; }
    private readonly int[] reversed;
    private readonly Complex32[] forward;
    private readonly Complex32[] inverse;

    public Fft(int minimumLength)
    {
        Length = (int)BitOperations.RoundUpToPowerOf2((uint)minimumLength);
        reversed = new int[Length];
        for (int i = 1; i < Length; i++)
            reversed[i] = (reversed[i >> 1] >> 1) | ((i & 1) * (Length / 2));

        forward = new Complex32[Length / 2];
        inverse = new Complex32[Length / 2];
        for (int i = 0; i < forward.Length; i++)
        {
            var (sin, cos) = Math.SinCos(-Math.Tau * i / Length);
            forward[i] = new((float)cos, (float)sin);
            inverse[i] = forward[i].Conjugate();
        }
    }

    public void Forward(Complex32[] data) => Transform(data, forward);
    public void Inverse(Complex32[] data) => Transform(data, inverse);

    private void Transform(Complex32[] data, Complex32[] roots)
    {
        for (int i = 0; i < Length; i++)
        {
            int j = reversed[i];
            if (j > i)
                (data[i], data[j]) = (data[j], data[i]);
        }

        for (int half = 1; half < Length; half *= 2)
        {
            int stride = Length / (half * 2);
            for (int start = 0; start < Length; start += half * 2)
            {
                for (int i = 0; i < half; i++)
                {
                    int pos = start + i;
                    var a = data[pos];
                    var b = data[pos + half] * roots[i * stride];
                    data[pos] = new(a.Re + b.Re, a.Im + b.Im);
                    data[pos + half] = new(a.Re - b.Re, a.Im - b.Im);
                }
            }
        }
    }
}
