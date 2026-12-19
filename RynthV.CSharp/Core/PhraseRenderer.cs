using OpenSV;
using static OpenSV.Guard;

namespace RynthV;

internal static class PhraseRenderer
{
    public static IEnumerable<PhraseJob> Prepare(IReadOnlyList<SungNote> notes, double pad,
        double begin, double? limit, Controls? controls, RenderOptions options, Voice voice, CancellationToken cancel)
    {
        Require(options.PitchMode is "natural" or "notes", "音高模式只能是 natural 或 notes");
        // The same group should sound the same when another track is muted.
        uint phraseIndex = 0;
        for (int first = 0; first < notes.Count;)
        {
            cancel.ThrowIfCancellationRequested();
            int end = first + 1;
            while (end < notes.Count && notes[end].Start - notes[end - 1].End < 0.2
                && notes[end].End - notes[first].Start < 30) end++;
            var head = notes[first];
            var tail = notes[end - 1];
            double start = head.Start - pad;
            Require(tail.End - head.Start <= 30, "单个音符长度不能超过 30 秒");
            if (tail.End + pad > begin && (limit == null || start < limit))
            {
                Require(start < 600, "混音时长上限为 10 分钟");
                var syllables = new List<Syllable> { new(head.Language, ["sil"], pad, head.Key) };
                double previous = head.Start;
                for (int i = first; i < end; i++)
                {
                    var n = notes[i];
                    if (n.Start - previous > 1e-9)
                        syllables.Add(new(n.Language, ["sil"], n.Start - previous, n.Key));
                    foreach (var phones in n.Syllables)
                        syllables.Add(new(n.Language, phones, (n.End - n.Start) / n.Syllables.Length, n.Key));
                    previous = n.End;
                }
                syllables.Add(new(tail.Language, ["sil"], pad, tail.Key));
                var performance = new Performance(notes, first, end, start);
                var timed = performance.Predict(voice.Timing, syllables);
                var steps = new float[timed.Sum(p => p.Frames)];
                int note = first;
                for (int i = 0; i < steps.Length; i++)
                {
                    double time = start + i * 0.005;
                    while (note + 1 < end && time >= notes[note + 1].Start) note++;
                    steps[i] = Score.LogPitch(notes[note].Pitch);
                }
                float[] pitch = options.PitchMode == "natural"
                    ? Pitch.Naturalize(steps, unchecked(options.Seed + phraseIndex),
                        performance.Vibrato(controls?.Vibrato(start, steps.Length), steps.Length)) : steps;
                performance.ShapePitch(pitch, steps);
                var frames = controls?.Apply(start, pitch);
                yield return new(voice, options.Seed, performance, timed, pitch, frames, start, begin, limit);
            }
            phraseIndex++;
            first = end;
        }
    }
}

internal sealed record PhraseJob(Voice Voice, uint Seed, Performance Performance, TimedPhoneme[] Phones,
    float[] Pitch, VoiceFrame[]? Controls, double Start, double Begin, double? Limit)
{
    public int SampleCount => checked(Pitch.Length * Voice.Vocoder.Hop);
    public int Rate => Voice.Vocoder.SampleRate;
    private Vocoder.ResponseFilter? Response() =>
        Controls == null ? null : new SpectralControls(Rate, Controls).Apply;

    public void Render(AudioMix mix, Mixer mixer, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var acoustic = Performance.Acoustic(Voice.Acoustic, Phones, Pitch, Seed);
        cancel.ThrowIfCancellationRequested();
        var samples = Voice.Vocoder.Render(acoustic.Decoded, Response());
        mix.AddVoice(samples, Start, Begin, Limit, mixer, cancel);
    }

    public IEnumerable<float[]> Stream(CancellationToken cancel) =>
        Voice.Vocoder.Stream(Performance.Stream(Voice.Acoustic, Phones, Pitch, Seed), Response(), cancel);
}
