using System.Runtime.InteropServices;

namespace OpenSV;

internal static class TensorFile
{
    public static Tensor Read(string path, int frames, int channels)
    {
        long count = (long)frames * channels;
        Require(frames > 0 && channels > 0 && count <= 64 * 1024 * 1024, "tensor dimensions exceed limit");
        using var file = File.OpenRead(path);
        Require(file.Length == count * sizeof(float), "tensor file size mismatch");
        var data = new float[count];
        file.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
        return new Tensor(frames, channels, data);
    }

    public static void Write(string path, Tensor value)
    {
        value.Validate();
        using var file = CreateFile(path);
        file.Write(MemoryMarshal.AsBytes(value.Data.AsSpan()));
    }
}
