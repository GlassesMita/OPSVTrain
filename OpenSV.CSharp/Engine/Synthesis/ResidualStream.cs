namespace OpenSV;

internal sealed partial class Residual
{
    // Subband rows have a different clock from acoustic frames. Pull enough
    // future excitation and network output to finish the requested PCM prefix.
    public Action<int> Connect(FrameStream features, float[] excitation, Action<int> supply, float[] output)
    {
        int rows = checked(features.Length * factor);
        int analysisOffset = Bands - 1 - (analysis[0].Length / 2) % Bands;
        int discard = Bands / 2 - 1;
        var random = new Noise();
        var input = new FrameStream(rows, (first, end) =>
        {
            int needed = analysisOffset + (end - 1 + discard) * Bands + 1;
            supply(Math.Min(needed, excitation.Length));
            return Analyze(excitation, end - first, first, random);
        });
        var weights = Resample(features, rows);
        var predicted = projection.Connect(network.Connect(input, weights)).Read();
        var original = input.Read();
        int latency = (synthesis[0].Length - 1) / 2;
        return until =>
        {
            int end = Math.Min(rows, (until + latency + Bands - 1) / Bands);
            int first = predicted.Position;
            if (first >= end) return;
            var y = predicted.Take(end);
            Require(y.Channels == Bands, "subband channel mismatch");
            Synthesize(original.Take(end), y, output, first);
        };
    }

    private FrameStream Resample(FrameStream features, int rows)
    {
        var source = features.Read();
        var buffer = Tensor.Zeros(features.Length, 72);
        float offset = factor % 2 == 0 ? 0.5f : 0;
        float scale = 1f / factor;
        return new(rows, (first, end) =>
        {
            int through = Math.Min(features.Length, (end - 1) / factor + 2);
            if (source.Position < through)
            {
                int pos = source.Position;
                source.Take(through).Data.CopyTo(buffer.Data, pos * 72);
            }
            var result = Tensor.Zeros(end - first, 72);
            for (int f = first; f < end; f++)
            {
                var row = result.Row(f - first);
                int time = f - factor / 2;
                if (time < 0 || time / factor + 1 >= features.Length)
                {
                    buffer.Row(time < 0 ? 0 : features.Length - 1).CopyTo(row);
                    continue;
                }
                var a = buffer.Row(time / factor);
                var b = buffer.Row(time / factor + 1);
                int step = time % factor;
                for (int c = 0; c < row.Length; c++)
                    row[c] = (b[c] - a[c]) * (step + offset) * scale + a[c];
            }
            return result;
        });
    }
}
