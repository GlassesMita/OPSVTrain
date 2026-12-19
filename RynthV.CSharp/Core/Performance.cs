using OpenSV;
using static OpenSV.Guard;

namespace RynthV;

/// <summary>Per-phrase controls shared by file rendering and progressive playback.</summary>
internal sealed partial class Performance(IReadOnlyList<SungNote> notes, int first, int end, double start)
{
    private TimedPhoneme[] phones = [];
    private RetakeSeeds[] phoneSeeds = [];
    internal ReadOnlySpan<RetakeSeeds> PhoneSeeds => phoneSeeds;

    public TimedPhoneme[] Predict(Timing timing, IReadOnlyList<Syllable> syllables)
    {
        phones = timing.Predict(syllables);
        // Timing moves consonants into the preceding interval but keeps the
        // original phoneme order. Assign by count, never by the resulting onset.
        phoneSeeds = new RetakeSeeds[phones.Length];
        int index = 1; // leading context silence
        for (int i = first; i < end; i++)
        {
            var note = notes[i];
            if (i > first && note.Start - notes[i - 1].End > 1e-9) index++;
            int count = note.Syllables.Sum(s => s.Length);
            Require(index + count < phones.Length, "音素与重录参数长度不匹配");
            Array.Fill(phoneSeeds, note.Seeds, index, count);
            index += count;
        }
        Require(index == phones.Length - 1, "音素时值与乐谱不匹配");
        AdjustDurations();
        return phones;
    }

    // SV1 has no learned duration retake head. Perturb the shared boundary
    // locally by up to 20 ms, conserving the phrase length and at least one
    // frame per phone. Even a single vowel can borrow from its adjacent pad.
    private void AdjustDurations()
    {
        for (int i = 1; i < phones.Length; i++)
        {
            uint a = phoneSeeds[i - 1].Duration, b = phoneSeeds[i].Duration;
            if (a == 0 && b == 0) continue;
            var left = phones[i - 1];
            var right = phones[i];
            uint seed = RetakeSeeds.Context($"duration{a}_{b}_{left.Symbol}_{right.Symbol}");
            double value = new Gaussian(seed).Sample();
            int room = (value < 0 ? left.Frames : right.Frames) - 1;
            if (room <= 0) continue;
            int limit = Math.Clamp(room / 5, 1, 4);
            int delta = Math.Clamp((int)Math.Round(Math.Abs(value) * limit), 1, limit);
            if (value < 0) delta = -delta;
            phones[i - 1] = left with { Frames = left.Frames + delta };
            phones[i] = right with { Frames = right.Frames - delta };
        }
    }

    public AcousticOutput Acoustic(AcousticModel model, TimedPhoneme[] timed, float[] pitch, uint seed) =>
        model.Run(timed, pitch, seed, TimbreSeeds(model.Features, timed));

    public FrameStream Stream(AcousticModel model, TimedPhoneme[] timed, float[] pitch, uint seed) =>
        model.Stream(timed, pitch, seed, TimbreSeeds(model.Features, timed));

    private uint?[]? TimbreSeeds(AcousticFeatures features, TimedPhoneme[] timed)
    {
        Require(timed.Length == phoneSeeds.Length, "音色重录与音素时钟不匹配");
        if (!Array.Exists(phoneSeeds, s => s.Timbre != 0)) return null;
        var normalized = features.Encode(timed);
        var seeds = new uint?[timed.Length];
        string previous = "", beforePrevious = "";
        for (int i = 0; i < timed.Length; i++)
        {
            // Native SV1 takes the first positive argmax of the normalized
            // unified categories, omitting the final duration channel.
            var row = normalized.Row(i);
            int id = 0;
            float max = 0;
            for (int c = 0; c < row.Length - 1; c++)
                if (row[c] > max) (id, max) = (c, row[c]);
            int local = unchecked((int)phoneSeeds[i].Timbre);
            if (local != 0)
                seeds[i] = RetakeSeeds.Context($"{previous}_{beforePrevious}_{id}_{local}0");
            beforePrevious = previous;
            previous = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return seeds;
    }
}
