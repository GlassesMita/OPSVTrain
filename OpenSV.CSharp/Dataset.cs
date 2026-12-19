using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace OpenSV;

internal static class Dataset
{
    // This checks readability only. Alignment and feature extraction belong to prepare.
    public static void Check(string project, string audio, bool json)
    {
        var (format, tracks, notes) = ProjectInfo(project);
        var (rate, channels, seconds, peak) = Wave.Check(audio);
        var checks = new List<string> { "工程与 WAV 可读取，音频包含有效采样。" };
        if (tracks > 1)
            checks.Add("工程包含多个声轨，需要指定 WAV 对应的轨道。");
        if (channels > 1)
            checks.Add("音频为多声道，预处理时需确认单声道转换方式。");
        if (peak >= 0.999)
            checks.Add("峰值接近或超过满幅，请检查削波。");
        checks.Add("尚未验证工程与录音是否匹配、是否含伴奏或混响。");
        checks.Add("音素对齐、实际音高及声学特征提取尚未接入；当前不可直接训练。");
        if (json)
        {
            var report = new
            {
                project, audio, project_format = format, tracks, notes,
                sample_rate = rate, channels, audio_seconds = seconds, peak,
                training_ready = false, checks
            };
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            return;
        }

        Console.WriteLine(FormattableString.Invariant(
            $"{format}: {tracks} tracks, {notes} notes; WAV: {seconds:F2}s, {rate} Hz, {channels} channels"));
        foreach (string check in checks)
            Console.WriteLine(check);
    }

    private static (string Format, int Tracks, long Notes) ProjectInfo(string path)
    {
        Require(new FileInfo(path).Length <= 32 * 1024 * 1024, "project exceeds 32 MiB");
        string text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path))
            .TrimStart('\uFEFF').TrimEnd('\0');
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".svp":
                try { return SvpInfo(text); }
                catch (JsonException e) { throw new InvalidDataException("invalid SVP JSON", e); }
            case ".vsqx":
                try { return VsqxInfo(text); }
                catch (XmlException e) { throw new InvalidDataException("invalid VSQX XML", e); }
            default:
                throw new InvalidDataException("dataset project must be .svp or .vsqx");
        }
    }

    private static (string, int, long) SvpInfo(string text)
    {
        static JsonElement Field(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) ? field : default;

        static int CountNotes(JsonElement group)
        {
            var notes = Field(group, "notes");
            return notes.ValueKind == JsonValueKind.Array ? notes.GetArrayLength() : 0;
        }

        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 128 });
        var tracks = Field(document.RootElement, "tracks");
        Require(tracks.ValueKind == JsonValueKind.Array, "SVP has no tracks array");
        var library = Field(document.RootElement, "library");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (library.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in library.EnumerateArray())
            {
                var id = Field(group, "uuid");
                if (id.ValueKind == JsonValueKind.String)
                    counts.TryAdd(id.GetString()!, CountNotes(group));
            }
        }
        int vocalTracks = 0;
        long notes = 0;
        foreach (var track in tracks.EnumerateArray())
        {
            long count = CountNotes(Field(track, "mainGroup"));
            var groups = Field(track, "groups");
            if (groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var reference in groups.EnumerateArray())
                {
                    var id = Field(reference, "groupID");
                    Require(id.ValueKind == JsonValueKind.String, "missing groupID");
                    if (!counts.TryGetValue(id.GetString()!, out int size))
                        throw new InvalidDataException($"missing referenced group {id.GetString()}");
                    count += size;
                }
            }
            notes += count;
            if (count > 0) vocalTracks++;
        }
        Require(notes > 0, "SVP contains no notes");
        return ("SVP", vocalTracks, notes);
    }

    private static (string, int, long) VsqxInfo(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });
        var document = XDocument.Load(reader);
        Require(document.Root?.Name.LocalName is "vsq3" or "vsq4", "unsupported VSQX root");
        var tracks = document.Descendants().Where(n => n.Name.LocalName == "vsTrack").ToArray();
        long notes = tracks.Sum(track => track.Descendants().LongCount(n => n.Name.LocalName == "note"));
        Require(notes > 0, "VSQX contains no notes");
        return ("VSQX", tracks.Length, notes);
    }
}
