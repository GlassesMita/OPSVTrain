namespace OpenSV;

// The engine's seed controls both the score contour and the acoustic noise.
// System.Random does not produce the MT19937 sequence used by the original models.
internal sealed class Mt19937
{
    private const int Size = 624;
    private readonly uint[] state = new uint[Size];
    private int index = Size;

    public Mt19937(uint seed) => Reseed(seed);

    public void Reseed(uint seed)
    {
        index = Size;
        state[0] = seed;
        for (int i = 1; i < Size; i++)
        {
            uint previous = state[i - 1];
            state[i] = unchecked(1812433253u * (previous ^ (previous >> 30)) + (uint)i);
        }
    }

    public uint NextU32()
    {
        if (index == Size)
        {
            for (int i = 0; i < Size; i++)
            {
                uint x = (state[i] & 0x80000000u) | (state[(i + 1) % Size] & 0x7fffffffu);
                state[i] = state[(i + 397) % Size] ^ (x >> 1) ^ ((x & 1) != 0 ? 0x9908b0dfu : 0u);
            }
            index = 0;
        }
        uint y = state[index++];
        y ^= y >> 11;
        y ^= (y << 7) & 0x9d2c5680u;
        y ^= (y << 15) & 0xefc60000u;
        return y ^ (y >> 18);
    }
}

internal sealed class Gaussian(uint seed)
{
    private readonly Mt19937 engine = new(seed);
    private float? spare;

    // A seed event resets the generator, preserving the normal distribution's spare.
    public void Reseed(uint value) => engine.Reseed(value);

    public float Sample()
    {
        if (spare is float value)
        {
            spare = null;
            return value;
        }

        const float unit = 1f / 2147483648f;
        while (true)
        {
            float a = engine.NextU32() * unit - 1f;
            float b = engine.NextU32() * unit - 1f;
            float squared = a * a + b * b;
            if (squared >= 1f || a == 0f || b == 0f)
                continue;

            // Match the source's rescaling close to the origin, including float rounding.
            float logarithm;
            if (squared <= 0.0001f)
            {
                int exponent = (int)MathF.Floor(MathF.Log2(MathF.Max(MathF.Abs(a), MathF.Abs(b))));
                a = MathF.ScaleB(a, -exponent);
                b = MathF.ScaleB(b, -exponent);
                squared = a * a + b * b;
                logarithm = MathF.Log(squared) + exponent * 1.3862944f;
            }
            else
            {
                logarithm = MathF.Log(squared);
            }
            float scale = MathF.Sqrt(-2f * logarithm / squared);
            spare = b * scale;
            return a * scale;
        }
    }
}
