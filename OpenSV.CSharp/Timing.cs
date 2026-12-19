namespace OpenSV;

internal sealed record Syllable(string Language, string[] Phones, double Seconds, int Pitch);

internal sealed class Timing
{
    private readonly record struct Phone(
        string Language, string Symbol, int LanguageIndex, int Unified, bool Nucleus);
    private sealed record Interval(List<Phone> Phones, double Seconds, int Pitch);

    private readonly PhoneSet[] sets;
    private readonly PhoneSet unified;
    private readonly Normalizer input, output;
    private readonly Matrix language, phone, position;
    private readonly float[] voice;
    private readonly Network network;
    private readonly int min, max;

    public static Timing Load(Model model) => new(model);

    private Timing(Model model)
    {
        int[] children = model.Nodes[0].Children;
        Require(children.Length == 6, "unsupported duration model");
        var front = model.Nodes[children[0]];
        int[] f = front.Children;
        Require(f.Length == 4, "duration frontend mismatch");

        Matrix Embedding(int index)
        {
            var node = model.Nodes[index];
            Require(node.Kind == "modl4" && node.Children.Length == 1, "invalid embedding");
            return model.Matrix(node.Children[0]);
        }

        sets = Array.ConvertAll(model.Nodes[f[0]].Children, i => PhoneSet.Load(model, i));
        unified = PhoneSet.Load(model, f[1]);
        input = Normalizer.Load(model, f[2]);
        output = Normalizer.Load(model, f[3]);
        network = Network.Load(model, children[1]);
        language = Embedding(children[2]);
        phone = Embedding(children[3]);
        position = Embedding(children[4]);
        voice = model.Vector(children[5]);
        min = unchecked((int)Model.U32At(front.Payload, 0));
        max = unchecked((int)Model.U32At(front.Payload, 4));
        Require(voice.Length == 128 && language.Rows == 32 && phone.Rows == 32 &&
                position.Rows == 16 && position.Cols == 8 && min < max,
                "invalid timing embedding dimensions");
    }

    public TimedPhoneme[] Predict(IReadOnlyList<Syllable> syllables)
    {
        Require(syllables.Count is > 0 and <= 4096, "invalid syllable count");
        var intervals = new List<Interval>(syllables.Count);
        int count = 0;
        foreach (var s in syllables)
        {
            Require(double.IsFinite(s.Seconds) && s.Seconds > 0 && s.Pitch is >= 0 and <= 127 &&
                    s.Phones.Length > 0, "invalid syllable");
            Require(s.Phones.Length <= 4096 - count, "too many phonemes");
            count += s.Phones.Length;
            int lang = PhoneSet.LanguageIndex(sets, s.Language);
            var set = sets[lang];
            var phones = new List<Phone>(s.Phones.Length);
            foreach (string symbol in s.Phones)
            {
                int i = set.Index(symbol);
                phones.Add(new Phone(s.Language, symbol, lang, unified.Index(set.Unified[i]),
                    set.Categories[i] is "vowel" or "diphthong"));
            }

            // Anchor the first vowel to the beat by moving its onset into the preceding interval.
            int onset = phones.FindIndex(p => p.Nucleus);
            if (intervals.Count > 0 && onset > 0)
            {
                intervals[^1].Phones.AddRange(phones.GetRange(0, onset));
                phones.RemoveRange(0, onset);
            }
            intervals.Add(new Interval(phones, s.Seconds, s.Pitch));
        }

        var aligned = SplitNuclei(intervals);
        var features = EncodeIntervals(aligned, count);
        var predicted = output.Denormalize(network.Run(features));
        Require(predicted.Channels == 1 && predicted.Frames == count, "timing output mismatch");
        return DistributeFrames(aligned, predicted.Data);
    }

    private static List<Interval> SplitNuclei(List<Interval> intervals)
    {
        var aligned = new List<Interval>(intervals.Count);
        foreach (var interval in intervals)
        {
            var phones = interval.Phones;
            int count = phones.Count(p => p.Nucleus);
            if (count <= 1)
            {
                aligned.Add(interval);
                continue;
            }

            // Split before each nucleus after the first, preserving all consonants in order.
            double length = interval.Seconds / count;
            int begin = 0;
            int first = phones.FindIndex(p => p.Nucleus);
            for (int i = first + 1; i <= phones.Count; i++)
            {
                if (i < phones.Count && !phones[i].Nucleus)
                    continue;
                aligned.Add(new Interval(phones.GetRange(begin, i - begin), length, interval.Pitch));
                begin = i;
            }
        }
        return aligned;
    }

    private Tensor EncodeIntervals(List<Interval> aligned, int count)
    {
        float[] durations = aligned.Select(i => (float)Math.Log(i.Seconds + 0.01f)).ToArray();
        var normalized = input.Normalize(new Tensor(aligned.Count, 1, durations), false);
        var features = Tensor.Zeros(count, 272);
        int frame = 0;
        for (int i = 0; i < aligned.Count; i++)
        {
            var interval = aligned[i];
            for (int j = 0; j < interval.Phones.Count; j++)
            {
                var p = interval.Phones[j];
                var row = features.Row(frame++);
                phone.Column(p.Unified).CopyTo(row[..32]);
                language.Column(p.LanguageIndex).CopyTo(row[32..64]);
                position.Column(Math.Min(j, 7)).CopyTo(row[64..80]);
                position.Column(Math.Min(interval.Phones.Count - j - 1, 7)).CopyTo(row[80..96]);
                Encode(normalized.Data[i], row[96..128]);
                Encode((float)(interval.Pitch - min) / (max - min), row[128..144]);
                voice.CopyTo(row[144..]);
            }
        }
        return features;
    }

    private static void Encode(float value, Span<float> destination)
    {
        int half = destination.Length / 2;
        for (int i = 0; i < half; i++)
        {
            float angle = value * float.Exp2(i * -26.575424f / destination.Length);
            destination[i] = MathF.Sin(angle);
            destination[i + half] = MathF.Cos(angle);
        }
    }

    private static TimedPhoneme[] DistributeFrames(List<Interval> aligned, float[] predictions)
    {
        var result = new TimedPhoneme[predictions.Length];
        int first = 0, boundary = 0;
        double seconds = 0;
        foreach (var interval in aligned)
        {
            var values = predictions.AsSpan(first, interval.Phones.Count);
            // Float weights and accumulated double time both matter at 5 ms boundaries.
            float sum = 0;
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = MathF.Exp(values[i]);
                sum += values[i];
            }
            float reciprocal = 1f / sum;
            for (int i = 0; i < values.Length; i++)
            {
                var p = interval.Phones[i];
                float duration = (float)((values[i] * reciprocal) * interval.Seconds);
                Require(float.IsFinite(duration) && duration > 0, "invalid predicted duration");
                seconds += duration;
                int next = Math.Max(checked((int)(seconds / 0.005f)), checked(boundary + 1));
                result[first + i] = new TimedPhoneme(p.Language, p.Symbol, next - boundary);
                boundary = next;
            }
            first += interval.Phones.Count;
        }
        return result;
    }
}
