using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace OpenSV;

// Decoded OpenSV models only. Some NOFS keys are arbitrary bytes, not text.
// Latin-1 gives a reversible byte-to-char mapping and ordinal byte ordering.
internal sealed record Voice(AcousticModel Acoustic, Timing Timing, Vocoder Vocoder)
{
    public static Voice Load(string path) => Load(VoiceFiles.Read(path));

    public static Voice Load(VoiceFiles files) => new(
        AcousticModel.Load(Model.Parse(files.Acoustic)),
        Timing.Load(Model.Parse(files.Duration)),
        Vocoder.Load(Model.Parse(files.Vocoder)));
}

internal sealed record VoiceFiles(byte[] Acoustic, byte[] Duration, byte[] Vocoder)
{
    const int Limit = 512 * 1024 * 1024;
    const string Config = "\u0091";
    static readonly Encoding Keys = Encoding.Latin1;

    public static VoiceFiles Read(string path)
    {
        if (Directory.Exists(path))
            return new(ReadModel(path, "base"), ReadModel(path, "timing"), ReadModel(path, "pitch"));
        return ReadContainer(ExtractVoice(ReadFile(path)), out _, out _);
    }

    static byte[] ReadModel(string path, string name) => ReadFile(Path.Combine(path, name + "_model.dnni"));

    static byte[] ReadFile(string path)
    {
        using var file = File.OpenRead(path);
        Require(file.Length <= Limit, "voice file exceeds 512 MiB");
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    static byte[] ExtractVoice(byte[] bytes)
    {
        if (!bytes.AsSpan().StartsWith("SVPK"u8)) return bytes;
        int start = checked(8 + (int)Model.U32At(bytes, 4));
        Require(start < bytes.Length && bytes.AsSpan(start).StartsWith("PK\x03\x04"u8),
            "invalid SVPK archive");
        // ZIP offsets can be relative to the ZIP payload or the complete SVPK.
        try { return ReadZip(start); }
        catch (InvalidDataException) { return ReadZip(0); }

        byte[] ReadZip(int offset)
        {
            using var stream = new MemoryStream(bytes, offset, bytes.Length - offset, false);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            Require(zip.Entries.Count <= 1024, "too many SVPK entries");
            var voices = zip.Entries.Where(e => e.FullName == "voice.nofs").ToArray();
            Require(voices.Length == 1, "SVPK must contain exactly one voice.nofs");
            var entry = voices[0];
            Require(entry.Length <= Limit, "voice.nofs exceeds 512 MiB");
            using var input = entry.Open();
            var result = new byte[entry.Length];
            input.ReadExactly(result);
            Require(input.ReadByte() < 0, "invalid voice.nofs size");
            return result;
        }
    }

    // The index follows the file header and the control block's size and kind.
    // Each entry stores an opaque 4-byte identifier and an 8-byte offset.
    static Span<byte> IndexOffset(byte[] bytes, int i) => bytes.AsSpan(16 + 6 + 12 * i + 4, 8);

    readonly record struct Record(int Position, ReadOnlyMemory<byte> Data);

    static VoiceFiles ReadContainer(byte[] bytes, out int acousticPosition, out int indexCount)
    {
        Require(bytes.Length >= 28 && Model.U32At(bytes, 0) == 0xf580 && Model.U32At(bytes, 4) == 10,
            "unsupported NOFS container");
        ulong declared = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8));
        Require(declared == 0 || declared == (ulong)bytes.Length, "NOFS length mismatch");
        var entries = new Dictionary<string, Record>(StringComparer.Ordinal);
        int controlSize = 0;
        for (int pos = 16; pos < bytes.Length;)
        {
            int size = checked((int)Model.U32At(bytes, pos));
            Require(size >= 12 && size <= bytes.Length - pos, "invalid NOFS record length");
            var block = bytes.AsSpan(pos, size);
            Require(BinaryPrimitives.ReadUInt32LittleEndian(block[^4..]) == size, "NOFS trailer mismatch");
            int kind = BinaryPrimitives.ReadUInt16LittleEndian(block[4..]);
            if (kind == 1)
            {
                int keySize = BinaryPrimitives.ReadUInt16LittleEndian(block[6..]);
                Require(keySize <= size - 16, "invalid NOFS key");
                string key = Keys.GetString(block.Slice(8, keySize));
                int valueSize = size - 16 - keySize;
                Require(BinaryPrimitives.ReadUInt32LittleEndian(block[(8 + keySize)..]) == valueSize, "invalid NOFS value");
                Require(entries.TryAdd(key, new(pos, bytes.AsMemory(pos + 12 + keySize, valueSize))), "duplicate NOFS entry");
            }
            else
            {
                Require(kind == 0x1000 && pos == 16, "unsupported NOFS control block");
                controlSize = size;
            }
            pos += size;
        }

        // A 12-byte control block has no index. In a larger block each
        // record must be referenced exactly once, in any order.
        indexCount = 0;
        if (controlSize > 12)
        {
            indexCount = entries.Count;
            Require(indexCount > 0 && 6L + 12L * indexCount + 4 <= controlSize, "truncated NOFS index");
            var positions = entries.Values.Select(e => (ulong)e.Position).ToHashSet();
            for (int i = 0; i < indexCount; ++i)
                Require(positions.Remove(BinaryPrimitives.ReadUInt64LittleEndian(IndexOffset(bytes, i))),
                    "invalid or duplicate NOFS index offset");
        }

        if (entries.TryGetValue(Config, out var config))
        {
            var fields = VoiceConfig.Read(config.Data.ToArray());
            var models = new Dictionary<string, Record>(StringComparer.Ordinal);
            foreach (var (alias, field, archField, arch) in VoiceConfig.Models)
            {
                Require(fields.GetValueOrDefault(archField) == arch, $"unsupported {alias} architecture (expected {arch})");
                Require(fields.TryGetValue(field, out var key) && key.Length > 0, $"missing {field}");
                Require(entries.TryGetValue(key, out var data), $"missing {alias} model");
                models[alias] = data;
            }
            entries = models;
        }
        Require(entries.ContainsKey("acoustic") && entries.ContainsKey("vocoder") && entries.ContainsKey("duration"),
            "missing decoded models or voice configuration (encrypted SVDB is unsupported)");
        acousticPosition = entries["acoustic"].Position;
        return new(entries["acoustic"].Data.ToArray(), entries["duration"].Data.ToArray(), entries["vocoder"].Data.ToArray());
    }

    static void ReplaceAcoustic(byte[] bytes, int position, int indexCount, byte[] acoustic, string output)
    {
        int oldSize = (int)Model.U32At(bytes, position);
        int keySize = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(position + 6));
        int newSize = 16 + keySize + acoustic.Length;
        int delta = newSize - oldSize;
        int length = bytes.Length + delta;
        Require(length <= Limit, "export exceeds 512 MiB");

        // Keep the original record order, index identifiers and opaque data.
        // The model aliases used by ReadContainer exist only in memory.
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), length);
        for (int i = 0; i < indexCount; ++i)
        {
            var offset = IndexOffset(bytes, i);
            long old = BinaryPrimitives.ReadInt64LittleEndian(offset);
            if (old > position) BinaryPrimitives.WriteInt64LittleEndian(offset, old + delta);
        }
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(position), newSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(position + 8 + keySize), acoustic.Length);
        using var writer = new BinaryWriter(CreateFile(output));
        writer.Write(bytes.AsSpan(0, position + 12 + keySize));
        writer.Write(acoustic);
        writer.Write(newSize);
        writer.Write(bytes.AsSpan(position + oldSize));
    }

    public static void Export(string template, string model, string output)
    {
        RequireNew(output);
        byte[] acoustic = ReadFile(model);
        AcousticModel.Load(Model.Parse(acoustic));
        if (!Directory.Exists(template))
        {
            var bytes = ExtractVoice(ReadFile(template));
            var voice = ReadContainer(bytes, out int position, out int indexCount);
            Timing.Load(Model.Parse(voice.Duration));
            OpenSV.Vocoder.Load(Model.Parse(voice.Vocoder));
            ReplaceAcoustic(bytes, position, indexCount, acoustic, output);
            return;
        }

        var entries = new Dictionary<string, byte[]>
        {
            ["acoustic"] = acoustic,
            ["duration"] = ReadModel(template, "timing"),
            ["vocoder"] = ReadModel(template, "pitch"),
            [".name"] = "OpenSV"u8.ToArray(), [".vendor"] = "OpenSV"u8.ToArray(),
            [".language"] = "japanese"u8.ToArray(), [".phoneset"] = "romaji"u8.ToArray(),
            [".version"] = "201"u8.ToArray(), [Config] = VoiceConfig.Default()
        };
        if (File.Exists(Path.Combine(template, "f0_model.dnni")))
            entries["f0model-dds"] = ReadModel(template, "f0");
        Timing.Load(Model.Parse(entries["duration"]));
        OpenSV.Vocoder.Load(Model.Parse(entries["vocoder"]));

        long length = 28 + entries.Sum(e => 16L + e.Key.Length + e.Value.Length);
        Require(length <= Limit, "export exceeds 512 MiB");
        using var writer = new BinaryWriter(CreateFile(output));
        writer.Write(0xf580);
        writer.Write(10);
        writer.Write(length);
        writer.Write(12);
        writer.Write(0x1000);
        writer.Write(12);
        foreach (var (key, value) in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            int size = 16 + key.Length + value.Length;
            writer.Write(size);
            writer.Write((ushort)1);
            writer.Write(checked((ushort)key.Length));
            writer.Write(Keys.GetBytes(key));
            writer.Write(value.Length);
            writer.Write(value);
            writer.Write(size);
        }
    }
}

internal static class VoiceConfig
{
    public static readonly (string Alias, string Field, string ArchField, string Arch)[] Models =
    [
        ("duration", "model_duration", "model_duration_arch", "gen2a"),
        ("acoustic", "model_timbre_pred", "model_timbre_arch", "dds"),
        ("vocoder", "model_vocoder", "model_vocoder_arch", "nhv")
    ];

    // Field-name encoding used by the OpenSV configuration format.
    static byte[] FieldName(byte[] name)
    {
        uint state = 0xbefcb5e0;
        for (int i = 0; i < name.Length; i++)
        {
            name[i] ^= (byte)state;
            state = unchecked(state * 0x41c64e6d + 0x3039);
        }
        return name;
    }

    public static Dictionary<string, string> Read(byte[] config)
    {
        using var input = new MemoryStream(config, false);
        using var reader = new BinaryReader(input);
        Require(reader.ReadInt32() == 0xfeff, "invalid voice configuration");
        uint count = reader.ReadUInt32();
        Require(count <= 4096 && config.Length <= 1024 * 1024, "voice configuration limit exceeded");
        var fields = new Dictionary<string, string>();
        var utf8 = new UTF8Encoding(false, true);
        byte[] ReadBytes()
        {
            int length = reader.ReadUInt16();
            Require(length <= input.Length - input.Position, "truncated voice configuration");
            return reader.ReadBytes(length);
        }
        for (int i = 0; i < count; i++)
        {
            uint kind = reader.ReadUInt32();
            reader.ReadUInt32(); // ordinal
            string name = utf8.GetString(FieldName(ReadBytes()));
            uint n = reader.ReadUInt32();
            Require(n <= config.Length && kind <= 2, "invalid voice configuration value");
            string value = "";
            if (kind == 0)
            {
                for (int j = 0; j < n; j++)
                {
                    byte[] item = ReadBytes();
                    if (n == 1) value = Encoding.Latin1.GetString(item);
                }
            }
            else input.Position += n * (kind == 1 ? 8 : 4);
            if (name.StartsWith("model_", StringComparison.Ordinal))
                Require(fields.TryAdd(name, value), "duplicate model configuration field");
        }
        Require(input.Position == input.Length, "voice configuration length mismatch");
        return fields;
    }

    public static byte[] Default()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(0xfeff);
        writer.Write(Models.Length * 2);
        int ordinal = 0;
        void Field(string key, string value)
        {
            writer.Write(0);
            writer.Write(ordinal++);
            writer.Write((ushort)key.Length);
            writer.Write(FieldName(Encoding.ASCII.GetBytes(key)));
            writer.Write(1);
            writer.Write((ushort)value.Length);
            writer.Write(Encoding.ASCII.GetBytes(value));
        }
        foreach (var (alias, key, archField, arch) in Models)
        {
            Field(key, alias);
            Field(archField, arch);
        }
        return bytes.ToArray();
    }
}
