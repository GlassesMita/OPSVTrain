namespace OpenSV;

internal sealed class AcousticFeatures
{
    public PhoneSet[] Sets { get; }
    public PhoneSet Unified { get; }
    public float Interval { get; }
    private readonly Normalizer phones, pitch, acoustic;

    public static AcousticFeatures Load(Model model, int index) => new(model, index);

    private AcousticFeatures(Model model, int index)
    {
        var node = model.Nodes[index];
        var c = node.Children;
        Require(node.Kind is "_ftmfv2" or "_ftmfv3" && c.Length == 6 && node.Payload.Length == 32,
            "unsupported acoustic features");
        Require(Model.U32At(node.Payload, 4) == 1 && Model.U32At(node.Payload, 8) == 71,
            "unsupported feature dimensions");
        Sets = Array.ConvertAll(model.Nodes[c[0]].Children, i => PhoneSet.Load(model, i));
        Unified = PhoneSet.Load(model, c[1]);
        Interval = Model.F32At(node.Payload, 24);
        phones = Normalizer.Load(model, c[3]);
        pitch = Normalizer.Load(model, c[4]);
        acoustic = Normalizer.Load(model, c[5]);
        Require(phones.Channels == Unified.Symbols.Length + 1 && pitch.Channels == 1 &&
                acoustic.Channels == 71, "feature normalization mismatch");
        Require(Interval == 0.005f, "unsupported frame period");
    }

    public int LanguageIndex(string language) => PhoneSet.LanguageIndex(Sets, language);

    public Tensor Encode(IReadOnlyList<TimedPhoneme> sequence)
    {
        Require(sequence.Count > 0, "empty phoneme sequence");
        Tensor raw = Tensor.Zeros(sequence.Count, phones.Channels);
        for (int i = 0; i < sequence.Count; i++)
        {
            var p = sequence[i];
            Require(p.Frames > 0, "empty phoneme");
            var set = Sets[LanguageIndex(p.Language)];
            int source = set.Index(p.Symbol);
            int target = Unified.Index(set.Unified[source]);
            var row = raw.Row(i);
            row[target] = 1;
            row[^1] = MathF.Log(p.Frames * Interval + 0.05f);
        }
        return phones.Normalize(raw, false);
    }

    public Tensor NormalizePitch(float[] logF0) =>
        pitch.Normalize(new Tensor(logF0.Length, 1, logF0), false);

    // Keep continuous teacher values, including predictions outside the student's normal range.
    public Tensor TargetFrom(AcousticFeatures teacher, Tensor x) =>
        acoustic.Normalize(teacher.acoustic.Denormalize(x), false);

    public Tensor Decode(Tensor x, float[] logF0)
    {
        Require(x.Frames == logF0.Length, "pitch frame mismatch");
        Tensor decoded = acoustic.Denormalize(x);
        Tensor result = Tensor.Zeros(x.Frames, 72);
        for (int f = 0; f < x.Frames; f++)
        {
            var row = decoded.Row(f);
            var target = result.Row(f);
            target[0] = row[0] > 0.5f ? 1f : 0f;
            target[1] = MathF.Exp(logF0[f]);
            target[2] = Math.Clamp(row[1], 0.01f, 3f);
            row[2..66].CopyTo(target[3..67]);
            for (int c = 66; c < row.Length; c++)
                target[c + 1] = Math.Clamp(row[c], 0f, 1f);
        }
        result.Validate();
        return result;
    }
}

internal sealed record AcousticOutput(Tensor Context, Tensor Noise, Tensor Normalized, Tensor Decoded);

internal sealed partial class AcousticModel
{
    public AcousticFeatures Features { get; }
    private readonly Network[] networks;
    private readonly float[] speaker, style;
    private readonly Matrix language;
    private static readonly float[] Controls = BuildControls(1f);
    private static readonly float[] RetakeControls = BuildControls(0.2f);

    public static AcousticModel Load(Model model) => new(model);

    private AcousticModel(Model model)
    {
        var root = model.Nodes[0];
        Require(root.Kind == "_rldtg0" && root.Children.Length == 2, "unsupported acoustic root");
        var core = model.Nodes[root.Children[0]];
        var styles = model.Nodes[root.Children[1]];
        Require(core.Kind == "_rldms0" && core.Children.Length == 8 &&
                styles.Kind == "_stbkv1" && styles.Children.Length == 2, "unsupported acoustic layout");
        var context = model.Nodes[core.Children[2]].Children;
        var latent = model.Nodes[core.Children[3]].Children;
        Require(context.Length == 4 && latent.Length == 3, "unsupported latent/context model");
        int[] indices = [.. context[..3], .. latent, .. core.Children[4..]];
        networks = Array.ConvertAll(indices, i => Network.Load(model, i));

        var styleTable = model.Nodes[styles.Children[0]].Children;
        var languageTable = model.Nodes[context[3]].Children;
        Require(styleTable.Length > 0 && languageTable.Length > 0, "missing embeddings");
        speaker = model.Vector(core.Children[1]);
        style = model.Vector(styleTable[0]);
        language = model.Matrix(languageTable[0]);
        Require(speaker.Length == 32 && style.Length == 32 && language.Rows == 8, "unsupported embeddings");
        Features = AcousticFeatures.Load(model, core.Children[0]);
    }

    public AcousticOutput Run(IReadOnlyList<TimedPhoneme> phones, float[] logF0, uint seed,
        uint?[]? phoneSeeds = null)
    {
        int frames = logF0.Length;
        Tensor context = PrepareContext(phones, logF0);
        Tensor hidden = networks[2].Run(context);
        Tensor projected = networks[1].Run(context);
        Tensor latentInput = networks[3].Run(projected);
        Require(hidden.Frames == frames && hidden.Channels == 256, "context output shape mismatch");

        var (noise, retakes) = PrepareNoise(phones, frames, seed, phoneSeeds);
        var condition = Condition(hidden, noise, retakes, 0);
        Tensor latent = networks[5].Run(networks[4].Run(latentInput, condition));
        Tensor spectrum = networks[7].Run(networks[6].Run(hidden, latent));
        Tensor aux = networks[9].Run(networks[8].Run(hidden, spectrum));
        var normalized = CombineHeads(spectrum, aux, frames);
        return new AcousticOutput(context, noise, normalized, Features.Decode(normalized, logF0));
    }

    private Tensor PrepareContext(IReadOnlyList<TimedPhoneme> phones, float[] logF0)
    {
        int frames = logF0.Length;
        Require(frames is > 0 and <= 32768 && phones.Count <= frames &&
                phones.Sum(p => (long)p.Frames) == frames, "acoustic frame limit/mismatch");
        return BuildContext(phones, Features.NormalizePitch(logF0));
    }

    private static (Tensor Noise, bool[]? Retakes) PrepareNoise(IReadOnlyList<TimedPhoneme> phones,
        int frames, uint seed, uint?[]? phoneSeeds)
    {
        Require(phoneSeeds == null || phoneSeeds.Length == phones.Count, "phone seed count mismatch");
        var noise = Tensor.Zeros(frames, 4);
        var rng = new Gaussian(seed);
        for (int i = 0; i < noise.Data.Length; i++) noise.Data[i] = rng.Sample();
        if (phoneSeeds == null) return (noise, null);

        // Replace only the requested spans. The original stream must advance through
        // those frames too, so neutral phones after a retake keep their original noise.
        var retakes = new bool[frames];
        int first = 0;
        for (int i = 0; i < phones.Count; i++)
        {
            int end = first + phones[i].Frames;
            if (phoneSeeds[i] is uint local)
            {
                rng.Reseed(local);
                Array.Fill(retakes, true, first, end - first);
                for (int j = first * 4; j < end * 4; j++) noise.Data[j] = rng.Sample();
            }
            first = end;
        }
        return (noise, retakes);
    }

    private static Tensor Condition(Tensor hidden, Tensor noise, bool[]? retakes, int first)
    {
        Require(hidden.Channels == 256, "context output shape mismatch");
        var condition = Tensor.Zeros(hidden.Frames, 388);
        for (int f = 0; f < hidden.Frames; f++)
        {
            var row = condition.Row(f);
            hidden.Row(f).CopyTo(row[..256]);
            bool changed = retakes?[first + f] == true;
            (changed ? RetakeControls : Controls).CopyTo(row[256..384]);
            float scale = changed ? 1f : 0.5f;
            for (int c = 0; c < 4; c++) row[384 + c] = noise.Data[(first + f) * 4 + c] * scale;
        }
        return condition;
    }

    private static Tensor CombineHeads(Tensor spectrum, Tensor aux, int frames)
    {
        Require(spectrum.Channels == 64 && aux.Channels == 7 &&
                spectrum.Frames == frames && aux.Frames == frames, "acoustic head shape mismatch");
        var normalized = Tensor.Zeros(frames, 71);
        for (int f = 0; f < frames; f++)
        {
            var row = normalized.Row(f);
            aux.Row(f)[..2].CopyTo(row[..2]);
            spectrum.Row(f).CopyTo(row[2..66]);
            aux.Row(f)[2..].CopyTo(row[66..]);
        }
        return normalized;
    }

    private Tensor BuildContext(IReadOnlyList<TimedPhoneme> phones, Tensor pitch)
    {
        Tensor encoded = networks[0].Run(Features.Encode(phones));
        Require(encoded.Channels == 64 && encoded.Frames == phones.Count, "phone encoder shape mismatch");
        Tensor context = Tensor.Zeros(pitch.Frames, 144);
        int frame = 0;
        for (int i = 0; i < phones.Count; i++)
        {
            var p = phones[i];
            int lang = Features.LanguageIndex(p.Language);
            Require(lang < language.Cols, "language embedding missing");
            var embedding = language.Column(lang);
            for (int j = 0; j < p.Frames; j++)
            {
                var row = context.Row(frame);
                encoded.Row(i).CopyTo(row[..64]);
                float position = p.Frames == 1 ? 0.5f : (float)j / (p.Frames - 1);
                EncodePhase(position, row[64..68]);
                EncodePhase(pitch.Data[frame], row[68..72]);
                speaker.CopyTo(row[72..104]);
                embedding.CopyTo(row[104..112]);
                style.CopyTo(row[112..]);
                frame++;
            }
        }
        return context;
    }

    private static void EncodePhase(float value, Span<float> output)
    {
        ReadOnlySpan<float> phases = [MathF.PI / 2, 0, -MathF.PI / 2, -MathF.PI];
        float angle = value * MathF.Tau;
        for (int k = 0; k < phases.Length; k++)
            output[k] = (float)(MathF.Cos(angle + phases[k]) * 0.5 + 0.5);
    }

    private static float[] BuildControls(float offset)
    {
        float[] controls = new float[128];
        for (int i = 0; i < 32; i++)
        {
            float frequency = float.Exp2(i * (-26.575424f / 64));
            float a = 64f * 0.995f * frequency, b = 64f * offset * frequency;
            controls[i] = MathF.Sin(a);
            controls[i + 32] = MathF.Cos(a);
            controls[i + 64] = MathF.Sin(b);
            controls[i + 96] = MathF.Cos(b);
        }
        return controls;
    }
}
