namespace OpenSV;

internal sealed partial class AcousticModel
{
    // The phone encoder needs the complete phrase. Its expanded context and the
    // seeded noise are fixed, then all frame-rate networks can be pulled in blocks.
    public FrameStream Stream(IReadOnlyList<TimedPhoneme> phones, float[] logF0, uint seed,
        uint?[]? phoneSeeds = null)
    {
        int frames = logF0.Length;
        var context = FrameStream.Source(PrepareContext(phones, logF0));
        var (noise, retakes) = PrepareNoise(phones, frames, seed, phoneSeeds);
        var hidden = networks[2].Connect(context);
        var projected = networks[1].Connect(context);
        var latentInput = networks[3].Connect(projected);

        // Each branch subscribes before inference starts. Different lookahead
        // lengths may leave the three consumers of hidden at different frames.
        var conditionReader = hidden.Read();
        var condition = new FrameStream(frames, (first, end) =>
            Condition(conditionReader.Take(end), noise, retakes, first));
        var latent = networks[5].Connect(networks[4].Connect(latentInput, condition));
        var spectrum = networks[7].Connect(networks[6].Connect(hidden, latent));
        var aux = networks[9].Connect(networks[8].Connect(hidden, spectrum));
        var spectrumReader = spectrum.Read();
        var auxReader = aux.Read();
        return new FrameStream(frames, (first, end) =>
        {
            var normalized = CombineHeads(spectrumReader.Take(end), auxReader.Take(end), end - first);
            return Features.Decode(normalized, logF0[first..end]);
        });
    }
}
