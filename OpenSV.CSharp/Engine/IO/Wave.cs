using System.Runtime.InteropServices;
using static System.Buffers.Binary.BinaryPrimitives;

namespace OpenSV;

internal static class Wave
{
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid IeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    // Match hound's 68-byte WAVE_FORMAT_EXTENSIBLE header for mono f32 audio.
    public static void Write(string path, float[] samples, int rate)
    {
        Require(rate is > 0 and <= (int)(uint.MaxValue / 4) &&
            samples.Length <= (uint.MaxValue - 60) / 4, "invalid WAV dimensions");
        Require(Tensor.AllFinite(samples), "nonfinite audio output");
        uint dataBytes = (uint)samples.Length * 4;
        using var writer = new BinaryWriter(CreateFile(path));
        writer.Write("RIFF"u8);
        writer.Write(60u + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(40u);
        writer.Write((ushort)0xfffe);
        writer.Write((ushort)1);
        writer.Write(rate);
        writer.Write((uint)rate * 4);
        writer.Write((ushort)4);
        writer.Write((ushort)32);
        writer.Write((ushort)22);
        writer.Write((ushort)32);
        writer.Write(1u);
        writer.Write(IeeeFloat.ToByteArray());
        writer.Write("data"u8);
        writer.Write(dataBytes);
        if (BitConverter.IsLittleEndian && dataBytes <= int.MaxValue)
            writer.Write(MemoryMarshal.AsBytes(samples.AsSpan()));
        else
            foreach (float sample in samples) writer.Write(sample);
    }

    private readonly record struct Format(int Rate, int Channels, int Bytes, int Bits, bool Float);

    private static Format ReadFormat(Stream stream, uint size)
    {
        Require(size >= 16, "truncated WAV format");
        Span<byte> fmt = stackalloc byte[40];
        stream.ReadExactly(fmt[..(int)Math.Min(size, 40)]);
        int tag = ReadUInt16LittleEndian(fmt);
        int channels = ReadUInt16LittleEndian(fmt[2..]);
        uint rate = ReadUInt32LittleEndian(fmt[4..]);
        uint byteRate = ReadUInt32LittleEndian(fmt[8..]);
        int align = ReadUInt16LittleEndian(fmt[12..]);
        int bits = ReadUInt16LittleEndian(fmt[14..]);
        Require(channels > 0 && rate is > 0 and <= int.MaxValue && align > 0 &&
            align % channels == 0 && byteRate == (long)rate * align, "invalid WAV format");
        int bytes = align / channels;
        if (tag == 0xfffe)
        {
            Require(size >= 40 && ReadUInt16LittleEndian(fmt[16..]) == 22, "invalid extensible WAV format");
            int validBits = ReadUInt16LittleEndian(fmt[18..]);
            Require(validBits <= bits, "invalid WAV sample width");
            if (validBits > 0) bits = validBits;
            var subFormat = new Guid(fmt[24..]);
            tag = subFormat == IeeeFloat ? 3 : subFormat == Pcm ? 1 : 0;
        }
        Require((tag, bytes, bits) is (1, 1, 8) or (1, 2, 16) or (1, 3 or 4, 24) or (1 or 3, 4, 32),
            "unsupported WAV sample format");
        return new((int)rate, channels, bytes, bits, tag == 3);
    }

    public static (int Rate, int Channels, double Seconds, double Peak) Check(string path)
    {
        using var stream = File.OpenRead(path);
        var (format, size) = Header(stream);
        double peak = Decode(stream, size, format, null);
        Require(peak > 1e-8, "WAV is silent");
        return (format.Rate, format.Channels, size / (format.Bytes * format.Channels) / (double)format.Rate, peak);
    }

    public static (int Rate, int Channels, float[] Data) ReadAudio(string path)
    {
        using var stream = File.OpenRead(path);
        var (format, size) = Header(stream);
        Require(format.Channels <= 2 && size / format.Bytes <= 64 * 1024 * 1024,
            "expected a mono or stereo WAV up to 64 Mi samples");
        var data = new float[size / format.Bytes];
        Decode(stream, size, format, data);
        return (format.Rate, format.Channels, data);
    }

    private static (Format Format, uint Bytes) Header(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        Require(header[..4].SequenceEqual("RIFF"u8) && header[8..].SequenceEqual("WAVE"u8), "invalid WAV header");
        long end = 8L + ReadUInt32LittleEndian(header[4..]);
        Require(end <= stream.Length, "truncated WAV file");
        Format format = default;
        Span<byte> chunk = stackalloc byte[8];
        while (stream.Position + 8 <= end)
        {
            stream.ReadExactly(chunk);
            uint size = ReadUInt32LittleEndian(chunk[4..]);
            long next = stream.Position + size;
            Require(next <= end, "truncated WAV chunk");
            if (chunk[..4].SequenceEqual("fmt "u8))
                format = ReadFormat(stream, size);
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                int frameBytes = format.Bytes * format.Channels;
                Require(frameBytes > 0 && size > 0 && size % frameBytes == 0, "empty or invalid WAV");
                double seconds = (size / frameBytes) / (double)format.Rate;
                Require(seconds <= 3600, "WAV exceeds one hour");
                return (format, size);
            }
            stream.Position = next + (size & 1);
        }
        throw new InvalidDataException("missing WAV data");
    }

    private static double Decode(Stream stream, long remaining, Format format, float[]? destination)
    {
        // The block size is divisible by every supported sample width.
        var buffer = new byte[48 * 1024];
        double peak = 0;
        int at = 0;
        double scale = 1L << (format.Bits - 1);
        while (remaining > 0)
        {
            var block = buffer.AsSpan(0, (int)Math.Min(remaining, buffer.Length));
            stream.ReadExactly(block);
            remaining -= block.Length;
            for (int i = 0; i < block.Length; i += format.Bytes)
            {
                var sample = block[i..];
                if (format.Float)
                {
                    float value = ReadSingleLittleEndian(sample);
                    Require(float.IsFinite(value), "WAV contains nonfinite samples");
                    if (destination != null) destination[at++] = value;
                    peak = Math.Max(peak, Math.Abs(value));
                }
                else
                {
                    int value = format.Bits switch
                    {
                        8 => sample[0] - 128,
                        16 => ReadInt16LittleEndian(sample),
                        // hound reads the low 24 bits for both packed and padded PCM.
                        24 => sample[0] | (sample[1] << 8) | (unchecked((sbyte)sample[2]) << 16),
                        _ => ReadInt32LittleEndian(sample)
                    };
                    peak = Math.Max(peak, Math.Abs((double)value));
                    if (destination != null) destination[at++] = (float)(value / scale);
                }
            }
        }
        return format.Float ? peak : peak / scale;
    }
}
