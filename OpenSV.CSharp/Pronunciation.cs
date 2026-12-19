using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSV;

// One dictionary entry is a sequence of syllables, each containing one or more phones.
internal sealed class Pronunciation(string language)
{
    readonly Dictionary<string, string[][]> entries = new();
    DirectoryLexicon? lexicon;

    static string[] Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static string Pinyin(string s) =>
        s.ToLowerInvariant().Replace("u:", "v").Replace('ü', 'v').TrimEnd('1', '2', '3', '4', '5');

    string Key(string lyrics) => language == "mandarin" ? Pinyin(lyrics.Trim()) : lyrics.Trim();

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    sealed record Custom(string? @base, Dictionary<string, Dictionary<string, string[]>> languages);

    public static Pronunciation Load(string? path, string language)
    {
        var dict = new Pronunciation(language);
        if (path == null) return dict;
        if (Directory.Exists(path))
        {
            dict.ReadDirectory(path, language);
            return dict;
        }
        var custom = JsonSerializer.Deserialize<Custom>(File.ReadAllBytes(path))
            ?? throw new InvalidDataException("invalid dictionary");
        if (custom.@base != null)
        {
            var root = Path.Combine(Path.GetDirectoryName(path) ?? ".", custom.@base);
            Require(Directory.Exists(root), "dictionary base must be a directory");
            dict.ReadDirectory(root, language);
        }
        Require(custom.languages != null, "dictionary must contain languages");
        if (custom.languages.TryGetValue(language, out var words))
        {
            foreach (var (word, readings) in words)
            {
                string key = dict.Key(word);
                Require(key.Length > 0 && readings.Length > 0, "empty dictionary entry");
                var syllables = readings.Select(Words).ToArray();
                Require(syllables.All(s => s.Length > 0), "empty dictionary syllable");
                dict.entries[key] = syllables;
            }
        }
        return dict;
    }

    void ReadDirectory(string path, string lang)
    {
        if (lang is "english" or "cantonese" or "spanish" or "korean")
        {
            lexicon = new DirectoryLexicon(path, lang);
            return;
        }
        string filename = lang switch
        {
            "japanese" => "japanese-romaji-dict.txt",
            "mandarin" => "mandarin-xsampa-dict.txt",
            _ => throw new InvalidDataException("use a JSON dictionary or explicit phonemes for this language")
        };
        foreach (var line in File.ReadLines(Path.Combine(path, filename)))
        {
            var words = Words(line);
            if (words.Length > 1 && !words[0].StartsWith('#'))
                entries[words[0]] = [words[1..]];
        }

        if (lang == "mandarin")
        {
            foreach (var line in File.ReadLines(Path.Combine(path, "cedict.txt")))
            {
                int left = line.IndexOf('[');
                if (left < 0 || line.StartsWith('#')) continue;
                int right = line.IndexOf(']', left);
                if (right < 0) continue;
                string reading = line[(left + 1)..right];
                if (Words(reading).Length == 1 && entries.TryGetValue(Pinyin(reading), out var syllables))
                    foreach (string word in Words(line[..left])) entries.TryAdd(word, syllables);
            }
            return;
        }

        var aliases = new List<(string, string[][])>();
        foreach (string file in new[] { "japanese-hira2romaji-dict.txt", "japanese-kata2romaji-dict.txt" })
        {
            string table = Path.Combine(path, file);
            if (!File.Exists(table)) continue;
            foreach (var line in File.ReadLines(table))
            {
                var pair = Words(line);
                if (pair.Length == 2 && !pair[0].StartsWith('#') && entries.TryGetValue(pair[1], out var phones))
                    aliases.Add((pair[0], phones));
            }
        }
        foreach (var (word, phones) in aliases) entries.TryAdd(word, phones);
    }

    public bool Sustainable(string phone) => lexicon?.Nuclei.Contains(phone)
        ?? (phone is "a" or "i" or "u" or "e" or "o" || language == "japanese" && phone == "N");

    public string[][] Resolve(string lyrics, string phonemes)
    {
        if (string.IsNullOrWhiteSpace(phonemes))
        {
            string key = Key(lyrics);
            if (entries.TryGetValue(key, out var value)) return value;
            if (key == "br") return [["br"]];
            if (lexicon != null) return lexicon.Resolve(key);
            throw new InvalidDataException($"no pronunciation for '{lyrics}'; supply --dictionary or explicit phonemes");
        }

        return Split(Words(phonemes), Sustainable);
    }

    internal static string[][] Split(string[] phones, Func<string, bool> nucleus)
    {
        var syllables = new List<string[]>();
        int start = 0;
        for (int i = 0; i < phones.Length; i++)
        {
            if (!nucleus(phones[i])) continue;
            syllables.Add(phones[start..(i + 1)]);
            start = i + 1;
        }
        if (syllables.Count == 0) return [phones];
        if (start < phones.Length) syllables[^1] = [.. syllables[^1], .. phones[start..]];
        return syllables.ToArray();
    }

    // RynthV's text dictionaries. Explicit phonemes and exact JSON overrides
    // are resolved first, without changing the key rules for standalone JSON.
    sealed class DirectoryLexicon
    {
        readonly string language;
        readonly Table phones = new();
        readonly Table cantonese = new();
        public HashSet<string> Nuclei { get; } = new();

        public DirectoryLexicon(string path, string language)
        {
            this.language = language;
            bool english = language == "english";
            string prefix = english ? "english-arpabet" : language + "-xsampa";
            string filename = english ? "cmudict-07b.txt" : prefix + "-dict.txt";
            foreach (var line in File.ReadLines(Path.Combine(path, prefix + "-phones.txt")))
            {
                var fields = Words(line);
                if (fields.Length >= 2 && fields[1] is "vowel" or "diphthong") Nuclei.Add(fields[0]);
            }
            Require(Nuclei.Count > 0, $"no vowel or diphthong in {prefix}-phones.txt");
            foreach (var line in File.ReadLines(Path.Combine(path, filename), english ? Encoding.Latin1 : Encoding.UTF8))
            {
                var fields = Words(line);
                if (fields.Length == 0 || fields[0][0] is '#' or ';') continue;
                string key = fields[0].ToLowerInvariant();
                if (english)
                {
                    // Compare alternatives only after removing the CMU stress digits.
                    int variant = key.IndexOf('(');
                    if (variant >= 0) key = key[..variant];
                    for (int i = 1; i < fields.Length; i++)
                        fields[i] = fields[i].TrimEnd('0', '1', '2').ToLowerInvariant();
                }
                if (key.Length > 0) phones.Add(key, fields[1..]);
            }
            if (language != "cantonese") return;
            foreach (var line in File.ReadLines(Path.Combine(path, "cedict-canto.txt")))
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                int open = line.IndexOf('['), close = line.LastIndexOf(']');
                Require(open > 0 && close > open, "invalid cedict-canto.txt entry");
                var reading = Words(line[(open + 1)..close]).Select(Jyutping).ToArray();
                foreach (string key in Words(line[..open])) cantonese.Add(key, reading);
            }
        }

        static string Jyutping(string token) => token.ToLowerInvariant().TrimEnd('1', '2', '3', '4', '5', '6');

        public string[][] Resolve(string text)
        {
            var result = new List<string[]>();
            foreach (var token in Words(text.ToLowerInvariant()))
            {
                if (language == "cantonese")
                {
                    if (Ascii.IsValid(token)) result.Add(phones.Get(Jyutping(token)));
                    else
                        foreach (var reading in cantonese.Segment(token))
                            result.Add(phones.Get(reading));
                    continue;
                }
                // The Korean table contains romanized syllables, not Hangul G2P.
                if (language == "korean") result.Add(phones.Get(token));
                else
                {
                    var sequence = language == "spanish" ? phones.Segment(token).ToArray() : phones.Get(token);
                    result.AddRange(Split(sequence, Nuclei.Contains));
                }
            }
            Require(result.Count > 0 && result.All(s => s.Length > 0), $"empty reading for '{text}'");
            return result.ToArray();
        }

        // A null value marks distinct competing readings. Choosing whichever
        // happens to occur first would silently change the sung pronunciation.
        sealed class Table
        {
            readonly Dictionary<string, string[]?> values = new();
            int maxLength;

            public void Add(string key, string[] value)
            {
                maxLength = Math.Max(maxLength, key.Length);
                if (!values.TryGetValue(key, out var previous)) values.Add(key, value);
                else if (previous != null && !previous.SequenceEqual(value)) values[key] = null;
            }

            public string[] Get(string key)
            {
                if (!values.TryGetValue(key, out var value))
                    throw new InvalidDataException($"no pronunciation for '{key}'; supply explicit phonemes");
                return value ?? throw new InvalidDataException($"multiple readings for '{key}'; supply explicit phonemes");
            }

            public IEnumerable<string> Segment(string token)
            {
                for (int start = 0; start < token.Length;)
                {
                    int length = Math.Min(maxLength, token.Length - start);
                    while (length > 0 && !values.ContainsKey(token.Substring(start, length))) length--;
                    if (length == 0) throw new InvalidDataException($"no pronunciation for '{token[start..]}'");
                    foreach (string value in Get(token.Substring(start, length))) yield return value;
                    start += length;
                }
            }
        }
    }
}
