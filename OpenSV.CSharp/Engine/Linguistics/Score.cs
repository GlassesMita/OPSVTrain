using System.Text.Json;

namespace OpenSV;

internal sealed record Phrase(TimedPhoneme[] Phones, float[] LogF0, double Start, float Gain);

internal static class Score
{
    const double Quarter = 705600000.0;
    const double PhraseGap = 0.2;
    sealed record Tempo(long Position, double Bpm);
    sealed record TimeMap(Tempo[] Tempo);
    sealed record Project(TimeMap Time, Track[] Tracks);
    sealed record Track(Group MainGroup, JsonElement[]? Groups = null, Reference? MainRef = null, Mixer? Mixer = null);
    sealed record Reference(long BlickOffset = 0, int PitchOffset = 0);
    sealed record Mixer(float GainDecibel = 0, float Pan = 0, bool Mute = false, bool Solo = false);
    sealed record Group(Note[] Notes);
    sealed record Note(long Onset, long Duration, int Pitch, string Lyrics = "", string Phonemes = "")
    {
        public bool? Marker => string.IsNullOrWhiteSpace(Phonemes) ? Lyrics.Trim() switch
        {
            "+" or "＋" => true,
            "-" or "－" or "ー" => false,
            _ => null
        } : null;
    }
    sealed record PlacedNote(Note Note, double Start, double End, int Pitch);
    sealed record RenderNote(double Start, double End, int Pitch, string[][] Syllables);

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    static double Seconds(Tempo[] tempos, long position)
    {
        double elapsed = 0;
        var previous = tempos[0];
        for (int i = 1; i < tempos.Length && tempos[i].Position <= position; i++)
        {
            elapsed += (tempos[i].Position - previous.Position) / Quarter * 60 / previous.Bpm;
            previous = tempos[i];
        }
        return elapsed + (position - previous.Position) / Quarter * 60 / previous.Bpm;
    }

    public static float LogPitch(double midi) => (float)(Math.Log(440) + (midi - 69) * Math.Log(2) / 12);

    static List<RenderNote> PrepareNotes(Track track, Tempo[] tempo, Pronunciation dict)
    {
        var reference = track.MainRef ?? new();
        var notes = track.MainGroup.Notes.Select(n =>
        {
            long onset = checked(n.Onset + reference.BlickOffset);
            long end = checked(onset + n.Duration);
            int pitch = checked(n.Pitch + reference.PitchOffset);
            Require(onset >= 0 && n.Duration > 0 && pitch is >= 0 and <= 127, "invalid note");
            return new PlacedNote(n, Seconds(tempo, onset), Seconds(tempo, end), pitch);
        }).OrderBy(n => n.Start).ToArray();

        var result = new List<RenderNote>();
        var pending = new Queue<string[]>();
        int extensions = 0;
        for (int i = 0; i < notes.Length; i++)
        {
            var current = notes[i];
            bool connected = i > 0 && current.Start - notes[i - 1].End < PhraseGap;
            Require(i == 0 || notes[i - 1].End <= current.Start + 1e-9, "overlapping notes in a track");
            string[][] syllables;
            switch (current.Note.Marker)
            {
                case false:
                    string? phone = connected ? result[^1].Syllables[^1].LastOrDefault(dict.Sustainable) : null;
                    Require(phone != null, "sustain marker has no preceding sustainable phoneme");
                    syllables = [[phone]];
                    break;
                case true:
                    Require(connected && extensions > 0 && pending.Count > 0, "syllable continuation has no remaining syllable");
                    extensions--;
                    syllables = extensions == 0 ? pending.ToArray() : [pending.Dequeue()];
                    break;
                default:
                    var reading = dict.Resolve(current.Note.Lyrics, current.Note.Phonemes);
                    // '+' consumes another syllable. Sustains can appear between continuations.
                    extensions = 0;
                    for (int j = i + 1; j < notes.Length && notes[j].Note.Marker is bool consumes; j++)
                    {
                        if (notes[j].Start - notes[j - 1].End >= PhraseGap) break;
                        if (consumes) extensions++;
                    }
                    Require(extensions < reading.Length, $"too many syllable continuation markers for '{current.Note.Lyrics}'");
                    pending = new Queue<string[]>(reading);
                    syllables = extensions == 0 ? reading : [pending.Dequeue()];
                    break;
            }
            result.Add(new(current.Start, current.End, current.Pitch, syllables));
        }
        return result;
    }

    public static List<Phrase> Prepare(string path, Voice voice, string language, string? dictionary,
        double limit = 30, bool natural = false, uint seed = 0)
    {
        Require(limit is >= 1 and <= 30, "invalid phrase limit");
        var project = JsonSerializer.Deserialize<Project>(File.ReadAllText(path).TrimEnd('\0'), Json)
            ?? throw new InvalidDataException("invalid SVP");
        var tempo = project.Time.Tempo;
        Require(tempo.Length > 0 && tempo[0].Position == 0 && tempo.All(t => double.IsFinite(t.Bpm) && t.Bpm > 0)
            && tempo.Skip(1).Select((t, i) => t.Position > tempo[i].Position).All(b => b), "invalid tempo map");
        var dict = Pronunciation.Load(dictionary, language);
        bool solo = project.Tracks.Any(t => t.Mixer?.Solo == true);
        var result = new List<Phrase>();
        foreach (var track in project.Tracks)
        {
            var mixer = track.Mixer ?? new();
            if (mixer.Mute || (solo && !mixer.Solo)) continue;
            Require(track.Groups is null or { Length: 0 }, "flatten referenced groups before rendering");
            Require(mixer.Pan == 0, "nonzero pan is not supported by the mono renderer");
            Require(float.IsFinite(mixer.GainDecibel), "invalid mixer gain");
            float gain = MathF.Pow(10, mixer.GainDecibel / 20);
            var notes = PrepareNotes(track, tempo, dict);
            for (int first = 0; first < notes.Count;)
            {
                int end = first + 1;
                while (end < notes.Count && notes[end].Start - notes[end - 1].End < PhraseGap
                       && notes[end].End - notes[first].Start < limit) end++;
                double start = notes[first].Start - 0.1;
                double finish = notes[end - 1].End + 0.1;
                Require(finish - start <= 30.2 && finish <= 600, "render exceeds 30-second phrase / 10-minute project limits");

                var syllables = new List<Syllable> { new(language, ["sil"], 0.1, notes[first].Pitch) };
                double previous = notes[first].Start;
                for (int i = first; i < end; i++)
                {
                    var n = notes[i];
                    if (n.Start - previous > 1e-9)
                        syllables.Add(new(language, ["sil"], n.Start - previous, n.Pitch));
                    foreach (var phones in n.Syllables)
                        syllables.Add(new(language, phones, (n.End - n.Start) / n.Syllables.Length, n.Pitch));
                    previous = n.End;
                }
                syllables.Add(new(language, ["sil"], 0.1, notes[end - 1].Pitch));
                var timed = voice.Timing.Predict(syllables);
                var pitch = new float[timed.Sum(p => p.Frames)];
                int note = first;
                for (int f = 0; f < pitch.Length; f++)
                {
                    double time = start + f * 0.005;
                    while (note + 1 < end && time >= notes[note + 1].Start) note++;
                    pitch[f] = LogPitch(notes[note].Pitch);
                }
                if (natural) pitch = Pitch.Naturalize(pitch, unchecked(seed + (uint)result.Count));
                result.Add(new(timed, pitch, start, gain));
                first = end;
            }
        }
        Require(result.Count > 0, "empty project");
        return result;
    }

    public static float[] Render(Voice voice, List<Phrase> phrases, uint seed)
    {
        var output = new List<float>();
        foreach (var phrase in phrases)
        {
            var acoustic = voice.Acoustic.Run(phrase.Phones, phrase.LogF0, seed);
            var samples = voice.Vocoder.Render(acoustic.Decoded);
            int offset = checked((int)Math.Round(phrase.Start * voice.Vocoder.SampleRate, MidpointRounding.AwayFromZero));
            int length = checked(offset + samples.Length);
            if (length > output.Count) output.AddRange(new float[length - output.Count]);
            for (int i = Math.Max(-offset, 0); i < samples.Length; i++)
                output[offset + i] += samples[i] * phrase.Gain;
        }
        Require(output.TrueForAll(float.IsFinite), "nonfinite audio");
        return output.ToArray();
    }
}
