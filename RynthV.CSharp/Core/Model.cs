using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RynthV;

// Preserve SVP fields that have no editor control, also on nested objects.
public abstract class SvpObject
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public abstract class SvpEntity : SvpObject, IJsonOnDeserializing
{
    public string Uuid { get; set; } = Guid.NewGuid().ToString();

    // An ID on a newly created object must not mask a missing ID on disk.
    void IJsonOnDeserializing.OnDeserializing() => Uuid = "";
}

public sealed class Project : SvpEntity
{
    public const int CurrentVersion = 196;
    [JsonRequired] public int Version { get; set; } = CurrentVersion;
    [JsonRequired] public TimeAxis Time { get; set; } = new();
    [JsonRequired] public List<Track> Tracks { get; set; } = [new()];
    public List<Group> Library { get; set; } = [];
    [JsonPropertyName("rynthvDictionaries")]
    public Dictionary<string, PronunciationDictionary> Dictionaries { get; set; } = [];
    public JsonObject RenderConfig { get; set; } = new()
    {
        ["destination"] = "", ["filename"] = "未命名", ["numChannels"] = 1,
        ["aspirationFormat"] = "noAspiration", ["bitDepth"] = 16, ["sampleRate"] = 44100,
        ["exportMixDown"] = true, ["exportPitch"] = false
    };

    public Group? FindGroup(string id) => Library.FirstOrDefault(g => g.Uuid == id)
        ?? Tracks.FirstOrDefault(t => t.MainGroup.Uuid == id)?.MainGroup;

    public PronunciationDictionary? DictionaryFor(Track track, GroupRef reference) =>
        Dictionaries.GetValueOrDefault(reference.Dictionary.Length == 0
            ? track.MainRef.Dictionary : reference.Dictionary);

    public long End()
    {
        long end = 0;
        foreach (var track in Tracks)
        {
            if (track.Instrumental?.Clip is { } clip)
                end = Math.Max(end, Time.Blick(clip.OnsetSeconds + clip.DurationSeconds));
            foreach (var r in track.References())
            {
                if (r == track.MainRef && track.MainGroup.Notes.Count == 0) continue;
                if (r.BlickAbsoluteEnd >= 0)
                    end = Math.Max(end, r.BlickAbsoluteEnd);
                else if (FindGroup(r.GroupId) is { } group)
                    foreach (var note in group.Notes)
                        if (r.NoteRange(note) is { } range) end = Math.Max(end, range.End);
            }
        }
        return end;
    }
}

public sealed class Track : SvpObject
{
    public string Name { get; set; } = "未命名音轨 1";
    public string DispColor { get; set; } = "ff7db235";
    public int DispOrder { get; set; }
    public bool RenderEnabled { get; set; }
    [JsonRequired] public Group MainGroup { get; set; } = new();
    private GroupRef? mainRef;
    public GroupRef MainRef
    {
        get => mainRef ??= new GroupRef { GroupId = MainGroup.Uuid };
        set => mainRef = value;
    }
    public List<GroupRef> Groups { get; set; } = [];
    public Mixer Mixer { get; set; } = new();
    [JsonPropertyName("rynthvInstrumental")]
    public InstrumentalTrack? Instrumental { get; set; }
    [JsonPropertyName("rynthvSingingVoice")]
    public TrackVoice? SingingVoice { get; set; }
    [JsonIgnore] public bool IsInstrumental => Instrumental != null;
    public IEnumerable<GroupRef> References() => Groups.Prepend(MainRef);
}

public sealed class TrackVoice : SvpObject
{
    [JsonRequired] public string Voice { get; set; } = "";
    public string? Dictionary { get; set; }
    public string? Language { get; set; }

    internal RenderOptions Resolve(RenderOptions defaults) => defaults with
    {
        Voice = Voice, Dictionary = Dictionary ?? defaults.Dictionary, Language = Language ?? defaults.Language
    };
}

public sealed class Mixer : SvpObject
{
    public double GainDecibel { get; set; }
    public double Pan { get; set; }
    private bool? mute, mutedAlias;
    public bool Mute { get => mute ?? mutedAlias ?? false; set => mute = value; }
    public bool Solo { get; set; }
    public bool Display { get; set; } = true;

    // Local SVP 105 files spell the mixer switch "muted".
    [JsonInclude, JsonPropertyName("muted")]
    internal bool? Muted { get => mutedAlias.HasValue ? Mute : null; set => mutedAlias = value; }
}

public sealed class GroupRef : SvpEntity
{
    [JsonPropertyName("groupID")] public string GroupId { get; set; } = "";
    public long BlickAbsoluteBegin { get; set; }
    public long BlickAbsoluteEnd { get; set; } = -1;
    public long BlickOffset { get; set; }
    public int PitchOffset { get; set; }
    public bool Mute { get; set; }
    public bool IsInstrumental { get; set; }
    public JsonObject? Audio { get; set; }
    public string Dictionary { get; set; } = "";
    public string VoicePresetName { get; set; } = "";
    public JsonObject Database { get; set; } = new()
    {
        ["name"] = "", ["language"] = "", ["phoneset"] = "",
        ["languageOverride"] = "", ["phonesetOverride"] = "", ["backendType"] = "", ["version"] = "-2"
    };
    public JsonObject Voice { get; set; } = new()
    {
        ["vocalModeInherited"] = true, ["vocalModePreset"] = "", ["vocalModeParams"] = new JsonObject()
    };
    public TakeSet Takes { get; set; } = new();

    [JsonIgnore] public long VisibleEnd => BlickAbsoluteEnd < 0 ? long.MaxValue : BlickAbsoluteEnd;
    public bool Contains(long position) => position >= BlickAbsoluteBegin && position < VisibleEnd;

    public (long Start, long End)? NoteRange(Note note)
    {
        long start = Math.Max(BlickAbsoluteBegin, checked(note.Onset + BlickOffset));
        long end = Math.Min(VisibleEnd, checked(note.Onset + note.Duration + BlickOffset));
        return start < end ? (start, end) : null;
    }
}

public sealed class Group : SvpEntity
{
    public string Name { get; set; } = "main";
    [JsonRequired] public List<Note> Notes { get; set; } = [];
    public Dictionary<string, Automation> Parameters { get; set; } = Automation.Defaults();
    public Dictionary<string, Automation> VocalModes { get; set; } = [];
    public List<JsonElement> PitchControls { get; set; } = [];
    public JsonObject MusicalScale { get; set; } = new() { ["type"] = "Major", ["root"] = "C" };

    public double? PitchAt(long position) => PitchControl.Sample(PitchControls, position);
}

public sealed class Note : SvpEntity
{
    public Note() => Uuid = NewId();
    internal static string NewId() => Guid.NewGuid().ToString("N")[..16];
    [JsonRequired] public long Onset { get; set; }
    [JsonRequired] public long Duration { get; set; } = TimeAxis.Quarter;
    [JsonRequired] public int Pitch { get; set; } = 60;
    public string Lyrics { get; set; } = "la";
    public string Phonemes { get; set; } = "";
    public string MusicalType { get; set; } = "singing";
    public double Detune { get; set; }
    public string Accent { get; set; } = "";
    public JsonObject Attributes { get; set; } = new() { ["evenSyllableDuration"] = true, ["muted"] = false };
    public TakeSet Takes { get; set; } = new();
    [JsonIgnore]
    public bool Muted
    {
        get => Attributes["muted"]?.GetValue<bool>() ?? false;
        set => Attributes["muted"] = value;
    }

    public Note Copy()
    {
        var copy = (Note)MemberwiseClone();
        copy.Uuid = NewId();
        copy.Attributes = Attributes.DeepClone().AsObject();
        copy.Takes = Takes.Copy();
        copy.Extra = Extra == null ? null : new(Extra);
        return copy;
    }
}

public sealed class PronunciationDictionary : SvpObject
{
    [JsonRequired] public string Language { get; set; } = "mandarin";
    [JsonRequired] public Dictionary<string, string> Entries { get; set; } = [];
}

public sealed class InstrumentalTrack : SvpObject
{
    public AudioClip? Clip { get; set; }
}

public sealed class AudioClip : SvpObject
{
    [JsonRequired] public string Path { get; set; } = "";
    [JsonRequired] public double OnsetSeconds { get; set; }
    [JsonRequired] public double DurationSeconds { get; set; }
}
