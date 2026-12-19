using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace RynthV;

public static class Storage
{
    internal const int MaxBytes = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        MaxDepth = 128,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static byte[] ReadBounded(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException("文件超过 64 MiB 读取上限。");
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    public static Project Load(string path)
    {
        path = Path.GetFullPath(path);
        var project = Decode(ReadBounded(path));
        string directory = Path.GetDirectoryName(path)!;
        foreach (var track in project.Tracks)
        {
            if (track.Instrumental?.Clip is { } clip)
                clip.Path = Path.GetFullPath(clip.Path, directory);
            if (track.SingingVoice is { } voice)
            {
                voice.Voice = Path.GetFullPath(voice.Voice, directory);
                if (!string.IsNullOrWhiteSpace(voice.Dictionary))
                    voice.Dictionary = Path.GetFullPath(voice.Dictionary, directory);
            }
        }
        project.Tracks = project.Tracks.OrderBy(t => t.DispOrder).ToList();
        foreach (var group in project.Library.Concat(project.Tracks.Select(t => t.MainGroup)))
            group.Notes = group.Notes.OrderBy(n => n.Onset).ToList();
        return project;
    }

    // Undo snapshots retain the editor's list order and absolute media paths.
    public static Project Parse(string json) => Decode(Encoding.UTF8.GetBytes(json));

    public static string Serialize(Project project)
    {
        Validate(project);
        return JsonSerializer.Serialize(project, Json);
    }

    private static Project Decode(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("\uFEFF"u8)) data = data[3..];
        data = data.TrimEnd((byte)0);
        try
        {
            var project = JsonSerializer.Deserialize<Project>(data, Json)
                ?? throw new InvalidDataException("SVP 工程为空。");
            if (project.Version is 105 or 153) SupplyIds(project);
            foreach (var track in project.Tracks)
            {
                if (track?.Instrumental != null ||
                    track?.MainRef is not { IsInstrumental: true, Audio: { } audio } reference) continue;
                // Native SVP accompaniment stores the file on the main reference.
                // Editing uses seconds, so a tempo change does not stretch the WAV.
                if (audio["filename"]?.GetValue<string>() is not { Length: > 0 } file ||
                    audio["duration"]?.GetValue<double>() is not double duration || duration <= 0)
                    throw new InvalidDataException("伴奏轨缺少文件名或有效时长");
                track.Instrumental = new InstrumentalTrack { Clip = new AudioClip
                {
                    Path = file, DurationSeconds = duration,
                    OnsetSeconds = project.Time.Seconds(reference.BlickOffset)
                } };
            }
            Validate(project);
            return project;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"SVP 解析失败，位置 {e.Path}。{e.Message}", e);
        }
    }

    // Earlier local scores omitted entity IDs but still used groupID for links.
    // Fill only missing IDs and retain the imported version and existing references.
    private static void SupplyIds(Project p)
    {
        if (p.Uuid.Length == 0) p.Uuid = Guid.NewGuid().ToString();
        foreach (var t in p.Tracks)
        {
            if (t is null) throw new InvalidDataException("音轨不能为空。");
            if (t.MainGroup.Uuid.Length == 0 && t.MainRef.GroupId.Length != 0)
                t.MainGroup.Uuid = t.MainRef.GroupId;
            foreach (var r in t.References())
            {
                if (r is null) throw new InvalidDataException("音符组引用不能为空。");
                if (r.Uuid.Length == 0) r.Uuid = Guid.NewGuid().ToString();
            }
        }
        foreach (var group in p.Library.Concat(p.Tracks.Select(t => t.MainGroup)))
        {
            if (group is null) throw new InvalidDataException("音符组不能为空。");
            if (group.Uuid.Length == 0) group.Uuid = Guid.NewGuid().ToString();
            foreach (var note in group.Notes)
            {
                if (note is null) throw new InvalidDataException("音符不能为空。");
                if (note.Uuid.Length == 0) note.Uuid = Note.NewId();
            }
        }
        foreach (var t in p.Tracks)
            if (t.MainRef.GroupId.Length == 0) t.MainRef.GroupId = t.MainGroup.Uuid;
    }

    public static void Validate(Project project) => ProjectValidation.Check(project);

    public static void Save(string path, Project project)
    {
        Validate(project);
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        string temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var options = FileOptionsFor(project, directory);
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, project, options);
                if (stream.Length > MaxBytes) throw new InvalidDataException("工程超过 64 MiB 保存上限。");
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temp);
        }
    }

    // Project only these fields differently on disk. Neither a failed save
    // nor Save As should change note order, file paths or selections in memory.
    private static JsonSerializerOptions FileOptionsFor(Project project, string directory)
    {
        var indices = project.Tracks.Index().ToDictionary(pair => pair.Item, pair => pair.Index);
        var native = project.Tracks.Where(t => t.MainRef is { IsInstrumental: true, Audio: not null }
            && t.Instrumental?.Clip != null).ToDictionary(t => t.MainRef, t => t.Instrumental!.Clip!);
        string MediaPath(string source)
        {
            if (!Path.IsPathFullyQualified(source)) return source;
            string relative = Path.GetRelativePath(directory, source);
            return relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? source : relative;
        }
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            foreach (var property in info.Properties)
            {
                if (info.Type == typeof(Track) && property.Name == "dispOrder")
                    property.Get = owner => indices[(Track)owner];
                if (info.Type == typeof(Group) && property.Name == "notes")
                    property.Get = owner => ((Group)owner).Notes.OrderBy(n => n.Onset).ToList();
                if (info.Type == typeof(Track) && property.Name == "rynthvInstrumental")
                    property.ShouldSerialize = (owner, value) => value != null && !native.ContainsKey(((Track)owner).MainRef);
                if (info.Type == typeof(GroupRef) && property.Name == "blickOffset")
                    property.Get = owner => native.TryGetValue((GroupRef)owner, out var clip)
                        ? project.Time.Blick(clip.OnsetSeconds) : ((GroupRef)owner).BlickOffset;
                if (info.Type == typeof(GroupRef) && property.Name == "audio")
                    property.Get = owner =>
                    {
                        var r = (GroupRef)owner;
                        if (!native.TryGetValue(r, out var clip)) return r.Audio;
                        var audio = r.Audio!.DeepClone().AsObject();
                        audio["filename"] = MediaPath(clip.Path);
                        audio["duration"] = clip.DurationSeconds;
                        return audio;
                    };
                if (info.Type == typeof(AudioClip) && property.Name == "path")
                    property.Get = owner => MediaPath(((AudioClip)owner).Path);
                if (info.Type == typeof(TrackVoice) && property.Name == "voice")
                    property.Get = owner => MediaPath(((TrackVoice)owner).Voice);
                if (info.Type == typeof(TrackVoice) && property.Name == "dictionary")
                    property.Get = owner => ((TrackVoice)owner).Dictionary is { } name ? MediaPath(name) : null;
            }
        });
        return new(Json) { TypeInfoResolver = resolver };
    }
}
