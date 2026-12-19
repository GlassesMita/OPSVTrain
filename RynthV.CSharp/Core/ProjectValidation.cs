using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace RynthV;

internal static class ProjectValidation
{
    private static void Require([DoesNotReturnIf(false)] bool ok, string message)
    {
        if (!ok) throw new InvalidDataException($"工程校验失败，{message}。");
    }

    public static void Check(Project p)
    {
        Require(p.Version is 105 or 153 or Project.CurrentVersion, $"不支持 SVP 版本 {p.Version}");
        Require(p.Tracks.Count > 0 && p.Tracks.All(t => t != null), "至少需要一条有效音轨");
        ValidateTime(p.Time);
        foreach (var (name, dict) in p.Dictionaries)
        {
            Require(name.Trim() == name && name.Length > 0 && dict != null, "发音词典名称或内容无效");
            Require(dict.Language is "english" or "japanese" or "mandarin" or "spanish" or "cantonese" or "korean",
                "发音词典语言无效");
            foreach (var (word, phones) in dict.Entries)
                Require(word.Length > 0 && word.Trim() == word && !string.IsNullOrWhiteSpace(phones),
                    "发音词典的字词或音素无效");
        }

        var entities = new HashSet<Guid>();
        var notes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Identity(SvpEntity entity) =>
            Require(Guid.TryParse(entity.Uuid, out var id) && entities.Add(id), "工程、音符组或实例 UUID 无效或重复");

        Identity(p);
        // Cache the extremes once per group. This checks time overflow for
        // every reference without traversing all its notes for each instance.
        var ranges = new Dictionary<string, (long Min, long Max)>();
        foreach (var g in p.Library.Concat(p.Tracks.Select(t => t.MainGroup)))
        {
            Require(g != null, "音符组为空");
            Identity(g);
            long min = 0, max = 0;
            foreach (var note in g.Notes)
            {
                Require(note != null && note.Uuid.Length == 16 && note.Uuid.All(char.IsAsciiHexDigit)
                    && notes.Add(note.Uuid), "音符 UUID 无效或重复");
                Require(note.Duration > 0 && note.Onset <= long.MaxValue - note.Duration
                    && note.Pitch is >= 0 and <= 127 && double.IsFinite(note.Detune), "音符时间或 MIDI 音高无效");
                min = Math.Min(min, note.Onset);
                max = Math.Max(max, note.Onset + note.Duration);
                ValidatePerformance(note);
                ValidateTakes(note.Takes);
            }
            foreach (var (name, curve) in g.Parameters.Concat(g.VocalModes))
            {
                Require(!string.IsNullOrWhiteSpace(name) && curve != null, "参数名称或曲线无效");
                curve.Validate();
            }
            foreach (var control in g.PitchControls)
            foreach (long position in PitchControl.Validate(control))
            {
                min = Math.Min(min, position);
                max = Math.Max(max, position);
            }
            ranges.Add(g.Uuid, (min, max));
        }

        foreach (var track in p.Tracks)
        {
            Require(track.DispColor.Length == 8 && track.DispColor.All(char.IsAsciiHexDigit), "音轨颜色必须为八位 ARGB");
            Require(double.IsFinite(track.Mixer.GainDecibel) && double.IsFinite(track.Mixer.Pan), "音轨增益或声像无效");
            if (track.Instrumental?.Clip is { } clip)
                Require(clip.Path.Length > 0 && clip.OnsetSeconds >= 0 && clip.DurationSeconds > 0
                    && clip.OnsetSeconds + clip.DurationSeconds < long.MaxValue / 48000.0, "伴奏路径或时间范围无效");
            if (track.IsInstrumental)
                Require(track.Groups.Count == 0 && track.MainGroup.Notes.Count == 0, "伴奏轨不能包含音符组");
            Require(track.MainRef.GroupId == track.MainGroup.Uuid, "主组引用不匹配");
            foreach (var reference in track.References())
            {
                Require(reference != null, "音符组引用为空");
                Identity(reference);
                ValidateTakes(reference.Takes);
                Require(ranges.TryGetValue(reference.GroupId, out var bounds), "存在悬空音符组引用");
                Require(reference.BlickAbsoluteBegin >= 0 && reference.BlickAbsoluteEnd >= -1
                    && reference.VisibleEnd >= reference.BlickAbsoluteBegin, "片段可见范围无效");
                Require(reference.BlickOffset >= long.MinValue - bounds.Min
                    && reference.BlickOffset <= long.MaxValue - bounds.Max, "实例时间溢出");
            }
        }
    }

    private static void ValidateTime(TimeAxis time)
    {
        Require(double.IsFinite(time.StartTimeSeconds) && time.Tempo.FirstOrDefault()?.Position == 0
            && time.Meter.FirstOrDefault()?.Index == 0, "时间轴缺少起始曲速或拍号");
        long position = -1;
        foreach (var t in time.Tempo)
        {
            Require(t != null && t.Position > position && double.IsFinite(t.Bpm) && t.Bpm > 0,
                "曲速须为正数，标记按时间严格递增");
            position = t.Position;
        }
        int index = -1;
        foreach (var m in time.Meter)
        {
            Require(m != null && m.Index > index && m.Numerator is >= 1 and <= 64
                && m.Denominator is >= 1 and <= 64 && int.IsPow2(m.Denominator), "拍号或拍号位置无效");
            index = m.Index;
        }
    }

    internal static void ValidateTakes(TakeSet set)
    {
        var ids = new HashSet<int>();
        foreach (var take in set.Takes)
        {
            Require(take != null && take.Id >= 0 && ids.Add(take.Id), "重录编号无效或重复");
            if (take.Id == 0)
                Require((take.SeedDuration | take.SeedPitch | take.SeedTimbre) == 0, "默认重录的随机种子必须为零");
        }
        Require(ids.Contains(0) && ids.Contains(set.ActiveTakeId), "缺少默认或当前重录");
    }

    private static void ValidatePerformance(Note note)
    {
        Require(note.MusicalType is "singing" or "rap", "不支持的音符模式");
        Require(note.Accent is "" or "1" or "2" or "3" or "4" or "5", "说唱声调无效");
        var attr = note.Attributes;
        Number(attr, "expValueX", -1, 1);
        Number(attr, "expValueY", -1, 1);
        Number(attr, "dF0VbrMod", 0, 2);
        Number(attr, "rTone", -5, 1);
        Number(attr, "rIntonation", -0.5, 0.5);
        if (attr.TryGetPropertyValue("muted", out var muted))
            Require(muted is JsonValue flag && flag.TryGetValue<bool>(out _), "音符静音标记无效");
        if (!attr.TryGetPropertyValue("phonemes", out var phonemes)) return;
        Require(phonemes is JsonArray, "音素属性必须为数组");
        foreach (var item in phonemes.AsArray())
        {
            Require(item is JsonObject, "音素属性必须为对象");
            var phone = item.AsObject();
            Number(phone, "leftOffset", double.MinValue, double.MaxValue);
            Number(phone, "position", 0, 1);
            Number(phone, "activity", 0, 1);
            Number(phone, "strength", -1, 1);
        }
    }

    private static void Number(JsonObject attributes, string key, double min, double max)
    {
        if (!attributes.TryGetPropertyValue(key, out var node)) return;
        if (node is JsonValue value)
        {
            double n = value.TryGetValue<double>(out var d) ? d
                : value.TryGetValue<float>(out var f) ? f
                : value.TryGetValue<int>(out var i) ? i : double.NaN;
            if (n >= min && n <= max) return;
        }
        throw new InvalidDataException($"音符属性 {key} 的数值无效。");
    }
}
