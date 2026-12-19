using System.Globalization;
using static OpenSV.Guard;

namespace OpenSV;

internal sealed class Options
{
    // Keep the command grammar and the help output in one place. The training UI
    // probes "dataset condition --help" for the --phrase-seconds option.
    static readonly Dictionary<string, string> Usage = new()
    {
        ["dataset check"] = "--project SVP_OR_VSQX --audio WAV [--json]",
        ["dataset condition"] = "--voice VOICE --project SVP --output DIR [--language LANG] [--dictionary DICT] [--phrase-seconds N]",
        ["dataset capture"] = "--voice VOICE --teacher VOICE --train-project SVP --validation-project SVP --output DIR [--audio] [--language LANG] [--dictionary DICT] [--seed N] [--python PYTHON]",
        ["render"] = "--voice VOICE --project SVP --language LANG --pitch-mode natural|notes --output WAV [--dictionary DICT] [--seed N]",
        ["voice-export"] = "--voice VOICE --model DNNI --output NOFS",
        ["inspect"] = "--model DNNI",
        ["dnni-run"] = "--model DNNI --input F32 --frames N --channels N --output F32 [--root N] [--condition F32] [--condition-channels N] [--condition-frames N]",
        ["acoustic-features"] = "--model DNNI --input JSON --output DIR [--language LANG] [--seed N]",
        ["vocoder"] = "--model DNNI --input F32 --frames N --output WAV",
        ["train"] = "--model DNNI --dataset JSON --output DIR [--vocoder DNNI] [--scope acoustic|embeddings] [--device cpu|cuda|mps] [--steps N] [--seconds N] [--threads N] [--save-every N] [--lr RATE] [--seed N] [--loss mel_v1|multiresolution_stft_v1] [--embed-steps N] [--embed-lr RATE] [--cosine] [--resume] [--python PYTHON]",
        ["train-components"] = "--voice VOICE --teacher VOICE --traces DIR --output DIR [--acoustic-model DNNI] [--steps N] [--seconds N] [--threads N] [--lr RATE] [--resume] [--python PYTHON]"
    };

    readonly Dictionary<string, string?> values = new();
    public string Command { get; }

    Options(string command) => Command = command;

    public static Options? Parse(string[] args)
    {
        if (args.Length > 0 && args[0] is "--version" or "-V")
        {
            Console.WriteLine("opensv-cs 0.3.0");
            return null;
        }
        int parts = args.Length > 0 && args[0] == "dataset" ? 2 : 1;
        string command = string.Join(' ', args.Take(parts));
        if (args.Length < parts || args.Any(s => s is "--help" or "-h"))
        {
            Console.WriteLine("OpenSV C# • 0.3.0");
            foreach (var (key, line) in Usage)
                if (!Usage.ContainsKey(command) || key == command)
                    Console.WriteLine($"opensv-cs {key} {line}");
            Require(args.Length >= parts, "command required");
            return null;
        }

        Require(Usage.TryGetValue(command, out string? usage), $"unknown command '{command}', see --help");
        var spec = usage.Split(' ');
        var options = new Options(command);
        for (int i = parts; i < args.Length; i++)
        {
            var pair = args[i].Split('=', 2);
            string option = pair[0];
            Require(option.StartsWith("--") && !option.Contains(']') && option.Length > 2, $"expected option, got {option}");
            int index = Array.FindIndex(spec, part => part.Trim('[', ']') == option);
            Require(index >= 0, $"unknown option {option} for {command}");
            string? value = null;
            if (spec[index].EndsWith(']'))
            {
                Require(pair.Length == 1, $"{option} takes no value");
            }
            else
            {
                if (pair.Length == 2) value = pair[1];
                else
                {
                    Require(++i < args.Length && !args[i].StartsWith("--"), $"{option} requires a value");
                    value = args[i];
                }
                string choices = spec[index + 1].TrimEnd(']');
                Require(!choices.Contains('|') || choices.Split('|').Contains(value), $"{option} expects {choices}");
            }
            Require(options.values.TryAdd(option[2..], value), $"duplicate option {option}");
        }
        foreach (string token in spec.Where(s => s.StartsWith("--")))
            Require(options.Has(token[2..]), $"missing {token}");
        return options;
    }

    public bool Has(string key) => values.ContainsKey(key);
    public string? Get(string key) => values.GetValueOrDefault(key);
    public string this[string key] => Get(key) ?? throw new InvalidDataException($"missing --{key}");
    public int Number(string key, int? fallback = null)
    {
        if (fallback.HasValue && !Has(key)) return fallback.Value;
        Require(int.TryParse(this[key], NumberStyles.None, CultureInfo.InvariantCulture, out int n), $"invalid --{key}");
        return n;
    }
    public uint Unsigned(string key, uint fallback)
    {
        if (!Has(key)) return fallback;
        Require(uint.TryParse(this[key], NumberStyles.None, CultureInfo.InvariantCulture, out uint n), $"invalid --{key}");
        return n;
    }
    public double Real(string key, double fallback)
    {
        if (!Has(key)) return fallback;
        Require(double.TryParse(this[key], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                && double.IsFinite(n), $"invalid --{key}");
        return n;
    }
    public uint Seed => Unsigned("seed", 5489);

    public IEnumerable<string> BackendArgs()
    {
        foreach (var (key, value) in values)
        {
            if (key == "python") continue;
            yield return "--" + key;
            if (value != null) yield return value;
        }
    }
}
