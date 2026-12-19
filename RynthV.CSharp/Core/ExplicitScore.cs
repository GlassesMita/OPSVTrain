using System.Text.Json;
using static OpenSV.Guard;

namespace RynthV;

internal sealed record ScorePhone(string Language, string Token);
internal sealed record ScoreRecord(double DurationSeconds, double Pitch, ScorePhone[] Phones,
    int Parts = 1, int PartIndex = 0, RetakeSeeds? RetakeSeeds = null, NotePerformance? Performance = null);

internal sealed record ExplicitScore(double StartSeconds, double VisibleBeginSeconds,
    ScoreRecord[] Notes, double? VisibleEndSeconds = null)
{
    public static ExplicitScore Load(string path)
    {
        var score = JsonSerializer.Deserialize<ExplicitScore>(Storage.ReadBounded(path), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        }) ?? throw new InvalidDataException("无效的音素乐谱");
        Require(score.Notes.Length > 0 && (score.VisibleEndSeconds == null ||
            score.VisibleEndSeconds > score.VisibleBeginSeconds), "乐谱为空或可见区间无效");
        return score;
    }

    public List<SungNote> Prepare(double origin)
    {
        var notes = new List<SungNote>();
        double position = StartSeconds - origin;
        foreach (var record in Notes)
        {
            Require(record != null && record.DurationSeconds > 0 && record.Pitch is >= 0 and <= 127
                && record.PartIndex >= 0 && record.PartIndex < record.Parts && record.Phones.Length > 0,
                $"第 {notes.Count + 1} 个音节的参数无效");
            Require(record.Phones.All(p => p != null && !string.IsNullOrWhiteSpace(p.Language)
                && p.Language == record.Phones[0].Language && !string.IsNullOrWhiteSpace(p.Token)),
                $"第 {notes.Count + 1} 个音节需要同一语言的音素");
            double end = position + record.DurationSeconds / record.Parts;
            var performance = record.Performance ?? NotePerformance.Neutral;
            performance.Validate();
            notes.Add(new(position, end, record.Pitch, record.Phones[0].Language,
                [record.Phones.Select(p => p.Token).ToArray()], record.RetakeSeeds ?? default, performance));
            position = end;
        }
        return notes;
    }
}
