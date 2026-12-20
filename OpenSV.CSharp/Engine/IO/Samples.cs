using System.Text.Json;

namespace OpenSV;

// Files consumed by the opensv_train.prepare and opensv_train.capture Python modules.
internal static class Samples
{
    private static readonly JsonSerializerOptions MetadataFormat = new() { WriteIndented = true };

    public static void Condition(string voice, string project, string output, string language,
        string? dictionary, double phraseSeconds)
    {
        Require(phraseSeconds is >= 1 and <= 30, "invalid phrase limit");
        // prepare.py creates this directory and its project.svp before invoking the engine.
        string jsonPath = Path.Combine(output, "conditioning.json");
        RequireNew(jsonPath);
        RequireNew(Path.Combine(output, "base_model.dnni"));
        RequireNew(Path.Combine(output, "pitch_model.dnni"));

        var files = VoiceFiles.Read(voice);
        var source = Voice.Load(files);
        var phrases = Score.Prepare(project, source, language, dictionary, phraseSeconds);
        var features = source.Acoustic.Features;
        var conditions = phrases.Select(phrase =>
        {
            var phones = features.Encode(phrase.Phones);
            // Each phrase starts the same noise stream, including after a phrase limit split.
            var rng = new Gaussian(5489);
            var noise = new float[phrase.LogF0.Length * 4];
            for (int i = 0; i < noise.Length; i++)
                noise[i] = rng.Sample();
            return new
            {
                start = phrase.Start,
                phones = JsonFloats(phones.Data),
                counts = phrase.Phones.Select(p => p.Frames),
                languages = phrase.Phones.Select(p => features.LanguageIndex(p.Language)),
                noise = JsonFloats(noise),
                log_f0 = JsonFloats(phrase.LogF0)
            };
        }).ToArray();

        Directory.CreateDirectory(output);
        WriteModels(output, files, true);
        using var stream = CreateFile(jsonPath);
        JsonSerializer.Serialize(stream, new { sample_rate = source.Vocoder.SampleRate, phrases = conditions });
    }

    public static void Capture(string voice, string teacher, string trainProject, string validationProject,
        string output, string language, string? dictionary, uint seed, bool audio)
    {
        RequireNew(output);
        Require(!File.ReadAllBytes(trainProject).AsSpan().SequenceEqual(File.ReadAllBytes(validationProject)),
            "training and validation projects must differ");
        var files = VoiceFiles.Read(voice);
        var source = Voice.Load(files);
        var target = Voice.Load(teacher);
        Require(!audio || source.Vocoder.SampleRate == target.Vocoder.SampleRate, "sample rates differ");

        // Use the student's timing for both models so their targets line up frame by frame.
        var train = Score.Prepare(trainProject, source, language, dictionary);
        var validation = Score.Prepare(validationProject, source, language, dictionary);
        Directory.CreateDirectory(output);
        WriteModels(output, files, audio);
        WriteSplit("train", train);
        WriteSplit("validation", validation);

        void WriteSplit(string split, List<Phrase> phrases)
        {
            for (int i = 0; i < phrases.Count; i++)
            {
                string name = $"{split}-{i:D4}";
                string directory = Path.Combine(output, name);
                RequireNew(directory);
                Directory.CreateDirectory(directory);
                WriteSample(directory, split, phrases[i], source, target, seed, audio);
                Console.Error.WriteLine($"captured {name}: {phrases[i].LogF0.Length} frames");
            }
        }
    }

    private static void WriteSample(string directory, string split, Phrase phrase, Voice source,
        Voice teacher, uint seed, bool audio)
    {
        var features = source.Acoustic.Features;
        var baseline = source.Acoustic.Run(phrase.Phones, phrase.LogF0, seed);
        var prediction = teacher.Acoustic.Run(phrase.Phones, phrase.LogF0, seed);
        Require(baseline.Noise.Data.AsSpan().SequenceEqual(prediction.Noise.Data), "teacher noise mismatch");
        if (audio)
        {
            var samples = teacher.Vocoder.Render(prediction.Decoded);
            Wave.Write(Path.Combine(directory, "target.wav"), samples, teacher.Vocoder.SampleRate);
        }
        else
        {
            var target = features.TargetFrom(teacher.Acoustic.Features, prediction.Normalized);
            TensorFile.Write(Path.Combine(directory, "target.f32"), target);
        }
        var phones = features.Encode(phrase.Phones);
        var pitch = features.NormalizePitch(phrase.LogF0);
        TensorFile.Write(Path.Combine(directory, "phones.f32"), phones);
        TensorFile.Write(Path.Combine(directory, "pitch.f32"), pitch);
        TensorFile.Write(Path.Combine(directory, "noise.f32"), baseline.Noise);
        TensorFile.Write(Path.Combine(directory, "baseline.f32"), baseline.Normalized);
        using var stream = CreateFile(Path.Combine(directory, "sample.json"));
        JsonSerializer.Serialize(stream, new
        {
            version = 1,
            split,
            frames = pitch.Frames,
            phone_channels = phones.Channels,
            seed,
            counts = phrase.Phones.Select(p => p.Frames),
            languages = phrase.Phones.Select(p => features.LanguageIndex(p.Language)),
            symbols = phrase.Phones.Select(p => p.Symbol),
            log_f0 = JsonFloats(phrase.LogF0),
            supervision = audio ? "audio" : "features"
        }, MetadataFormat);
    }

    private static void WriteModels(string output, VoiceFiles files, bool includeVocoder)
    {
        using (var model = CreateFile(Path.Combine(output, "base_model.dnni")))
            model.Write(files.Acoustic);
        if (includeVocoder)
        {
            using var pitch = CreateFile(Path.Combine(output, "pitch_model.dnni"));
            pitch.Write(files.Vocoder);
        }
    }

    // serde_json's Value promotes f32 to f64 before serializing. Preserve those numbers in Python.
    private static IEnumerable<double> JsonFloats(float[] values) => values.Select(v => (double)v);
}
