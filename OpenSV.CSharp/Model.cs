using System.Buffers.Binary;
using System.Text;

namespace OpenSV;

internal sealed record Node(string Kind, ulong TypeId, byte[] Payload, int[] Children);

internal sealed record Model(uint Version, Node[] Nodes)
{
    private const int MaxBytes = 512 * 1024 * 1024;
    private const int MaxNodes = 1_000_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Dictionary<ulong, string> Types = BuildTypes();

    // DNNI v1 uses short textual tags. v2 represents those same tags as 64-bit IDs.
    private static Dictionary<ulong, string> BuildTypes()
    {
        ReadOnlySpan<ulong> seeds =
        [
            0x0DCD59189D5A0F24, 0x59346D79970CA21E, 0xCF3519B773B767BF,
            0x562C8E41FB7FBEE2, 0xBD6D25457E1ED24E, 0x0123456789ABCDEF,
            0x76543210FEDCBA98, 0x02468ACEECA86420, 0xECA864202468ACEE,
            0x70556F5965766947, 0x5A4D5A4D5A4D5A4D, 0x000000626D6F6379
        ];
        const string names = "prim0 prim1 prim2 prim3 prim4 prim5 modm0 modl0 modl1 modl3 modl4 modl6 "
            + "moda0 moda1 moda2 moda3 moda4 moda5 moda7 _gnc1v0 _ncwnv0 cmpg1 cmpu0 cmpu1 _vocfv1 "
            + "_vocfv2 _ppusv0 _ppdsv0 _psv2 _rldtg0 _rldms0 _stbkv1 _vqctx1 _didsv0 _ftmfv2 _ftmfv3 _dctov0";
        var types = new Dictionary<ulong, string>();
        foreach (string name in names.Split(' '))
        foreach (ulong seed in seeds)
        {
            ulong id = seed;
            foreach (char c in name)
                id = unchecked((id ^ c) * 0x100000001b3UL);
            types[id] = name;
        }
        return types;
    }

    public static uint U32At(byte[] data, int offset)
    {
        if (offset < 0 || offset > data.Length - 4)
            throw new InvalidDataException($"truncated u32 at {offset}");
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    public static float F32At(byte[] data, int offset) => BitConverter.UInt32BitsToSingle(U32At(data, offset));

    public static Model Read(string path)
    {
        using FileStream file = File.OpenRead(path);
        Require(file.Length <= MaxBytes, "DNNI file exceeds size limit");
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return Parse(data);
    }

    public static Model Parse(byte[] data)
    {
        Require(data.Length <= MaxBytes && U32At(data, 0) == 0x7fca00ff, "invalid DNNI header");
        uint version = U32At(data, 4);
        Require(version is 1 or 2, $"unsupported DNNI version {version}");
        var nodes = new List<Node>();
        int position = 8;
        int totalNodes = 1;
        ParseNode(0);
        Require(position == data.Length, "trailing DNNI bytes");
        return new Model(version, nodes.ToArray());

        int ParseNode(int depth)
        {
            Require(depth <= 256, "DNNI tree limit");
            Require(data.Length - position >= 20, "truncated DNNI node");
            Require(U32At(data, position) is 0x7fca40ff or 0x7fca41ff, "invalid DNNI node marker");
            var tag = data.AsSpan(position + 4, 8);
            ulong typeId = BinaryPrimitives.ReadUInt64LittleEndian(tag);
            uint count = U32At(data, position + 12);
            uint size = U32At(data, position + 16);
            position += 20;

            string kind;
            if (version == 1)
            {
                int end = tag.IndexOf((byte)0);
                try { kind = Utf8.GetString(end < 0 ? tag : tag[..end]); }
                catch (DecoderFallbackException e) { throw new InvalidDataException("invalid DNNI tag", e); }
            }
            else
            {
                count ^= unchecked((uint)typeId) ^ (uint)(typeId >> 32) ^ 0xac5e7bd5;
                Require(count % 3 == 0, "invalid child count");
                count /= 3;
                kind = Types.TryGetValue(typeId, out var name) ? name : $"unknown:{typeId:x16}";
            }

            Require(size <= data.Length - position, "truncated payload");
            int start = position;
            position += (int)size;
            Require(count <= (data.Length - position) / 20, "child count out of bounds");
            Require(count <= MaxNodes - totalNodes, "DNNI tree limit");
            totalNodes += (int)count;
            var children = new int[count];
            int index = nodes.Count;
            nodes.Add(new Node(kind, typeId, data[start..position], children));
            for (int i = 0; i < children.Length; i++)
                children[i] = ParseNode(depth + 1);
            return index;
        }
    }

    public float[] Vector(int index)
    {
        var node = Nodes[index];
        Require(node.Kind == "prim1", $"expected vector, got {node.Kind}");
        uint count = U32At(node.Payload, 0);
        Require(node.Payload.Length == 4L + count * 4L, "vector length mismatch");
        var values = new float[count];
        for (int i = 0; i < values.Length; i++)
            values[i] = F32At(node.Payload, 4 + i * 4);
        Require(Tensor.AllFinite(values), "non-finite vector");
        return values;
    }

    public void SetVector(int index, float[] values)
    {
        Require(Vector(index).Length == values.Length && Tensor.AllFinite(values),
            "vector shape/value mismatch");
        byte[] payload = Nodes[index].Payload;
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(4 + i * 4), values[i]);
    }

    public Matrix Matrix(int index)
    {
        var node = Nodes[index];
        Require(node.Kind is "prim0" or "prim2" or "prim3" or "prim4" or "prim5",
            $"expected matrix: {node.Kind}");
        byte[] p = node.Payload;
        bool quantized = node.Kind is "prim4" or "prim5";
        bool sparse = node.Kind is "prim3" or "prim5";
        int width = 4;
        int offset = 0;
        uint scales = 0;
        if (quantized)
        {
            uint bits = U32At(p, 0);
            Require(bits is 8 or 16 && U32At(p, 8) == 0, "unsupported quantization");
            width = (int)bits / 8;
            scales = U32At(p, 12);
            Require(scales <= (p.Length - 16) / 4, "scale count exceeds payload");
            offset = 16 + (int)scales * 4;
        }

        uint nr = U32At(p, offset), nc = U32At(p, offset + 4);
        Require(nr != 0 && nc != 0 && (ulong)nr * nc <= 128 * 1024 * 1024, "matrix dimensions out of range");
        int rows = (int)nr, cols = (int)nc;
        Require(!quantized || scales == rows, "quantization scale count mismatch");
        float[] values;
        if (sparse)
            values = ReadSparse(p, offset, rows, cols, width);
        else
        {
            // Quantized matrices are stored column-major, full-precision matrices row-major.
            int start = offset + 8;
            Require(p.Length == start + rows * cols * width, "matrix byte length mismatch");
            values = new float[rows * cols];
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                int k = quantized ? c * rows + r : r * cols + c;
                values[r * cols + c] = Value(p, start + k * width, width);
            }
        }
        if (quantized)
        {
            float divisor = 1 << (width * 8 - 1);
            for (int r = 0; r < rows; r++)
            {
                float scale = F32At(p, 16 + r * 4);
                for (int c = 0; c < cols; c++)
                    values[r * cols + c] = values[r * cols + c] / divisor * scale;
            }
        }
        Require(Tensor.AllFinite(values), "non-finite matrix");
        return new(rows, cols, values);
    }

    private static float Value(byte[] p, int pos, int width) => width switch
    {
        1 => unchecked((sbyte)p[pos]),
        2 => BinaryPrimitives.ReadInt16LittleEndian(p.AsSpan(pos)),
        _ => BinaryPrimitives.ReadSingleLittleEndian(p.AsSpan(pos))
    };

    private static float[] ReadSparse(byte[] p, int offset, int rows, int cols, int width)
    {
        uint br = U32At(p, offset + 8), bc = U32At(p, offset + 12);
        uint count = U32At(p, offset + 16);
        Require(br != 0 && bc != 0 && rows % br == 0 && cols % bc == 0, "unsupported sparse blocks");
        int height = (int)br, blockWidth = (int)bc;
        int blockRows = rows / height;
        int indices = offset + 20;
        Require(count <= (p.Length - indices) / 2, "sparse payload size mismatch");
        int pointers = indices + (int)count * 2;
        int start = pointers + (blockRows + 1) * 4;
        Require(p.Length == start + (long)count * height * blockWidth * width, "sparse payload size mismatch");
        Require(U32At(p, pointers) == 0 && U32At(p, pointers + blockRows * 4) == count,
            "invalid sparse pointers");
        var values = new float[rows * cols];
        int pos = start;
        for (int rb = 0; rb < blockRows; rb++)
        {
            uint a = U32At(p, pointers + rb * 4);
            uint b = U32At(p, pointers + (rb + 1) * 4);
            Require(a <= b && b <= count, "invalid sparse range");
            for (int block = (int)a; block < b; block++)
            {
                int cb = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(indices + block * 2));
                Require(cb < cols / blockWidth, "sparse column out of range");
                for (int c = 0; c < blockWidth; c++)
                for (int r = 0; r < height; r++)
                {
                    values[(rb * height + r) * cols + cb * blockWidth + c] += Value(p, pos, width);
                    pos += width;
                }
            }
        }
        return values;
    }
}
