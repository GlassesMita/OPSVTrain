global using static OpenSV.Guard;
using System.Diagnostics.CodeAnalysis;

namespace OpenSV;

internal static class Guard
{
    public static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    public static void RequireNew(string path) =>
        Require(!Path.Exists(path), $"output already exists: {path}");

    public static FileStream CreateFile(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
}
