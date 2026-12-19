using OpenSV;

namespace RynthV;

// Session-owned resources, invalidated when their path or modification stamp changes.
// No global voice state is shared between the realtime worker and an export.
internal sealed class RenderResources
{
    private readonly Dictionary<string, Voice> banks = [];
    private readonly Dictionary<(string, string, RenderOptions), Lyrics> dictionaries = [];
    private readonly Dictionary<string, (int Rate, int Channels, float[] Data)> waves = [];

    internal static string Stamp(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string full = Path.GetFullPath(path);
        static string FileStamp(string name)
        {
            var file = new FileInfo(name);
            return $"{name}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        }
        if (!Directory.Exists(full)) return FileStamp(full);
        return full + "|" + string.Join("|", Directory.EnumerateFiles(full)
            .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".dnni" or ".txt")
            .Order(StringComparer.Ordinal).Select(FileStamp));
    }

    public (int Rate, int Channels, float[] Data) Audio(string path)
    {
        string key = Stamp(path);
        if (!waves.TryGetValue(key, out var data))
        {
            if (waves.Count >= 2) waves.Clear();
            waves.Add(key, data = Wave.ReadAudio(path));
        }
        return data;
    }

    public RenderPlan Plan(Project project, RenderOptions defaults, CancellationToken token)
    {
        var parts = new List<VoicePart>();
        int? rate = null;
        var activeBanks = new HashSet<string>();
        foreach (var owner in Planner.Owners(project, 48000))
        {
            if (!owner.Item.Audible) continue;
            token.ThrowIfCancellationRequested();
            var options = owner.Track.SingingVoice?.Resolve(defaults) ?? defaults;
            string path = Synth.VoicePath(options.Voice);
            string stamp = Stamp(path);
            activeBanks.Add(stamp);
            if (!banks.TryGetValue(stamp, out var voice)) banks.Add(stamp, voice = Voice.Load(path));
            rate ??= voice.Vocoder.SampleRate;
            Guard.Require(rate == voice.Vocoder.SampleRate, "同一工程中的声库采样率必须一致");
            var key = (stamp, Stamp(options.Dictionary), options);
            if (!dictionaries.TryGetValue(key, out var lyrics))
            {
                if (dictionaries.Count >= 6) dictionaries.Clear();
                dictionaries.Add(key, lyrics = new Lyrics(voice, options));
            }
            var reference = owner.Reference;
            var notes = lyrics.Prepare(project, owner);
            double begin = project.Time.Seconds(reference.BlickAbsoluteBegin);
            double? end = reference.BlickAbsoluteEnd < 0 ? null : project.Time.Seconds(reference.BlickAbsoluteEnd);
            foreach (var phrase in PhraseRenderer.Prepare(notes, 0.1, begin, end,
                new Controls(project.Time, owner), options, voice, token))
                parts.Add(new VoicePart(phrase, stamp, owner.Track.Mixer));
        }
        foreach (var key in banks.Keys.Where(k => !activeBanks.Contains(k)).ToArray()) banks.Remove(key);
        foreach (var key in dictionaries.Keys.Where(k => !activeBanks.Contains(k.Item1)).ToArray()) dictionaries.Remove(key);
        bool solo = project.Tracks.Any(t => t.Mixer.Solo);
        var tracks = project.Tracks.Where(t => Planner.Audible(t, solo)).ToArray();
        bool stereo = tracks.Any(t => t.Mixer.Pan != 0 || t.Instrumental?.Clip != null)
            || project.RenderConfig["numChannels"]?.GetValue<int>() == 2;
        return new(parts, tracks, rate ?? 48000, stereo ? 2 : 1);
    }
}

internal sealed record VoicePart(PhraseJob Job, string Bank, Mixer Mixer);
internal sealed record RenderPlan(List<VoicePart> Parts, Track[] Tracks, int Rate, int Channels);
