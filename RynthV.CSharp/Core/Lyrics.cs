using OpenSV;
using static OpenSV.Guard;

namespace RynthV;

internal sealed record SungNote(double Start, double End, double Pitch, string Language, string[][] Syllables,
    RetakeSeeds Seeds, NotePerformance Performance)
{
    public int Key => (int)Math.Round(Pitch);
}

internal sealed class Lyrics(Voice voice, RenderOptions options)
{
    private readonly Dictionary<string, Pronunciation> dictionaries = [];

    private Pronunciation Dictionary(string language)
    {
        if (!dictionaries.TryGetValue(language, out var dict))
            dictionaries[language] = dict = Pronunciation.Load(
                string.IsNullOrWhiteSpace(options.Dictionary) ? null : options.Dictionary, language);
        return dict;
    }

    private static bool? Marker(Note n) => string.IsNullOrWhiteSpace(n.Phonemes) ? n.Lyrics.Trim() switch
    {
        "+" or "＋" => true, "-" or "－" or "ー" => false, _ => null
    } : null;

    private static bool Nucleus(PhoneSet set, string phone) =>
        set.Categories[set.Index(phone)] is "vowel" or "diphthong"
        || (set.Name.Contains("japanese", StringComparison.Ordinal) && phone == "N");

    private static string[][] Split(PhoneSet set, string value)
    {
        string[] phones = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return Pronunciation.Split(phones, phone => Nucleus(set, phone));
    }

    public List<SungNote> Prepare(Project project, Owner owner)
    {
        var r = owner.Reference;
        var main = owner.Track.MainRef;
        var custom = project.DictionaryFor(owner.Track, r);
        var feature = voice.Acoustic.Features;
        var notes = owner.Group.Notes.Where(n => !n.Muted).OrderBy(n => n.Onset).ToArray();
        var result = new List<SungNote>();
        var pending = new Queue<string[]>();
        int extensions = 0;
        double At(long blick) => blick < 0
            ? project.Time.StartTimeSeconds + blick / (double)TimeAxis.Quarter * 60 / project.Time.Tempo[0].Bpm
            : project.Time.Seconds(blick);
        double Start(int i) => At(checked(notes[i].Onset + r.BlickOffset));
        double End(int i) => At(checked(notes[i].Onset + r.BlickOffset + notes[i].Duration));
        for (int i = 0; i < notes.Length; i++)
        {
            var n = notes[i];
            double start = Start(i), end = End(i);
            double pitch = checked(n.Pitch + r.PitchOffset) + n.Detune / 100.0;
            Require(pitch is >= 0 and <= 127 && end > start, $"音符时长或音高无效 {n.Lyrics}");
            Require(i == 0 || start >= result[^1].End - 1e-9, $"同一组内的音符重叠，轨道 {owner.Track.Name}，位置 {start:F3} 秒");
            bool connected = i > 0 && start - result[^1].End < 0.2;
            var marker = Marker(n);
            Require(marker == null || connected, $"延续符 {n.Lyrics} 前缺少相连的音符");
            string lang = marker.HasValue ? result[^1].Language : new[] {
                n.Attributes["languageOverride"]?.ToString(), r.Database["languageOverride"]?.ToString(),
                r.Database["language"]?.ToString(), main.Database["languageOverride"]?.ToString(),
                main.Database["language"]?.ToString()
            }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? options.Language;
            var set = feature.Sets[feature.LanguageIndex(lang)];
            string[][] syllables;
            if (marker == false)
            {
                var vowel = result[^1].Syllables[^1].LastOrDefault(p => Nucleus(set, p));
                Require(vowel != null, "延音符前没有可延长的音素");
                syllables = [[vowel]];
            }
            else if (marker == true)
            {
                Require(extensions > 0 && pending.Count > 0, "没有可用的后续音节");
                syllables = --extensions == 0 ? pending.ToArray() : [pending.Dequeue()];
            }
            else
            {
                string phones = n.Phonemes;
                if (string.IsNullOrWhiteSpace(phones) && custom?.Language == lang)
                    phones = custom.Entries.GetValueOrDefault(n.Lyrics.Trim(), "");
                var reading = string.IsNullOrWhiteSpace(phones) ? Dictionary(lang).Resolve(n.Lyrics, "") : Split(set, phones);
                extensions = 0;
                for (int j = i + 1; j < notes.Length && Marker(notes[j]) is bool consumes; j++)
                {
                    if (Start(j) - End(j - 1) >= 0.2) break;
                    if (consumes) extensions++;
                }
                Require(extensions < reading.Length, $"歌词 {n.Lyrics} 后的 + 超过剩余音节数");
                pending = new Queue<string[]>(reading);
                syllables = extensions == 0 ? reading : [pending.Dequeue()];
            }
            if (n.Attributes["evenSyllableDuration"]?.GetValue<bool>() == false)
                syllables = [syllables.SelectMany(p => p).ToArray()];
            result.Add(new(start, end, pitch, lang, syllables,
                RetakeSeeds.Combine(n.Takes.Active, r.Takes.Active), NotePerformance.From(n)));
        }
        return result;
    }
}
