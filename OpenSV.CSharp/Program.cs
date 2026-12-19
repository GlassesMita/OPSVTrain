using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using static OpenSV.Guard;

namespace OpenSV;

internal static class Program
{
    static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            Require(BitConverter.IsLittleEndian, "little-endian platform required");
            if (Options.Parse(args) is { } options) Execute(options);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Error: {e.Message}");
            return 1;
        }
    }

    static void Execute(Options o)
    {
        switch (o.Command)
        {
            case "dataset check":
                Dataset.Check(o["project"], o["audio"], o.Has("json"));
                break;
            case "dataset condition":
                Samples.Condition(o["voice"], o["project"], o["output"], o.Get("language") ?? "mandarin",
                    o.Get("dictionary"), o.Real("phrase-seconds", 8));
                break;
            case "dataset capture":
                Samples.Capture(o["voice"], o["teacher"], o["train-project"], o["validation-project"],
                    o["output"], o.Get("language") ?? "mandarin", o.Get("dictionary"), o.Seed, o.Has("audio"));
                Python(o, "opensv_train.capture", ["--output", o["output"]]);
                break;
            case "train":
            case "train-components":
                foreach (string key in new[] { "steps", "seconds", "threads", "save-every" })
                    Require(o.Unsigned(key, 1) > 0, "training limits must be positive");
                if (o.Has("lr"))
                    Require(o.Real("lr", 0) is > 0 and < 1, "learning rate must be between 0 and 1");
                if (o.Command == "train")
                {
                    Require(File.Exists(o["model"]), "model file does not exist");
                    Require(File.Exists(o["dataset"]), "dataset manifest does not exist");
                    _ = o.Seed;
                    _ = o.Unsigned("embed-steps", 0);
                    _ = o.Real("embed-lr", 0.003);
                    Python(o, "opensv_train", o.BackendArgs());
                }
                else Python(o, "opensv_train.components", o.BackendArgs());
                break;
            case "voice-export":
                VoiceFiles.Export(o["voice"], o["model"], o["output"]);
                Console.WriteLine(o["output"]);
                break;
            case "render":
            {
                RequireNew(o["output"]);
                var clock = Stopwatch.StartNew();
                var voice = Voice.Load(o["voice"]);
                var phrases = Score.Prepare(o["project"], voice, o["language"], o.Get("dictionary"),
                    natural: o["pitch-mode"] == "natural", seed: o.Seed);
                var samples = Score.Render(voice, phrases, o.Seed);
                Wave.Write(o["output"], samples, voice.Vocoder.SampleRate);
                Console.WriteLine($"samples={samples.Length} sample_rate={voice.Vocoder.SampleRate} elapsed_ms={clock.ElapsedMilliseconds}");
                break;
            }
            case "inspect":
            {
                var m = Model.Read(o["model"]);
                Console.WriteLine(JsonSerializer.Serialize(new { version = m.Version, nodes = m.Nodes.Length, root = m.Nodes[0].Kind }));
                break;
            }
            case "dnni-run":
            {
                RequireNew(o["output"]);
                var network = Network.Load(Model.Read(o["model"]), o.Number("root", 0));
                var x = TensorFile.Read(o["input"], o.Number("frames"), o.Number("channels"));
                var cond = o.Get("condition") is { } file
                    ? TensorFile.Read(file, o.Number("condition-frames", x.Frames), o.Number("condition-channels"))
                    : null;
                var y = network.Run(x, cond);
                TensorFile.Write(o["output"], y);
                Console.WriteLine($"frames={y.Frames} channels={y.Channels}");
                break;
            }
            case "vocoder":
            {
                RequireNew(o["output"]);
                var vocoder = Vocoder.Load(Model.Read(o["model"]));
                var x = TensorFile.Read(o["input"], o.Number("frames"), 72);
                var clock = Stopwatch.StartNew();
                var samples = vocoder.Render(x);
                Wave.Write(o["output"], samples, vocoder.SampleRate);
                Console.WriteLine($"samples={samples.Length} elapsed_ms={clock.ElapsedMilliseconds}");
                break;
            }
            case "acoustic-features":
                AcousticFeatures(o);
                break;
            default:
                throw new InvalidDataException("unknown command");
        }
    }

    static void AcousticFeatures(Options o)
    {
        string output = o["output"];
        RequireNew(output);
        using var json = JsonDocument.Parse(File.ReadAllBytes(o["input"]));
        var phones = new List<TimedPhoneme>();
        var pitch = new List<float>();
        foreach (var p in json.RootElement.GetProperty("phonemes").EnumerateArray())
        {
            int frames = p.GetProperty("frames").GetInt32();
            double midi = p.GetProperty("midi").GetDouble();
            var symbol = p.GetProperty("symbol").GetString();
            Require(frames is > 0 and <= 4000 && midi is >= 0 and <= 127 && symbol != null, "invalid phoneme input");
            Require(pitch.Count + frames <= 32768, "acoustic frame limit");
            phones.Add(new(o.Get("language") ?? "japanese", symbol, frames));
            pitch.AddRange(Enumerable.Repeat(Score.LogPitch(midi), frames));
        }
        var model = AcousticModel.Load(Model.Read(o["model"]));
        var clock = Stopwatch.StartNew();
        var y = model.Run(phones, pitch.ToArray(), o.Seed);
        Directory.CreateDirectory(output);
        TensorFile.Write(Path.Combine(output, "context.f32"), y.Context);
        TensorFile.Write(Path.Combine(output, "noise.f32"), y.Noise);
        TensorFile.Write(Path.Combine(output, "target.f32"), y.Normalized);
        TensorFile.Write(Path.Combine(output, "acoustic.f32"), y.Decoded);
        Console.WriteLine($"frames={y.Normalized.Frames} elapsed_ms={clock.ElapsedMilliseconds}");
    }

    static void Python(Options o, string module, IEnumerable<string> args)
    {
        // The existing Python package owns the optimizer, device selection,
        // checkpointing and training defaults, as in the upstream CLI.
        var start = new ProcessStartInfo(o.Get("python") ?? "python") { UseShellExecute = false };
        start.Environment["PYTHONUTF8"] = "1";
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add(module);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("cannot start Python backend");
        process.WaitForExit();
        Require(process.ExitCode == 0, $"{module} exited with code {process.ExitCode}");
    }
}
