namespace OpenSV;

// Pull graph for one phrase. Each consumer owns its cursor. A producer evaluates
// every row once and keeps only the rows that a slower branch still needs.
// Readers share tensor storage, so the graph treats returned tensors as immutable.
internal sealed class FrameStream(int length, Func<int, int, Tensor> produce)
{
    private readonly List<Reader> readers = [];
    private int produced;
    public int Length => length;

    public static FrameStream Source(Tensor x) => new(x.Frames, (first, end) => Slice(x, first, end));

    public static Tensor Slice(Tensor x, int first, int end)
    {
        if (first == 0 && end == x.Frames) return x;
        return new Tensor(end - first, x.Channels, x.Data[(first * x.Channels)..(end * x.Channels)]);
    }

    public Reader Read()
    {
        Require(produced == 0, "cannot subscribe after inference started");
        var reader = new Reader(this);
        readers.Add(reader);
        return reader;
    }

    private void Supply(int end)
    {
        if (produced >= end) return;
        Tensor rows = produce(produced, end);
        Require(rows.Frames == end - produced && rows.Channels > 0, "stream output shape mismatch");
        rows.Validate();
        foreach (var reader in readers) reader.Push(rows);
        produced = end;
    }

    internal sealed class Reader(FrameStream stream)
    {
        private readonly Queue<Tensor> pending = [];
        private int offset;
        public int Position { get; private set; }

        internal void Push(Tensor rows) => pending.Enqueue(rows);

        public Tensor Take(int end)
        {
            Require(Position < end && end <= stream.Length, "stream cursor out of range");
            stream.Supply(end);
            var x = pending.Peek();
            int count = end - Position;
            Position = end;
            if (offset == 0 && count == x.Frames) return pending.Dequeue();
            var output = Tensor.Zeros(count, x.Channels);
            int written = 0;
            while (written < count)
            {
                x = pending.Peek();
                int n = Math.Min(count - written, x.Frames - offset);
                x.Data.AsSpan(offset * x.Channels, n * x.Channels).CopyTo(output.Data.AsSpan(written * x.Channels));
                written += n;
                offset += n;
                if (offset == x.Frames)
                {
                    pending.Dequeue();
                    offset = 0;
                }
            }
            return output;
        }
    }

    public FrameStream Map(Func<Tensor, Tensor> map)
    {
        var input = Read();
        return new(length, (_, end) => map(input.Take(end)));
    }

    public FrameStream Zip(FrameStream other, Func<Tensor, Tensor, Tensor> combine)
    {
        Require(length == other.Length, "stream lengths differ");
        var a = Read();
        var b = other.Read();
        return new(length, (_, end) => combine(a.Take(end), b.Take(end)));
    }
}
