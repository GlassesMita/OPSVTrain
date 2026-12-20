namespace OpenSV;

internal sealed partial class Vocoder
{
    public int Hop => hop;

    // The graph advances only as far as requested by a block, including the
    // right context of each filter. All long buffers below live for one phrase.
    public IEnumerable<float[]> Stream(FrameStream input, ResponseFilter? response, CancellationToken cancel)
    {
        int frames = input.Length;
        Require(frames is > 0 and <= 32768 && (long)frames * Math.Max(hop, bins) <= 64 * 1024 * 1024,
            "invalid streaming vocoder dimensions");
        int count = frames * hop;
        var raw = input.Read();
        var x = input.Map(Normalize);
        var shapes = shape.Connect(x).Read();
        var conditioning = condition.Connect(x);
        var heads = bands.Select(b => b.Network.Connect(conditioning).Read()).ToArray();
        var parameters = modulation.Connect(conditioning).Read();
        var sources = new Excitation.Source[frames];
        var phases = new double[frames];
        var source = new float[count];
        var modulated = new float[count];
        var residualWave = new float[count];
        int stable = 0;

        void Supply(int until)
        {
            // A periodic window also writes into the preceding frame. Only
            // multiply modulation into those samples once no future write can touch them.
            int first = raw.Position;
            int end = Math.Min(frames, (until + hop - 1) / hop + 1);
            if (first >= end) return;
            cancel.ThrowIfCancellationRequested();
            Describe(raw.Take(end), shapes.Take(end), sources, first);
            var values = parameters.Take(end);
            Require(values.Channels == ratios.Length * 2, "modulation shape mismatch");
            excitation.AddPeriodic(sources, gain, source, phases, first, end);
            excitation.AddModulation(sources, phases, ratios, values.Data, modulated, first, end);
            int next = end == frames ? count : (end - 1) * hop;
            for (; stable < next; stable++) modulated[stable] = source[stable] * (modulated[stable] + bias);
        }

        var supplyNoise = residual.Connect(x, source, Supply, residualWave);
        var harmonic = new float[count];
        var noise = new float[count];
        var modulationWave = new float[count];
        int published = 0;
        const int batch = 96;
        for (int first = 0; first < frames; first += batch)
        {
            cancel.ThrowIfCancellationRequested();
            int end = Math.Min(first + batch, frames);
            var spectrum = CombineBands(end - first, i => heads[i].Take(end));
            Supply(end * hop);
            supplyNoise(end * hop);
            cancel.ThrowIfCancellationRequested();
            AddFilter(spectrum[0], source, sources, false, response, harmonic, first);
            AddFilter(spectrum[1], residualWave, sources, true, response, noise, first);
            AddFilter(spectrum[2], modulated, sources, false, response, modulationWave, first);

            // The next window starts half an FFT before its center. Do not
            // publish the pending overlap until the following batch or flush.
            int ready = end == frames ? count : Math.Max(0, end * hop - fft.Length / 2);
            if (ready == published) continue;
            var block = new float[ready - published];
            for (int i = published; i < ready; i++)
                block[i - published] = harmonic[i] + noise[i] + modulationWave[i];
            Require(Tensor.AllFinite(block), "nonfinite streaming audio");
            published = ready;
            yield return block;
        }
    }
}
